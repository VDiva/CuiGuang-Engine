using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace CuiGuang.Networking;

// Only descriptors from the local prefab may select a type, field or callable method.
// No peer-supplied CLR type names, assembly names or reflection paths are resolved.
internal sealed class NetworkScript
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    const string Generated = "__cgnet_";
    const int MaxList = 256;
    internal sealed record Procedure(MethodInfo Handler, string Name, bool Command, Type[] Parameters);
    sealed record Variable(FieldInfo Field, Type Type, bool List);
    sealed class Layout
    {
        public readonly Variable[] Variables;
        public readonly Procedure[] Procedures;
        public readonly string Signature;
        public Layout(Type type)
        {
            List<Variable> fields = [];
            List<Procedure> methods = [];
            for (var t = type; t != typeof(NetworkBehaviour); t = t!.BaseType)
            {
                foreach (var f in t!.GetFields(Flags))
                {
                    var ft = f.FieldType;
                    bool list = ft.IsGenericType && ft.GetGenericTypeDefinition() == typeof(SyncList<>);
                    if (!list && !f.IsDefined(typeof(SyncVarAttribute))) continue;
                    Type value = list ? ft.GetGenericArguments()[0] : ft;
                    if ((!list && f.IsInitOnly) || !Wire.Supported(value))
                        throw new InvalidOperationException($"不支持的同步字段 {type.Name}.{f.Name}");
                    fields.Add(new(f, value, list));
                }
                foreach (var m in t.GetMethods(Flags))
                {
                    bool cmd = m.IsDefined(typeof(CommandAttribute)), rpc = m.IsDefined(typeof(ClientRpcAttribute));
                    if (!cmd && !rpc) continue;
                    var args = m.GetParameters().Select(p => p.ParameterType).ToArray();
                    string name = m.Name.StartsWith(Generated, StringComparison.Ordinal) ? m.Name[Generated.Length..] : m.Name;
                    if (cmd == rpc || m.IsVirtual || m.IsGenericMethod || m.ReturnType != typeof(void) ||
                        m.IsDefined(typeof(AsyncStateMachineAttribute)) || args.Length > 8 || !args.All(Wire.Supported) ||
                        methods.Any(p => p.Name == name))
                        throw new InvalidOperationException($"网络方法名称重复或签名无效 {type.Name}.{name}");
                    methods.Add(new(m, name, cmd, args));
                }
            }
            if (fields.Count > 128 || methods.Count > 128) throw new InvalidOperationException("单个脚本的同步字段或方法过多。");
            Variables = fields.OrderBy(v => v.Field.DeclaringType!.FullName, StringComparer.Ordinal)
                .ThenBy(v => v.Field.Name, StringComparer.Ordinal).ToArray();
            Procedures = methods.OrderBy(m => m.Name, StringComparer.Ordinal).ToArray();
            static string Key(Type t) => t.IsEnum ? t.FullName + ":" + Enum.GetUnderlyingType(t).Name : t.FullName!;
            Signature = type.FullName + "|" +
                string.Join("|", Variables.Select(v => $"{v.Field.DeclaringType!.FullName}.{v.Field.Name}:{v.List}:{Key(v.Type)}")) +
                "|" + string.Join("|", Procedures.Select(m => $"{m.Name}:{m.Command}:{string.Join(',', m.Parameters.Select(Key))}"));
        }
    }

    // A strong static Type dictionary would prevent editor script reloads from unloading.
    static readonly ConditionalWeakTable<Type, Layout> layouts = new();
    readonly Layout layout;
    readonly object?[] lastVars;
    readonly List<object?>?[] lastLists;
    readonly int[] lastListVersions;
    readonly List<SyncListChange>?[] pendingListOps;
    readonly bool[] pendingListReplaceAll;
    readonly byte[] dirtyMask;
    bool hasSnapshot;
    public readonly NetworkBehaviour Instance;
    public string Signature => layout.Signature;
    public bool HasDirty { get; private set; }

    public NetworkScript(NetworkBehaviour script)
    {
        Instance = script;
        layout = layouts.GetValue(script.GetType(), static t => new Layout(t));
        int count = layout.Variables.Length;
        lastVars = new object?[count];
        lastLists = new List<object?>?[count];
        lastListVersions = new int[count];
        pendingListOps = new List<SyncListChange>?[count];
        pendingListReplaceAll = new bool[count];
        dirtyMask = new byte[(count + 7) / 8];
        for (int i = 0; i < count; i++)
        {
            if (!layout.Variables[i].List) continue;
            lastLists[i] = [];
            pendingListOps[i] = [];
        }
    }

    IList Items(FieldInfo f) => f.GetValue(Instance) as IList ?? throw new InvalidOperationException($"请初始化 {f.Name}。");

    void SetDirtyBit(int index) => dirtyMask[index >> 3] |= (byte)(1 << (index & 7));
    static bool HasBit(ReadOnlySpan<byte> mask, int index) => (mask[index >> 3] & (1 << (index & 7))) != 0;

    static bool ListsEqual(List<object?> prev, IList current)
    {
        if (prev.Count != current.Count) return false;
        for (int i = 0; i < prev.Count; i++)
            if (!Equals(prev[i], current[i])) return false;
        return true;
    }

    static void CopyList(IList source, List<object?> target)
    {
        target.Clear();
        for (int i = 0; i < source.Count; i++) target.Add(source[i]);
    }

    public void Snapshot()
    {
        for (int i = 0; i < layout.Variables.Length; i++)
        {
            var v = layout.Variables[i];
            if (!v.List) lastVars[i] = v.Field.GetValue(Instance);
            else
            {
                var list = Items(v.Field);
                if (list.Count > MaxList) throw new InvalidOperationException($"同步列表 {v.Field.Name} 超过 {MaxList} 项。");
                CopyList(list, lastLists[i]!);
                if (list is ISyncList tracked)
                {
                    tracked.DiscardChanges();
                    lastListVersions[i] = tracked.ChangeVersion;
                }
            }
        }
        Array.Clear(dirtyMask);
        hasSnapshot = true;
        HasDirty = false;
    }

    public bool PrepareDelta()
    {
        Array.Clear(dirtyMask);
        HasDirty = false;
        for (int i = 0; i < layout.Variables.Length; i++)
        {
            var v = layout.Variables[i];
            if (!v.List)
            {
                object? current = v.Field.GetValue(Instance);
                if (!hasSnapshot || !Equals(lastVars[i], current))
                {
                    SetDirtyBit(i);
                    HasDirty = true;
                }
                continue;
            }

            var list = Items(v.Field);
            if (list.Count > MaxList) throw new InvalidOperationException($"同步列表 {v.Field.Name} 超过 {MaxList} 项。");
            var ops = pendingListOps[i]!;
            ops.Clear();
            pendingListReplaceAll[i] = false;
            var prev = lastLists[i]!;

            if (!hasSnapshot)
            {
                SetDirtyBit(i);
                pendingListReplaceAll[i] = true;
                HasDirty = true;
                continue;
            }

            if (list is ISyncList tracked && tracked.ChangeVersion != lastListVersions[i])
            {
                bool clean = tracked.TryDrainChanges(ops);
                if (clean && ops.Count > 0 && ops.Count <= list.Count + 2)
                {
                    SetDirtyBit(i);
                    HasDirty = true;
                }
                else if (!ListsEqual(prev, list))
                {
                    ops.Clear();
                    SetDirtyBit(i);
                    pendingListReplaceAll[i] = true;
                    HasDirty = true;
                }
                else
                {
                    // Mutations cancelled out to identical contents; sync version without sending bytes.
                    ops.Clear();
                    lastListVersions[i] = tracked.ChangeVersion;
                }
                continue;
            }

            // Fallback diff when mutated through base List<T> / IList reference.
            if (ListsEqual(prev, list)) continue;
            SetDirtyBit(i);
            HasDirty = true;
            if (list.Count == 0)
                ops.Add(new(SyncListOp.Clear, 0, null));
            else if (list.Count == prev.Count)
            {
                for (int k = 0; k < list.Count; k++)
                    if (!Equals(prev[k], list[k])) ops.Add(new(SyncListOp.Set, k, list[k]));
                if (ops.Count > Math.Max(1, list.Count / 2)) { ops.Clear(); pendingListReplaceAll[i] = true; }
            }
            else if (list.Count > prev.Count)
            {
                bool prefixSame = true;
                for (int k = 0; k < prev.Count; k++)
                    if (!Equals(prev[k], list[k])) { prefixSame = false; break; }
                if (prefixSame && list.Count - prev.Count <= Math.Max(4, list.Count / 2))
                    for (int k = prev.Count; k < list.Count; k++) ops.Add(new(SyncListOp.Add, k, list[k]));
                else pendingListReplaceAll[i] = true;
            }
            else pendingListReplaceAll[i] = true;
        }
        return HasDirty;
    }

    public void CommitDelta()
    {
        for (int i = 0; i < layout.Variables.Length; i++)
        {
            if (hasSnapshot && !HasBit(dirtyMask, i)) continue;
            var v = layout.Variables[i];
            if (!v.List) lastVars[i] = v.Field.GetValue(Instance);
            else
            {
                var list = Items(v.Field);
                CopyList(list, lastLists[i]!);
                if (list is ISyncList tracked) lastListVersions[i] = tracked.ChangeVersion;
                pendingListOps[i]!.Clear();
                pendingListReplaceAll[i] = false;
            }
        }
        Array.Clear(dirtyMask);
        hasSnapshot = true;
        HasDirty = false;
    }

    public void WriteFull(BinaryWriter writer)
    {
        foreach (var v in layout.Variables)
        {
            if (!v.List) Wire.Write(writer, v.Type, v.Field.GetValue(Instance));
            else
            {
                var list = Items(v.Field);
                if (list.Count > MaxList) throw new InvalidOperationException($"同步列表 {v.Field.Name} 超过 {MaxList} 项。");
                writer.Write((ushort)list.Count);
                foreach (var value in list) Wire.Write(writer, v.Type, value);
            }
        }
    }

    public void WriteDelta(BinaryWriter writer)
    {
        if (dirtyMask.Length == 0) return;
        writer.Write(dirtyMask);
        for (int i = 0; i < layout.Variables.Length; i++)
        {
            if (!HasBit(dirtyMask, i)) continue;
            var v = layout.Variables[i];
            if (!v.List)
            {
                Wire.Write(writer, v.Type, v.Field.GetValue(Instance));
                continue;
            }
            if (pendingListReplaceAll[i])
            {
                var list = Items(v.Field);
                if (list.Count > MaxList) throw new InvalidOperationException($"同步列表 {v.Field.Name} 超过 {MaxList} 项。");
                writer.Write((ushort)1);
                writer.Write((byte)SyncListOp.ReplaceAll);
                writer.Write((ushort)list.Count);
                foreach (var value in list) Wire.Write(writer, v.Type, value);
            }
            else
            {
                var ops = pendingListOps[i]!;
                writer.Write((ushort)ops.Count);
                foreach (var op in ops)
                {
                    writer.Write((byte)op.Op);
                    switch (op.Op)
                    {
                        case SyncListOp.Clear: break;
                        case SyncListOp.Add: Wire.Write(writer, v.Type, op.Value); break;
                        case SyncListOp.Set:
                        case SyncListOp.Insert:
                            writer.Write((ushort)op.Index);
                            Wire.Write(writer, v.Type, op.Value);
                            break;
                        case SyncListOp.RemoveAt:
                            writer.Write((ushort)op.Index);
                            break;
                        default: throw new InvalidOperationException();
                    }
                }
            }
        }
    }

    public void ReadFull(BinaryReader reader)
    {
        foreach (var v in layout.Variables)
        {
            if (!v.List) v.Field.SetValue(Instance, Wire.Read(reader, v.Type));
            else
            {
                int count = reader.ReadUInt16();
                if (count > MaxList) throw new InvalidDataException();
                var list = Items(v.Field);
                list.Clear();
                for (int i = 0; i < count; ++i) list.Add(Wire.Read(reader, v.Type));
                if (list is ISyncList tracked) tracked.DiscardChanges();
            }
        }
    }

    public void ReadDelta(BinaryReader reader)
    {
        if (dirtyMask.Length == 0) throw new InvalidDataException();
        Span<byte> mask = stackalloc byte[dirtyMask.Length];
        if (reader.Read(mask) != mask.Length) throw new EndOfStreamException();
        int rem = layout.Variables.Length & 7;
        if (rem != 0 && (mask[^1] & ~((1 << rem) - 1)) != 0) throw new InvalidDataException();

        for (int i = 0; i < layout.Variables.Length; i++)
        {
            if (!HasBit(mask, i)) continue;
            var v = layout.Variables[i];
            if (!v.List)
            {
                v.Field.SetValue(Instance, Wire.Read(reader, v.Type));
                continue;
            }
            var list = Items(v.Field);
            int opCount = reader.ReadUInt16();
            if (opCount is 0 or > MaxList + 1) throw new InvalidDataException();
            for (int opIndex = 0; opIndex < opCount; opIndex++)
            {
                var op = (SyncListOp)reader.ReadByte();
                switch (op)
                {
                    case SyncListOp.Clear:
                        list.Clear();
                        break;
                    case SyncListOp.Add:
                        if (list.Count >= MaxList) throw new InvalidDataException();
                        list.Add(Wire.Read(reader, v.Type));
                        break;
                    case SyncListOp.Set:
                        {
                            int idx = reader.ReadUInt16();
                            if (idx >= list.Count) throw new InvalidDataException();
                            list[idx] = Wire.Read(reader, v.Type);
                            break;
                        }
                    case SyncListOp.Insert:
                        {
                            int idx = reader.ReadUInt16();
                            if (idx > list.Count || list.Count >= MaxList) throw new InvalidDataException();
                            list.Insert(idx, Wire.Read(reader, v.Type));
                            break;
                        }
                    case SyncListOp.RemoveAt:
                        {
                            int idx = reader.ReadUInt16();
                            if (idx >= list.Count) throw new InvalidDataException();
                            list.RemoveAt(idx);
                            break;
                        }
                    case SyncListOp.ReplaceAll:
                        {
                            int count = reader.ReadUInt16();
                            if (count > MaxList) throw new InvalidDataException();
                            list.Clear();
                            for (int k = 0; k < count; ++k) list.Add(Wire.Read(reader, v.Type));
                            break;
                        }
                    default: throw new InvalidDataException();
                }
            }
            if (list is ISyncList tracked) tracked.DiscardChanges();
        }
    }

    public void WriteCall(BinaryWriter w, bool command, string name, object?[] args)
    {
        int index = Array.FindIndex(layout.Procedures, p => p.Command == command && p.Name == name);
        if (index < 0) throw new InvalidOperationException("网络方法未注册 " + name);
        var types = layout.Procedures[index].Parameters;
        if (args.Length != types.Length) throw new ArgumentException("网络方法参数数量不匹配。");
        w.Write((byte)index);
        for (int i = 0; i < types.Length; i++) Wire.Write(w, types[i], args[i]);
    }

    public void Invoke(BinaryReader r, bool command)
    {
        int index = r.ReadByte();
        if (index >= layout.Procedures.Length || layout.Procedures[index].Command != command) throw new InvalidDataException();
        var method = layout.Procedures[index];
        var args = method.Parameters.Select(t => Wire.Read(r, t)).ToArray();
        Wire.End(r);
        if (Instance.Destroyed || Instance.Spec?.Enabled != true || !Instance.gameObject.ActiveInHierarchy) return;
        try { method.Handler.Invoke(Instance, args); }
        catch (TargetInvocationException ex) { Debug.Log($"{method.Name} · {ex.GetBaseException().Message}"); }
    }
}

