using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using CuiGuang.Mathematics;

namespace CuiGuang.Core
{
    // Field-only serialization. Avoid property getters and avoid retaining reloaded script assemblies.
    internal static class StructuredFields
    {
        static readonly ConditionalWeakTable<Type, FieldInfo[]> schemas = new();
        internal static Type? Element(Type type) =>
            type.IsSZArray ? type.GetElementType() :
            type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0] : null;

        static bool IsPrimitiveScalar(Type t) =>
            t == typeof(int) || t == typeof(float) || t == typeof(double)
            || t == typeof(long) || t == typeof(ulong)
            || t == typeof(short) || t == typeof(ushort)
            || t == typeof(byte) || t == typeof(sbyte)
            || t == typeof(uint) || t == typeof(bool) || t == typeof(string);

        static bool Record(Type t) => !t.IsAbstract && !t.IsGenericType && !typeof(Delegate).IsAssignableFrom(t)
            && !t.IsPrimitive && !t.IsEnum && t != typeof(string) && t != typeof(object) && t != typeof(decimal)
            && (t == typeof(Color) || t == typeof(Color32) || t == typeof(Rect) || t == typeof(Bounds)
            || t == typeof(Vector2) || t == typeof(Vector3) || t == typeof(Vector4)
            || t == typeof(Quaternion) || t == typeof(Matrix4x4)
            || t.IsDefined(typeof(SerializableAttribute), false) && t.Assembly != typeof(int).Assembly);

        internal static bool Structured(Type t) => !ScriptReferences.Supported(t) &&
            (Element(t) is Type e ? Supported(e) : Record(t));

        internal static bool Supported(Type t) =>
            IsPrimitiveScalar(t) || t.IsEnum || ScriptReferences.Supported(t) || Structured(t);

