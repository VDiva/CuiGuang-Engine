using System.ComponentModel;
using System.Linq.Expressions;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace CuiGuang.Core;

/// <summary>Compiler metadata for a single, side-effect-free transform delta.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class BehaviourMotionAttribute(Type script, string phase, bool rotate, float x, float y, float z, string vectorField,
    float scale, string scaleField, bool deltaTime) : Attribute
{
    internal readonly Type Script = script;
    internal readonly string Phase = phase;
    internal readonly bool Rotate = rotate;
    internal readonly Vector3 Vector = new(x, y, z);
    internal readonly string VectorField = vectorField;
    internal readonly float Scale = scale;
    internal readonly string ScaleField = scaleField;
    internal readonly bool DeltaTime = deltaTime;
}

/// <summary>Registered script entities and phase components, including temporarily disabled ones.</summary>
public readonly record struct BehaviourEcsStats(int Entities, int FixedUpdate, int Update, int LateUpdate, int MotionComponents);

public sealed partial class ScriptRuntime
{
    // A script attachment is the stable identity, even when several copies of the same
    // type share an owner. Row indexes only address the current dense lifecycle column.
    struct Lifecycle
    {
        public bool Active, Started, Awake, Syncing, Failed;
    }

    // The compiler only lowers a complete method. Fields can change in Start, in another
    // script, or between two ticks. Bind readers once per type, then sample at execution
    // time, keeping normal C# fields as the only writable copy.
    readonly record struct Motion(Vector3 Vector, float Scale, bool Rotate, bool DeltaTime,
        Func<Behaviour, Vector3>? ReadVector, Func<Behaviour, float>? ReadScale)
    {
        static readonly ConditionalWeakTable<Assembly, Dictionary<(Type, string), BehaviourMotionAttribute>> metadata = new();

        public static Motion? From(MethodInfo method)
        {
            var type = method.DeclaringType!;
            var table = metadata.GetValue(type.Assembly, static assembly =>
            {
                Dictionary<(Type, string), BehaviourMotionAttribute> result = [];
                foreach (var entry in assembly.GetCustomAttributes<BehaviourMotionAttribute>())
                    if (entry.Script?.Assembly == assembly) result[(entry.Script, entry.Phase)] = entry;
                return result;
            });
            if (!table.TryGetValue((type, method.Name), out var data)) return null;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public |
                BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            Func<Behaviour, T>? Reader<T>(string name)
            {
                if (string.IsNullOrEmpty(name) || type.GetField(name, flags) is not { } field ||
                    field.FieldType != typeof(T)) return null;
                var target = Expression.Parameter(typeof(Behaviour));
                var read = Expression.Field(Expression.Convert(target, type), field);
                return Expression.Lambda<Func<Behaviour, T>>(read, target).Compile();
            }
            var vector = Reader<Vector3>(data.VectorField);
            var scale = Reader<float>(data.ScaleField);
            if (vector == null && data.VectorField != "" || scale == null && data.ScaleField != "") return null;
            return new(data.Vector, data.Scale, data.Rotate, data.DeltaTime, vector, scale);
        }

        public void Execute(Behaviour script)
        {
            var delta = ReadVector == null ? Vector : ReadVector(script);
            if (ReadScale != null) delta *= ReadScale(script);
            else if (Scale != 1f) delta *= Scale;
            if (DeltaTime) delta *= Time.deltaTime;
            if (Rotate) script.transform.Rotate(delta);
            else script.transform.Translate(delta);
        }
    }

    readonly record struct FrameHook(Action<Behaviour>? Invoke, Motion? Motion, BehaviourKernelAttribute? Kernel = null)
    {
        public void Call(Behaviour script)
        {
            if (Motion is { } motion) motion.Execute(script);
            else Invoke?.Invoke(script);
        }
    }

    // Keep the merge order of managed callbacks and motion data. Reordering by type or
    // running user code in parallel would change same-frame reads on shared objects.
    sealed partial class PhaseSystem(string name)
    {
        readonly record struct Entry(int Row, Action<Behaviour>? Invoke, int MotionIndex, Batch? Batch = null);
        readonly List<Entry> entries = [];
        readonly List<Motion> motions = [];
        public int Count => entries.Count;
        public int MotionCount => motions.Count;

        public void Add(int row, in FrameHook hook)
        {
            if (hook.Motion is { } motion)
            {
                entries.Add(new(row, null, motions.Count));
                motions.Add(motion);
            }
            else if (hook.Invoke != null)
            {
                var batch = hook.Kernel == null ? null : BindBatch(hook.Kernel);
                if (batch != null) KernelCount++;
                entries.Add(new(row, hook.Invoke, -1, batch));
            }
        }

