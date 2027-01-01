using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using SharpGLTF.Schema2;

namespace CuiGuang.Modeling;

// FBX 7.4 binary, Y-up right-handed, in metres. Only uses the self-contained
// GLB staged by the editor. No external texture files or converters are needed.
internal static partial class FbxWriter
{
    const int Version = 7400;
    const long Ticks = 46_186_158_000;
    const string Creator = "CuiGuang Engine";

    internal static void Write(string glbPath, string fbxPath)
    {
        using var input = File.OpenRead(glbPath);
        if (input.Length > 128L << 20) throw new InvalidDataException("导出 FBX 的源模型超过 128 MiB。");
        var scene = new Export(ModelRoot.ReadGLB(input));
        var stream = new FileStream(fbxPath, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (stream)
            using (var output = new BinaryWriter(stream, Encoding.UTF8))
                scene.Save(output);
        }
        catch
        {
            File.Delete(fbxPath);
            throw;
        }
    }

    sealed class Element(string key, params object[] values)
    {
        public readonly string Key = key;
        public readonly List<Element> Children = [];
        public Element Add(string id, params object[] props)
        {
            var child = new Element(id, props);
            Children.Add(child);
            return child;
        }
        public void Property(string name, string type, object value, string hint = "", string flags = "")
            => Add("P", name, type, hint, flags, value);
        public void Vector(string name, string type, Vector3 v, string flags = "")
            => Add("P", name, type, "", flags, (double)v.X, (double)v.Y, (double)v.Z);

        // A 7.4 record starts with an absolute end offset, property count
        // and property byte length. Patch the offsets after array compression.
        public void Write(BinaryWriter writer)
        {
            var stream = writer.BaseStream;
            long header = stream.Position;
            writer.Write(0);
            writer.Write(values.Length);
            writer.Write(0);
            writer.Write((byte)Key.Length);
            writer.Write(Encoding.ASCII.GetBytes(Key));
            long start = stream.Position;
            foreach (var value in values)
            {
                switch (value)
                {
                    case int i: writer.Write((byte)'I'); writer.Write(i); break;
                    case long l: writer.Write((byte)'L'); writer.Write(l); break;
                    case double d: writer.Write((byte)'D'); writer.Write(d); break;
                    case bool b: writer.Write((byte)'C'); writer.Write(b); break;
                    case string s:
                        writer.Write((byte)'S');
                        writer.Write(Encoding.UTF8.GetByteCount(s));
                        writer.Write(Encoding.UTF8.GetBytes(s));
                        break;
                    case byte[] bytes: writer.Write((byte)'R'); writer.Write(bytes.Length); writer.Write(bytes); break;
                    case double[] a: ArrayData(writer, 'd', a); break;
                    case float[] a: ArrayData(writer, 'f', a); break;
                    case int[] a: ArrayData(writer, 'i', a); break;
                    case long[] a: ArrayData(writer, 'l', a); break;
                    default: throw new InvalidDataException($"无效的 FBX 属性 {Key}。");
                }
            }
            int size = checked((int)(stream.Position - start));
            foreach (var child in Children) child.Write(writer);
            if (Children.Count != 0 || values.Length == 0) writer.Write(new byte[13]);
            long end = stream.Position;
            if (end > 128L << 20) throw new InvalidDataException("FBX 超过 128 MiB，请减小模型或贴图后重试。");
            stream.Position = header;
            writer.Write((int)end);
            stream.Position += 4;
            writer.Write(size);
            stream.Position = end;
        }

        static void ArrayData<T>(BinaryWriter writer, char type, T[] data) where T : unmanaged
        {
            writer.Write((byte)type);
            writer.Write(data.Length);
            var bytes = MemoryMarshal.AsBytes(data.AsSpan());
            if (bytes.Length < 256)
            {
                writer.Write(0);
                writer.Write(bytes.Length);
                writer.Write(bytes);
                return;
            }
            writer.Write(1);
            var stream = writer.BaseStream;
            writer.Write(0);
            long start = stream.Position;
            using (var zip = new ZLibStream(stream, CompressionLevel.Fastest, leaveOpen: true)) zip.Write(bytes);
            long end = stream.Position;
            stream.Position = start - 4;
            writer.Write(checked((int)(end - start)));
            stream.Position = end;
        }
    }

    sealed partial class Export(ModelRoot model)
    {
        readonly Element objects = new("Objects"), connections = new("Connections");
        readonly Dictionary<Node,long> nodes = [];
        readonly HashSet<Node> joints = model.LogicalSkins.SelectMany(s => s.Joints).ToHashSet();
        long nextId = 1000;
        long Id() => ++nextId;
        static string Name(string? name, string kind) => (name ?? "").Replace("\0", "") + "\0\u0001" + kind;
        void Link(long source, long target) => connections.Add("C", "OO", source, target);
        void Link(long source, long target, string property) => connections.Add("C", "OP", source, target, property);
        static long Time(float seconds) => checked((long)Math.Round((double)seconds * Ticks));
        static int FrameRate(JsonNode? extra, int fallback) =>
            extra is JsonObject obj && obj["cuiguangFps"] is JsonValue fps &&
                fps.TryGetValue<int>(out int rate) && rate is >= 1 and <= 240
                ? rate : fallback;

