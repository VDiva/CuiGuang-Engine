using System.ComponentModel;
using System.Linq.Expressions;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CuiGuang.Core;

/// <summary>Registered batch callbacks, followed by counters for the current simulation frame.</summary>
public readonly record struct BehaviourBatchStats(int Kernels, int Evaluated, int ParallelRows, int Replayed, int MainThreadCalls);

public partial class GameObject
{
    // Written only by the game thread. Each batch captures in ascending row order.
    // A stale marker on an unread object can only cause an extra validation.
    internal int LastBatchReader;
}

// Contract between the script compiler and the player. Only blittable value rows and
// commands cross the worker boundary. No assembly rewrite or user annotations needed.
[EditorBrowsable(EditorBrowsableState.Never)]
public enum BehaviourOp { None, Translate, Rotate, Position, Euler, LocalPosition, Scale, Invoke, Replay }

[EditorBrowsable(EditorBrowsableState.Never)]
public readonly record struct BehaviourCommand(BehaviourOp Op, Vector3 Value = default, int Method = 0);

[EditorBrowsable(EditorBrowsableState.Never)]
public interface IBehaviourKernel
{
    BehaviourCommand Execute();
}

[EditorBrowsable(EditorBrowsableState.Never)]
[AttributeUsage(AttributeTargets.Field)]
public sealed class BehaviourColumnAttribute(string source, string member, bool write) : Attribute
{
    internal readonly string Source = source, Member = member;
    internal readonly bool Write = write;
}

[EditorBrowsable(EditorBrowsableState.Never)]
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class BehaviourKernelAttribute(Type script, string phase, Type row, params string[] methods) : Attribute
{
    internal readonly Type Script = script, Row = row;
    internal readonly string[] Methods = methods;
    readonly string phaseName = phase;
    static readonly ConditionalWeakTable<Assembly, Dictionary<(Type, string), BehaviourKernelAttribute>> metadata = new();

    internal static BehaviourKernelAttribute? Find(MethodInfo method)
    {
        var type = method.DeclaringType!;
        var entries = metadata.GetValue(type.Assembly, static assembly =>
        {
            Dictionary<(Type, string), BehaviourKernelAttribute> result = [];
            foreach (var attr in assembly.GetCustomAttributes<BehaviourKernelAttribute>())
                if (attr.Script?.Assembly == assembly && attr.Row?.Assembly == assembly)
                    result[(attr.Script, attr.phaseName)] = attr;
            return result;
        });
        return entries.GetValueOrDefault((type, method.Name));
    }
}

public sealed partial class ScriptRuntime
{
    int evaluated, parallelRows, replayed, mainThreadCalls;
    internal void BeginFrame() => evaluated = parallelRows = replayed = mainThreadCalls = 0;
    public BehaviourBatchStats BatchStats => new(fixedUpdate.KernelCount + update.KernelCount + lateUpdate.KernelCount,
        evaluated, parallelRows, replayed, mainThreadCalls);

    sealed partial class PhaseSystem
    {
        int revision;
        public int KernelCount { get; private set; }
        readonly Dictionary<BehaviourKernelAttribute, Batch?> batches = [];
        string Phase => name;

        Batch? BindBatch(BehaviourKernelAttribute kernel)
        {
            if (batches.TryGetValue(kernel, out var batch)) return batch;
            try
            {
                var type = typeof(Batch<>).MakeGenericType(kernel.Row);
                batch = (Batch?)Activator.CreateInstance(type, kernel);
            }
            catch (Exception error) when (error is ArgumentException or MemberAccessException or
                TargetInvocationException or NotSupportedException or TypeLoadException)
            {
                // A runtime without the required generic instantiation still has the original method.
                Debug.Log($"{kernel.Script.Name}.{name} 保留原回调 · {error.GetBaseException().Message}");
            }
            return batches[kernel] = batch;
        }

        abstract class Batch
        {
            public bool Busy { get; protected set; }
            public abstract void Run(PhaseSystem phase, ScriptRuntime runtime, int first, int end);
        }