        public void Run(ScriptRuntime runtime)
        {
            // Attach may grow either array inside a callback. Never retain spans or refs
            // across a call, and do not admit new entities partway through this phase.
            for (int i = 0, count = entries.Count, version = revision; i < count && revision == version; i++)
            {
                var entry = entries[i];
                if (entry.Batch is { Busy: false } batch)
                {
                    int end = i + 1;
                    while (end < count && entries[end].Batch == batch) end++;
                    batch.Run(this, runtime, i, end);
                    i = end - 1;
                    continue;
                }
                if (runtime.lifecycle[entry.Row] is not { Active: true, Started: true, Failed: false }) continue;
                var item = runtime.instances[entry.Row];
                if (item.Script.Destroyed || !item.Spec.Enabled || !item.Script.gameObject.ActiveInHierarchy) continue;
                try
                {
                    if (entry.Invoke != null) entry.Invoke(item.Script);
                    else motions[entry.MotionIndex].Execute(item.Script);
                }
                catch (Exception error) { item.Fail(name, error); }
            }
        }

        public void Clear(bool unloading)
        {
            revision++;
            if (unloading) batches.Clear();
            KernelCount = 0;
            entries.Clear();
            motions.Clear();
        }
    }

    readonly PhaseSystem fixedUpdate = new("FixedUpdate"), update = new("Update"), lateUpdate = new("LateUpdate");
    Lifecycle[] lifecycle = [];
    bool startsPending;

    public BehaviourEcsStats EcsStats => new(instances.Count, fixedUpdate.Count, update.Count, lateUpdate.Count,
        fixedUpdate.MotionCount + update.MotionCount + lateUpdate.MotionCount);

    void Register(Instance item)
    {
        int row = instances.Count;
        if (row == lifecycle.Length) Array.Resize(ref lifecycle, Math.Max(16, checked(row * 2)));
        lifecycle[row] = default;
        instances.Add(item);
        Index(item, row);
    }

    void Index(Instance item, int row)
    {
        item.Row = row;
        fixedUpdate.Add(row, item.Hooks.FixedUpdate);
        update.Add(row, item.Hooks.Update);
        lateUpdate.Add(row, item.Hooks.LateUpdate);
        if (item.Script.HasJobs) MarkJobs(row);
    }

    void ClearSystems(bool unloading = true)
    {
        fixedUpdate.Clear(unloading);
        update.Clear(unloading);
        lateUpdate.Clear(unloading);
        Array.Clear(jobRows);
    }

    void Compact()
    {
        if (instances.Count == lookup.Count) return;
        // Remove in one stable pass per structural change, never by swapping in the
        // last row. Surviving entities keep their Awake/Start/failure state and order.
        instances.RemoveAll(static item => item.Script.Destroyed);
        ClearSystems(unloading: false);
        for (int row = 0; row < instances.Count; row++)
        {
            var item = instances[row];
            lifecycle[row] = lifecycle[item.Row];
            Index(item, row);
        }
    }

    // A coroutine may start on another script while jobs are running. Re-read the
    // current word after each resume so higher rows keep their original turn.
    ulong[] jobRows = [];

    internal void MarkJobs(ScriptComponent spec)
    {
        if (lookup.TryGetValue(spec, out var item)) MarkJobs(item.Row);
    }

    void MarkJobs(int row)
    {
        int word = row >> 6;
        if (word >= jobRows.Length) Array.Resize(ref jobRows, (lifecycle.Length + 63) >> 6);
        jobRows[word] |= 1UL << (row & 63);
    }

    internal void Jobs(string phase)
    {
        int count = instances.Count;
        for (int word = 0; word < jobRows.Length; word++)
        {
            ulong remaining = ulong.MaxValue;
            while ((jobRows[word] & remaining) != 0)
            {
                int bit = BitOperations.TrailingZeroCount(jobRows[word] & remaining);
                int row = word * 64 + bit;
                if (row >= count || row >= instances.Count) return;
                remaining = (ulong.MaxValue - 1) << bit;
                var script = instances[row].Script;
                if (!script.Destroyed && script.gameObject.ActiveInHierarchy)
                    try { script.StepJobs(phase); }
                    catch (Exception ex) { Debug.Log(FormatError(ex)); }
                if (!script.HasJobs) jobRows[word] &= ~(1UL << bit);
            }
        }
    }
}