        internal static bool IsFinite(object? value) => value switch
        {
            null => true,
            float f => float.IsFinite(f),
            double d => double.IsFinite(d),
            Vector2 v => float.IsFinite(v.X) && float.IsFinite(v.Y),
            Vector3 v => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z),
            Vector4 v => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && float.IsFinite(v.W),
            Quaternion q => float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W),
            Color c => float.IsFinite(c.r) && float.IsFinite(c.g) && float.IsFinite(c.b) && float.IsFinite(c.a),
            Rect r => float.IsFinite(r.x) && float.IsFinite(r.y) && float.IsFinite(r.width) && float.IsFinite(r.height),
            Bounds b => IsFinite(b.center) && IsFinite(b.extents),
            Matrix4x4 m => float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M13) && float.IsFinite(m.M14)
                        && float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M23) && float.IsFinite(m.M24)
                        && float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.M33) && float.IsFinite(m.M34)
                        && float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43) && float.IsFinite(m.M44),
            _ => true
        };

        internal static FieldInfo[] Fields(Type type) => schemas.GetValue(type, static type =>
        {
            var result = new List<FieldInfo>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (Type? t = type; t != null && t != typeof(Behaviour)
                && t != typeof(DataAsset) && t != typeof(object); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (!f.IsInitOnly && !f.IsDefined(typeof(NonSerializedAttribute)) &&
                        (f.IsPublic || f.IsDefined(typeof(SerializeAttribute))) && Supported(f.FieldType) &&
                        names.Add(f.Name)) result.Add(f);
            return result.ToArray();
        });

        internal static JsonNode? Write(object? value, int depth = 0, bool root = false)
        {
            if (depth > 32) throw new JsonException("嵌套过深或存在循环引用。");
            if (value == null) return null;
            if (!root && ScriptReferences.Supported(value.GetType())) return JsonValue.Create(ScriptLibrary.Serialize(value));
            if (value is string s) return JsonValue.Create(s);
            if (value is bool b) return JsonValue.Create(b);
            if (value is float f) return float.IsFinite(f) ? JsonValue.Create(f) : throw new JsonException("浮点数无效。");
            if (value is double d) return double.IsFinite(d) ? JsonValue.Create(d) : throw new JsonException("双精度浮点数无效。");
            if (value is int n) return JsonValue.Create(n);
            if (value is uint u32) return JsonValue.Create(u32);
            if (value is long i64) return JsonValue.Create(i64);
            if (value is ulong u64) return JsonValue.Create(u64);
            if (value is short i16) return JsonValue.Create(i16);
            if (value is ushort u16) return JsonValue.Create(u16);
            if (value is byte u8) return JsonValue.Create(u8);
            if (value is sbyte i8) return JsonValue.Create(i8);
            if (value is Enum e) return Enum.GetUnderlyingType(e.GetType()) == typeof(ulong)
                ? JsonValue.Create(Convert.ToUInt64(e)) : JsonValue.Create(Convert.ToInt64(e));
            if (value is IList list)
            {
                var items = new JsonArray();
                foreach (var item in list) items.Add(Write(item, depth + 1));
                return items;
            }
            if (!IsFinite(value)) throw new JsonException("结构包含非有限数值。");
            var obj = new JsonObject();
            foreach (var field in Fields(value.GetType())) obj[field.Name] = Write(field.GetValue(value), depth + 1);
            return obj;
        }

        internal static object? Read(Type type, JsonElement node, Func<string, Type, object?>? resolve = null,
            int depth = 0, object? existing = null)
        {
            if (depth > 32) throw new JsonException("数据嵌套过深。");
            if (node.ValueKind == JsonValueKind.Null) return type.IsValueType ? Activator.CreateInstance(type) : null;
            if (existing == null && ScriptReferences.Supported(type)) return resolve?.Invoke(node.GetString() ?? "null", type);
            if (type == typeof(string)) return node.GetString();
            if (type == typeof(bool)) return node.ValueKind == JsonValueKind.Number ? node.GetInt32() != 0 : node.GetBoolean();
            if (type == typeof(int)) return node.GetInt32();
            if (type == typeof(uint)) return node.GetUInt32();
            if (type == typeof(long)) return node.GetInt64();
            if (type == typeof(ulong)) return node.GetUInt64();
            if (type == typeof(short)) return node.GetInt16();
            if (type == typeof(ushort)) return node.GetUInt16();
            if (type == typeof(byte)) return node.GetByte();
            if (type == typeof(sbyte)) return node.GetSByte();
            if (type == typeof(float)) return node.TryGetSingle(out float f) && float.IsFinite(f) ? f : throw new JsonException();
            if (type == typeof(double)) return node.TryGetDouble(out double d) && double.IsFinite(d) ? d : throw new JsonException();
            if (type.IsEnum) return Enum.Parse(type, node.ToString());
            if (Element(type) is { } element)
            {
                int count = node.GetArrayLength();
                if (count > 1_000_000) throw new JsonException("数组过长。");
                var items = type.IsArray ? (IList)Array.CreateInstance(element, count) : (IList)Activator.CreateInstance(type)!;
                int i = 0;
                foreach (var member in node.EnumerateArray())
                {
                    var value = Read(element, member, resolve, depth + 1);
                    if (type.IsArray) items[i++] = value; else items.Add(value);
                }
                return items;
            }
            if (node.ValueKind != JsonValueKind.Object) throw new JsonException("字段需要对象。");
            var instance = existing ?? (type.IsValueType || type.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null) != null
                ? Activator.CreateInstance(type, true)! : RuntimeHelpers.GetUninitializedObject(type));
            foreach (var field in Fields(type))
            {
                bool found = node.TryGetProperty(field.Name, out var member);
                if (!found && field.Name.Length > 0)
                {
                    string alt = (char.IsLower(field.Name[0]) ? char.ToUpperInvariant(field.Name[0]) : char.ToLowerInvariant(field.Name[0]))
                        + field.Name[1..];
                    found = node.TryGetProperty(alt, out member);
                }
                if (!found)
                    foreach (var alias in field.GetCustomAttributes<FormerlySerializedAsAttribute>())
                        if (node.TryGetProperty(alias.oldName, out member)) { found = true; break; }
                if (found) field.SetValue(instance, Read(field.FieldType, member, resolve, depth + 1));
            }
            if (!IsFinite(instance)) throw new JsonException("字段包含非有限数值。");
            return instance;
        }

        internal static string Remap(string raw, Dictionary<string, string?> ids)
        {
            if (raw.Length < 3 || raw[0] is not ('[' or '{') || !raw.Contains("\"@", StringComparison.Ordinal)) return raw;
            bool changed = false;
            JsonNode? Replace(JsonNode? node)
            {
                if (node is JsonValue text && text.TryGetValue<string>(out var s) && s.Length > 3 &&
                    s[0] == '@' && s[1] is 't' or 'g' or 'c' && s[2] == ':' && ids.TryGetValue(s[3..], out var id))
                {
                    changed = true;
                    return id == null ? null : JsonValue.Create(s[..3] + id);
                }
                if (node is JsonArray list)
                    for (int i = 0; i < list.Count; i++) { var child = Replace(list[i]); if (child != list[i]) list[i] = child; }
                if (node is JsonObject obj)
                    foreach (var (key, child) in obj.ToArray()) { var next = Replace(child); if (next != child) obj[key] = next; }
                return node;
            }
            try { var root = Replace(JsonNode.Parse(raw)); return changed ? root!.ToJsonString() : raw; }
            catch (JsonException) { return raw; }
        }
    }
}