        public void Save(BinaryWriter writer)
        {
            foreach (var node in model.LogicalNodes) nodes.Add(node, Id());
            foreach (var node in model.LogicalNodes) WriteNode(node);
            foreach (var clip in model.LogicalAnimations) WriteClip(clip);
            if (model.LogicalMeshes.Count == 0 && model.LogicalAnimations.Count == 0)
                throw new InvalidDataException("没有可导出的网格或动画。");

            writer.Write("Kaydara FBX Binary  \0\x1a\0"u8);
            writer.Write(Version);
            var header = new Element("FBXHeaderExtension");
            header.Add("FBXHeaderVersion", 1003);
            header.Add("FBXVersion", Version);
            header.Add("EncryptionType", 0);
            var date = header.Add("CreationTimeStamp");
            date.Add("Version", 1000);
            date.Add("Year", 1970);
            date.Add("Month", 1);
            date.Add("Day", 1);
            foreach (var unit in new[]{"Hour","Minute","Second","Millisecond"}) date.Add(unit, 0);
            header.Add("Creator", Creator);
            header.Write(writer);
            new Element("FileId", Convert.FromHexString("28B32AEBB624CCC2BFC8B02AA92BFCF1")).Write(writer);
            new Element("CreationTime", "1970-01-01 10:00:00:000").Write(writer);
            new Element("Creator", Creator).Write(writer);
            var settings = new Element("GlobalSettings");
            settings.Add("Version", 1000);
            var props = settings.Add("Properties70");
            props.Property("UpAxis","int",1,"Integer");
            props.Property("UpAxisSign","int",1,"Integer");
            props.Property("FrontAxis","int",2,"Integer");
            props.Property("FrontAxisSign","int",1,"Integer");
            props.Property("CoordAxis","int",0,"Integer");
            props.Property("CoordAxisSign","int",1,"Integer");
            props.Property("UnitScaleFactor","double",100d,"Number");
            props.Property("OriginalUnitScaleFactor","double",100d,"Number");
            int fps = FrameRate(model.Extras, 24);
            props.Property("TimeMode","enum",fps switch { 24 => 11, 25 => 10, 30 => 6, 60 => 3, _ => 14 });
            props.Property("CustomFrameRate","double",(double)fps,"Number");
            props.Property("TimeSpanStart","KTime",0L,"Time");
            props.Property("TimeSpanStop","KTime",Time(model.LogicalAnimations.Select(a=>a.Duration).DefaultIfEmpty(1).Max()),"Time");
            settings.Write(writer);
            var docs = new Element("Documents");
            docs.Add("Count", 1);
            var scene = docs.Add("Document", Id(), "Scene", "Scene");
            scene.Add("Properties70");
            scene.Add("RootNode", 0L);
            docs.Write(writer);
            new Element("References").Write(writer);
            var defs = new Element("Definitions");
            defs.Add("Version", 100);
            defs.Add("Count", objects.Children.Count + 1);
            defs.Add("ObjectType", "GlobalSettings").Add("Count", 1);
            foreach (var group in objects.Children.GroupBy(o=>o.Key))
                defs.Add("ObjectType", group.Key).Add("Count", group.Count());
            defs.Write(writer);
            objects.Write(writer);
            connections.Write(writer);
            var takes = new Element("Takes");
            takes.Add("Current", "");
            takes.Write(writer);
            writer.Write(new byte[13]);
            writer.Write(Convert.FromHexString("FABCAB09D0C8D466B176FB831CF7267E"));
            writer.Write(new byte[16 - writer.BaseStream.Position % 16 + 4]);
            writer.Write(Version);
            writer.Write(new byte[120]);
            writer.Write(Convert.FromHexString("F85A8C6ADEF5D97EECE90CE3758F290B"));
        }

        void WriteNode(Node node)
        {
            var id = nodes[node];
            string name = node.Name ?? $"Node{node.LogicalIndex}";
            bool bone = joints.Contains(node);
            var item = objects.Add("Model", id, Name(name,"Model"), node.Mesh != null ? "Mesh" : bone ? "LimbNode" : "Null");
            item.Add("Version", 232);
            var p = item.Add("Properties70");
            var tr = node.LocalTransform.GetDecomposed();
            p.Vector("Lcl Translation","Lcl Translation",tr.Translation,"A");
            p.Vector("Lcl Rotation","Lcl Rotation",Euler(tr.Rotation),"A");
            p.Vector("Lcl Scaling","Lcl Scaling",tr.Scale,"A");
            p.Property("InheritType","enum",1);
            p.Property("RotationActive","bool",1);
            item.Add("Shading", true);
            item.Add("Culling", "CullingOff");
            Link(id, node.VisualParent == null ? 0 : nodes[node.VisualParent]);
            if (node.Mesh != null) WriteMesh(node);
            if (!bone) return;
            var attr = Id();
            objects.Add("NodeAttribute", attr, Name(name,"NodeAttribute"), "LimbNode").Add("TypeFlags", "Skeleton");
            Link(attr, id);
            if (node.Extras is JsonObject extras && extras["cuiguangTail"] is JsonArray { Count:3 } end)
                p.Vector("cuiguangTail","Vector3D",new(end[0]!.GetValue<float>(), end[1]!.GetValue<float>(), end[2]!.GetValue<float>()),"U");
        }
    }
}