internal static class Wire
{
    static readonly UTF8Encoding Utf8 = new(false, true);
    public static bool Supported(Type t) => t.IsEnum || t == typeof(bool) || t == typeof(byte) || t == typeof(sbyte) ||
        t == typeof(ushort) || t == typeof(short) || t == typeof(uint) || t == typeof(int) ||
        t == typeof(ulong) || t == typeof(long) || t == typeof(float) || t == typeof(double) || t == typeof(string) ||
        t == typeof(Vector2) || t == typeof(Vector3) || t == typeof(Vector4) || t == typeof(Quaternion);

    public static void End(BinaryReader r)
    {
        if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException("网络消息包含多余数据。");
    }

    public static bool Boolean(BinaryReader r) => r.ReadByte() switch
        { 0 => false, 1 => true, _ => throw new InvalidDataException() };

    public static float Single(float v) => float.IsFinite(v) ? v : throw new InvalidDataException("网络浮点数无效。");
    public static double Double(double v) => double.IsFinite(v) ? v : throw new InvalidDataException("网络浮点数无效。");
    public static Vector3 Vector(BinaryReader r) => new(Single(r.ReadSingle()), Single(r.ReadSingle()), Single(r.ReadSingle()));
    public static void Vector(BinaryWriter w, Vector3 v)
    {
        w.Write(Single(v.X)); w.Write(Single(v.Y)); w.Write(Single(v.Z));
    }

