using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

public sealed record StatePlayback(float Speed = 1, bool Loop = true);
public sealed record BlendTree2DNode(int Clip, float X, float Y);

/// <summary>Freeform Cartesian samples. The caller owns the weights buffer.</summary>
public sealed class BlendTree2D
{
    public string ParameterX { get; set; } = "Direction";
    public string ParameterY { get; set; } = "Speed";
    public bool SynchronizePhase { get; set; } = true;
    public BlendTree2DNode[] Nodes { get; set; } = [];

    internal BlendTree2D Clone() => new()
    {
        ParameterX = ParameterX, ParameterY = ParameterY,
        SynchronizePhase = SynchronizePhase, Nodes = Nodes.ToArray()
    };

    public void Evaluate(float x, float y, Span<float> weights)
    {
        // Gradient bands. Each other sample limits the contribution along
        // their connecting axis. Handles collinear points and points outside
        // the hull without triangulation or unstable division at a sample.
        double sum = 0;
        for (int i = 0; i < Nodes.Length; i++)
        {
            var a = Nodes[i];
            double w = 1;
            for (int j = 0; j < Nodes.Length && w > 0; j++)
            {
                if (i == j) continue;
                double dx = (double)Nodes[j].X - a.X, dy = (double)Nodes[j].Y - a.Y;
                double distance = dx * dx + dy * dy;
                if (distance == 0) continue;
                double projection = (((double)x - a.X) * dx + ((double)y - a.Y) * dy) / distance;
                w = Math.Min(w, 1 - projection);
            }
            sum += weights[i] = (float)Math.Max(w, 0);
        }
        if (sum > 0)
            for (int i = 0; i < Nodes.Length; i++) weights[i] /= (float)sum;
    }
}

public sealed partial class AnimatorComponent
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<int, StatePlayback>? StateSettings { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<int, BlendTree2D>? StateBlends2D { get; set; }
    [JsonIgnore] public float StateProgress { get; private set; }
    [JsonIgnore] public int LastTransition { get; private set; } = -1;
    [JsonIgnore] public float PlaybackSpeed => StateSettings?.GetValueOrDefault(State)?.Speed ?? Speed;
    [JsonIgnore] public bool PlaybackLoop => StateSettings?.GetValueOrDefault(State)?.Loop ?? Loop;

    internal bool HasBone(string name) => Source.Rig.Value.NodesByName.ContainsKey(name);

    internal IEnumerable<(string Name, string? Parent)> BoneHierarchy()
    {
        if (root == null) yield break;
        var names = new string?[root.Parents.Length];
        foreach (var (name, index) in root.NodesByName) names[index] = name;
        for (int i = 0; i < names.Length; i++)
        {
            if (names[i] is not { } name) continue;
            int parent = root.Parents[i];
            while (parent >= 0 && names[parent] == null) parent = root.Parents[parent];
            yield return (name, parent < 0 ? null : names[parent]);
        }
    }

    // Swap two reusable plans on a transition. The outgoing samples and
    // weights stay fixed while their clock continues advancing through a fade.
    sealed class BlendPlan
    {
        public int Count;
        public float Period;
        public bool Local;
        public float[] Weights = new float[2];
        public int[] Clips = new int[2];

        public void Reserve(int count)
        {
            Count = count;
            Period = 0;
            Local = false;
            if (Weights.Length >= count) return;
            Weights = new float[count];
            Clips = new int[count];
        }
    }

    BlendPlan activePlan = new(), previousPlan = new();
    bool priorLoop;
    float priorSpeed;

    void ResolveBlend(int state)
    {
        var plan = activePlan;
        bool synchronized;
        if (StateBlends2D?.GetValueOrDefault(state) is { Nodes.Length: > 0 } space)
        {
            plan.Reserve(space.Nodes.Length);
            plan.Local = true;
            space.Evaluate(GetFloat(space.ParameterX), GetFloat(space.ParameterY), plan.Weights);
            for (int i = 0; i < plan.Count; i++) plan.Clips[i] = space.Nodes[i].Clip;
            synchronized = space.SynchronizePhase;
        }
        else
        {
            // Preserve the component-wide blend tree in pre-controller scenes.
            var tree = StateBlends is { Count: > 0 } || StateBlends2D is { Count: > 0 }
                ? StateBlends?.GetValueOrDefault(state) : BlendTree;
            if (tree is not { Nodes.Length: > 0 }) { plan.Reserve(0); return; }
            float value = string.IsNullOrEmpty(tree.Parameter) ? tree.Value : GetFloat(tree.Parameter);
            tree.Evaluate(value, out int a, out int b, out float weight);
            plan.Reserve(a == b || weight <= 0 ? 1 : 2);
            plan.Clips[0] = a;
            plan.Clips[1] = b;
            plan.Weights[0] = plan.Count == 1 ? 1 : 1 - weight;
            plan.Weights[1] = weight;
            synchronized = tree.SynchronizePhase;
        }
        for (int i = 0; i < plan.Count; i++)
        {
            int clip = plan.Clips[i] = Math.Clamp(plan.Clips[i], 0, root!.Clips.Length - 1);
            if (synchronized) plan.Period += plan.Weights[i] * root.Clips[clip].Duration;
        }
    }

    void SampleState(int state, float at, float length, BlendPlan plan, bool loop,
        Matrix4x4[] result, Matrix4x4[] other, bool forcePhase = false)
    {
        if (plan.Count == 0) { root!.Sample(state, at, result); return; }
        float total = 0;
        for (int i = 0; i < plan.Count; i++)
        {
            float weight = plan.Weights[i];
            if (weight <= 0) continue;
            int clip = plan.Clips[i];
            float seconds = root!.Clips[clip].Duration;
            float t = forcePhase || plan.Period > 0 ? SynchronizedPhase(state, clip, at / length) * seconds :
                loop ? (at % seconds + seconds) % seconds : Math.Clamp(at, 0, seconds);
            float fraction = weight / (total + weight);
            if (plan.Local)
            {
                // Blend local joints before rebuilding the hierarchy. Blending
                // world positions shortens a limb as its parent turns.
                var tracks = root.Clips[clip].Tracks;
                for (int j = 0; j < result.Length; j++)
                {
                    var pose = tracks[j].Sample(t);
                    result[j] = total == 0 ? pose : BlendMatrix(result[j], pose, fraction);
                }
            }
            else
            {
                root.Sample(clip, t, total == 0 ? result : other);
                if (total > 0)
                    for (int j = 0; j < result.Length; j++)
                        result[j] = BlendMatrix(result[j], other[j], fraction);
            }
            total += weight;
        }
        if (plan.Local)
            for (int i = 0; i < result.Length; i++)
            {
                int parent = root!.Parents[i];
                if (parent >= 0) result[i] *= result[parent];
            }
    }
}
