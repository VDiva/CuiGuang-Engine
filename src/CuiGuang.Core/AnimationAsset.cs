using System.Numerics;
using System.Runtime.CompilerServices;
using SharpGLTF.Animations;
using SharpGLTF.Schema2;

namespace CuiGuang.Core;

public sealed partial class AnimatorComponent
{
    // Clones share the GLB byte array. A weak key gives the compiled data exactly
    // the asset's lifetime. Lazy prevents parallel starts from decoding it twice.
    static readonly ConditionalWeakTable<byte[], Lazy<AnimationSource>> sources = new();

    AnimationSource Source => SourceFor(Data);
    static AnimationSource SourceFor(byte[] data) => sources.GetValue(data, static bytes =>
        new(() => new AnimationSource(ModelRoot.ParseGLB(new ArraySegment<byte>(bytes))))).Value;

    internal void UseImportedModel(ModelRoot model)
    {
        var source = sources.GetValue(Data, _ => new(() => new AnimationSource(model))).Value;
        clips = source.Labels.ToArray();
    }

    // Keep the inspector cheap. Once the rig is built, Lazy releases its factory
    // and the original SharpGLTF graph (including embedded images) can be collected.
    sealed class AnimationSource(ModelRoot model)
    {
        public readonly string[] Labels = ClipLabels(model);
        public readonly float[] Durations = model.LogicalAnimations.Select(clip => clip.Duration).ToArray();
        public readonly Lazy<AnimationRig> Rig = new(() => new AnimationRig(model));
    }

    static string[] ClipLabels(ModelRoot model) => model.LogicalAnimations
        .Select((a, i) => $"{i}  {a.Name ?? "Clip"}  {a.Duration:0.##}s").ToArray();

    // Isolated SharpGLTF curves preserve STEP, LINEAR and CUBICSPLINE behavior
    // without walking accessors or rebuilding channel lookups on every sample.
    readonly struct NodeTrack
    {
        readonly ICurveSampler<Vector3>? scale, translation;
        readonly ICurveSampler<Quaternion>? rotation;
        readonly Vector3 bindScale, bindTranslation;
        readonly Quaternion bindRotation;
        readonly Matrix4x4 staticLocal;

        public NodeTrack(Node node, SharpGLTF.Schema2.Animation clip)
        {
            var curves = node.GetCurveSamplers(clip);
            if (!curves.HasTransformCurves)
            {
                staticLocal = node.LocalMatrix;
                return;
            }
            var bind = node.LocalTransform.GetDecomposed();
            bindScale = bind.Scale;
            bindRotation = bind.Rotation;
            bindTranslation = bind.Translation;
            scale = curves.Scale?.CreateCurveSampler(true);
            rotation = curves.Rotation?.CreateCurveSampler(true);
            translation = curves.Translation?.CreateCurveSampler(true);
        }

        public Matrix4x4 Sample(float t)
        {
            if (scale == null && rotation == null && translation == null) return staticLocal;
            var s = scale?.GetPoint(t) ?? bindScale;
            var r = rotation?.GetPoint(t) ?? bindRotation;
            var p = translation?.GetPoint(t) ?? bindTranslation;
            return new SharpGLTF.Transforms.AffineTransform(s, r, p).Matrix;
        }
    }

    sealed class AnimationClip(Node[] nodes, SharpGLTF.Schema2.Animation animation)
    {
        public readonly string Name = animation.Name ?? "Clip";
        public readonly float Duration = Math.Max(.001f, animation.Duration);
        public readonly NodeTrack[] Tracks = nodes.Select(n => new NodeTrack(n, animation)).ToArray();
    }

    sealed class SkinBinding(Skin skin, Dictionary<Node, int> indices)
    {
        public readonly (int Node, Matrix4x4 InverseBind)[] Joints =
            Enumerable.Range(0, skin.JointsCount).Select(i =>
            {
                var (node, inverseBind) = skin.GetJoint(i);
                return (indices[node], inverseBind);
            }).ToArray();
    }

    sealed record Primitive(int Node, SkinAttributes Attributes, SkinBinding? Skin);

    sealed class AnimationRig
    {
        public readonly Dictionary<string, int> NodesByName = new(StringComparer.OrdinalIgnoreCase);
        public readonly int[] Parents;
        public readonly Matrix4x4[] BindWorld;
        public readonly Matrix4x4[] BindLocal;
        public readonly AnimationClip[] Clips;
        public readonly List<Primitive> Primitives = [];

        public AnimationRig(ModelRoot model)
        {
            // Keep the same primitive order as ModelLoader, even for unsorted
            // logical node indices. Flatten visits parents before children.
            var nodes = Node.Flatten(model.DefaultScene ?? model.LogicalScenes[0]).ToArray();
            var indices = new Dictionary<Node, int>(nodes.Length);
            Parents = new int[nodes.Length];
            BindWorld = new Matrix4x4[nodes.Length];
            BindLocal = new Matrix4x4[nodes.Length];
            for (int i = 0; i < nodes.Length; i++)
            {
                var node = nodes[i];
                int parent = Parents[i] = node.VisualParent is { } p ? indices[p] : -1;
                BindLocal[i] = node.LocalMatrix;
                BindWorld[i] = parent < 0 ? BindLocal[i] : BindLocal[i] * BindWorld[parent];
                indices.Add(node, i);
                if (!string.IsNullOrEmpty(node.Name)) NodesByName.TryAdd(node.Name, i);
            }
            Clips = model.LogicalAnimations.Select(a => new AnimationClip(nodes, a)).ToArray();
            Dictionary<Skin, SkinBinding> skins = [];
            for (int i = 0; i < nodes.Length; i++)
            {
                var node = nodes[i];
                if (node.Mesh == null || !Matrix4x4.Invert(BindWorld[i], out _)) continue;
                foreach (var prim in node.Mesh.Primitives)
                {
                    if (prim.GetVertexAccessor("POSITION") is not { } accessor || !prim.GetTriangleIndices().Any()) continue;
                    var joints = ReadJoints(prim.GetVertexAccessor("JOINTS_0"));
                    var weights = prim.GetVertexAccessor("WEIGHTS_0")?.AsVector4Array().ToArray();
                    SkinBinding? binding = null;
                    if (node.Skin is { } skin && joints != null && weights != null &&
                        !skins.TryGetValue(skin, out binding))
                        skins.Add(skin, binding = new SkinBinding(skin, indices));
                    var attributes = new SkinAttributes(accessor.AsVector3Array().ToArray(),
                        prim.GetVertexAccessor("NORMAL")?.AsVector3Array().ToArray(), joints, weights,
                        binding?.Joints.Length ?? 0);
                    Primitives.Add(new(i, attributes, binding));
                }
            }
        }

        public void Sample(int clip, float t, Matrix4x4[] world)
        {
            var tracks = Clips[clip].Tracks;
            for (int i = 0; i < tracks.Length; i++)
            {
                var local = tracks[i].Sample(t);
                int parent = Parents[i];
                world[i] = parent < 0 ? local : local * world[parent];
            }
        }
    }
}