    public static void Text(BinaryWriter w, string? s)
    {
        if (s == null) { w.Write(ushort.MaxValue); return; }
        if (s.Length > 1024 || Utf8.GetByteCount(s) > 1024) throw new ArgumentException("网络字符串超过 1024 字节。");
        var bytes = Utf8.GetBytes(s);
        w.Write((ushort)bytes.Length);
        w.Write(bytes);
    }

    public static string? Text(BinaryReader r)
    {
        int n = r.ReadUInt16();
        if (n == ushort.MaxValue) return null;
        if (n > 1024 || n > r.BaseStream.Length - r.BaseStream.Position) throw new InvalidDataException();
        return Utf8.GetString(r.ReadBytes(n));
    }

    public static void Write(BinaryWriter w, Type t, object? value)
    {
        if (value?.GetType() != t && !(value == null && t == typeof(string))) throw new ArgumentException("网络参数类型不匹配 " + t.Name);
        if (t.IsEnum) value = Convert.ChangeType(value, Enum.GetUnderlyingType(t));
        switch (value)
        {
            case bool v: w.Write(v); break;
            case byte v: w.Write(v); break;
            case sbyte v: w.Write(v); break;
            case short v: w.Write(v); break;
            case ushort v: w.Write(v); break;
            case int v: w.Write(v); break;
            case uint v: w.Write(v); break;
            case long v: w.Write(v); break;
            case ulong v: w.Write(v); break;
            case float v: w.Write(Single(v)); break;
            case double v: w.Write(Double(v)); break;
            case null: case string: Text(w, (string?)value); break;
            case Vector2 v: w.Write(Single(v.X)); w.Write(Single(v.Y)); break;
            case Vector3 v: Vector(w, v); break;
            case Vector4 v: Vector(w, new(v.X, v.Y, v.Z)); w.Write(Single(v.W)); break;
            case Quaternion q: Vector(w, new(q.X, q.Y, q.Z)); w.Write(Single(q.W)); break;
            default: throw new InvalidOperationException();
        }
        if (w.BaseStream.Position > NetworkLimits.MaxPacketSize) throw new InvalidOperationException("网络对象数据过大。");
    }