        sealed class Batch<T> : Batch where T : unmanaged, IBehaviourKernel
        {
            const BindingFlags Flags = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            const int Chunk = 128;
            readonly Func<Behaviour, int, T?> capture;
            readonly Action<Behaviour, T>? apply;
            readonly Action<Behaviour>[] calls;
            readonly bool readsScene;
            readonly Action<int> processChunk;

            // Buffers live only as long as this runtime's script binding. Keeping the original
            // row lets us discard speculative work without changing any scene or script state.
            T[] inputs = [], outputs = [];
            BehaviourCommand[] commands = [];
            bool[] captured = [];
            int length;

            static bool TrackRead(GameObject? owner, int row)
            {
                // UI coordinates may depend on canvas layout and a separate camera.
                if (owner == null || owner.Get<RectTransformComponent>() != null) return false;
                if (row >= 0)
                    for (var node = owner; node != null; node = node.Parent) node.LastBatchReader = row;
                return true;
            }

            public Batch(BehaviourKernelAttribute kernel)
            {
                var script = Expression.Parameter(typeof(Behaviour));
                var instance = Expression.Convert(script, kernel.Script);
                var row = Expression.Parameter(typeof(int));
                var state = Expression.Parameter(typeof(T));
                var load = new List<MemberBinding>();
                var save = new List<Expression>();
                HashSet<string> tracked = [];
                Expression valid = Expression.Constant(true);
                foreach (var field in typeof(T).GetFields(BindingFlags.Public | BindingFlags.Instance))
                {
                    var column = field.GetCustomAttribute<BehaviourColumnAttribute>()!;
                    Expression source;
                    if (column.Source == "$time")
                        source = Expression.Property(null, typeof(Time), column.Member);
                    else if (column.Source.StartsWith("$input:", StringComparison.Ordinal))
                        source = Expression.Call(typeof(Input), column.Source[7..], null, Expression.Constant(column.Member));
                    else
                    {
                        source = column.Source == "$self" ? Expression.Property(script, nameof(Behaviour.transform)) :
                            Expression.Field(instance, kernel.Script.GetField(column.Source, Flags)!);
                        if (column.Member == "$present")
                            source = Expression.NotEqual(source, Expression.Constant(null, source.Type));
                        else if (column.Member.Length != 0)
                        {
                            readsScene = true;
                            if (tracked.Add(column.Source))
                            {
                                Expression owner = source;
                                if (source.Type == typeof(Transform))
                                {
                                    valid = Expression.AndAlso(valid, Expression.NotEqual(source, Expression.Constant(null, source.Type)));
                                    owner = Expression.Property(source, nameof(Transform.Owner));
                                }
                                valid = Expression.AndAlso(valid, Expression.Call(typeof(Batch<T>), nameof(TrackRead), null, owner, row));
                            }
                            source = Expression.Property(source, column.Member);
                        }
                    }
                    load.Add(Expression.Bind(field, source));
                    if (column.Write) save.Add(Expression.Assign(source, Expression.Field(state, field)));
                }
                var snapshot = Expression.Convert(Expression.MemberInit(Expression.New(typeof(T)), load), typeof(T?));
                capture = Expression.Lambda<Func<Behaviour, int, T?>>(
                    Expression.Condition(valid, snapshot, Expression.Default(typeof(T?))), script, row).Compile();
                if (save.Count != 0)
                    apply = Expression.Lambda<Action<Behaviour,T>>(Expression.Block(save), script, state).Compile();
                calls = kernel.Methods.Select(method => ScriptTypeHooks.CompileNoArg(
                    kernel.Script.GetMethod(method, Flags, null, Type.EmptyTypes, null)) ??
                    throw new MissingMethodException(kernel.Script.Name, method)).ToArray();
                processChunk = ComputeChunk;
            }