    public static object? Read(BinaryReader r, Type t)
    {
        if (t.IsEnum) return Enum.ToObject(t, Read(r, Enum.GetUnderlyingType(t))!);
        if (t == typeof(bool)) return Boolean(r);
        if (t == typeof(byte)) return r.ReadByte();
        if (t == typeof(sbyte)) return r.ReadSByte();
        if (t == typeof(short)) return r.ReadInt16();
        if (t == typeof(ushort)) return r.ReadUInt16();
        if (t == typeof(int)) return r.ReadInt32();
        if (t == typeof(uint)) return r.ReadUInt32();
        if (t == typeof(long)) return r.ReadInt64();
        if (t == typeof(ulong)) return r.ReadUInt64();
        if (t == typeof(float)) return Single(r.ReadSingle());
        if (t == typeof(double)) return Double(r.ReadDouble());
        if (t == typeof(string)) return Text(r);
        if (t == typeof(Vector2)) return new Vector2(Single(r.ReadSingle()), Single(r.ReadSingle()));
        if (t == typeof(Vector3)) return Vector(r);
        if (t == typeof(Vector4)) return new Vector4(Vector(r), Single(r.ReadSingle()));
        if (t == typeof(Quaternion)) return new Quaternion(Vector(r), Single(r.ReadSingle()));
        throw new InvalidDataException();
    }
}