            bool TryCapture(Behaviour script, int row, out T value)
            {
                try
                {
                    var result = capture(script, row);
                    value = result.GetValueOrDefault();
                    return result.HasValue;
                }
                catch (Exception)
                {
                    // The original method decides whether this read is actually reached.
                    value = default;
                    return false;
                }
            }

            void ComputeChunk(int chunk)
            {
                int start = chunk * Chunk, end = Math.Min(length, start + Chunk);
                for (int i = start; i < end; i++)
                {
                    if (!captured[i]) continue;
                    outputs[i] = inputs[i];
                    try { commands[i] = outputs[i].Execute(); }
                    catch (Exception) { commands[i] = new(BehaviourOp.Replay); }
                }
            }

            static bool Identical(in T left, in T right) =>
                MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in left)).SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in right)));

            public override void Run(PhaseSystem phase, ScriptRuntime runtime, int first, int end)
            {
                Busy = true;
                try
                {
                    int version = phase.revision;
                    length = end - first;
                    if (inputs.Length < length)
                    {
                        int capacity = Math.Max(length, Math.Max(16, inputs.Length * 2));
                        inputs = new T[capacity];
                        outputs = new T[capacity];
                        commands = new BehaviourCommand[capacity];
                        captured = new bool[capacity];
                    }
                    int active = 0;
                    for (int i = 0; i < length; i++)
                    {
                        var item = runtime.instances[phase.entries[first + i].Row];
                        captured[i] = item.Ready && !item.State.Failed && TryCapture(item.Script, i, out inputs[i]);
                        if (captured[i]) active++;
                    }
                    runtime.evaluated += active;
                    int chunks = (length + Chunk - 1) / Chunk;
                    if (active >= 1024 && Environment.ProcessorCount > 1 && !OperatingSystem.IsBrowser())
                    {
                        Parallel.For(0, chunks, processChunk);
                        runtime.parallelRows += active;
                    }
                    else for (int c = 0; c < chunks; c++) ComputeChunk(c);

                    bool sceneChanged = false, userCodeRan = false;
                    for (int i = 0; i < length && phase.revision == version; i++)
                    {
                        var entry = phase.entries[first + i];
                        var item = runtime.instances[entry.Row];
                        if (!item.Ready || item.State.Failed) continue;
                        var script = item.Script;
                        try
                        {
                            var command = commands[i];
                            // A prior write can move this row's parent/target. A user callback
                            // can also change fields, input or activation. Only use fresh results.
                            if (!captured[i] || command.Op == BehaviourOp.Replay ||
                                (userCodeRan || sceneChanged && readsScene) &&
                                (!TryCapture(script, -1, out var current) || !Identical(in current, in inputs[i])))
                            {
                                runtime.replayed++;
                                userCodeRan = true;
                                entry.Invoke!(script);
                                continue;
                            }
                            apply?.Invoke(script, outputs[i]);
                            if (command.Op == BehaviourOp.None) continue;
                            if (command.Op == BehaviourOp.Invoke)
                            {
                                userCodeRan = true;
                                runtime.mainThreadCalls++;
                                calls[command.Method](script);
                                continue;
                            }
                            // Disjoint writers do not need a second round of input reads.
                            sceneChanged |= script.gameObject.LastBatchReader > i;
                            var transform = script.transform;
                            switch (command.Op)
                            {
                                case BehaviourOp.Translate: transform.Translate(command.Value); break;
                                case BehaviourOp.Rotate: transform.Rotate(command.Value); break;
                                case BehaviourOp.Position: transform.position = command.Value; break;
                                case BehaviourOp.Euler: transform.eulerAngles = command.Value; break;
                                case BehaviourOp.LocalPosition: transform.localPosition = command.Value; break;
                                case BehaviourOp.Scale: transform.localScale = command.Value; break;
                            }
                        }
                        catch (Exception error)
                        {
                            userCodeRan = true;
                            item.Fail(phase.Phase, error);
                        }
                    }
                }
                finally { Busy = false; }
            }
        }
    }
}
