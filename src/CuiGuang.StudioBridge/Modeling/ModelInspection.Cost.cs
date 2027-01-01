using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using CuiGuang.Core;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelInspection
{
    // Single visible model at full detail. Repeated nodes issue independent
    // draws. Count source images once, independently of sampler references.
    internal sealed record Cost(long faces, long batches, long meshBytes, long skinVertices,
        long secondSet, long imageBytes, long textureBytes, int largest, int unknownImages);

    static Cost Measure(GameObject obj) => new(
        obj.Meshes.Sum(m => (long)m.Indices.Length / 3), obj.Meshes.Count,
        obj.Meshes.Sum(m => (long)Unsafe.SizeOf<Vertex>() * m.VertexCount + 4L * m.Indices.Length),
        0,0,0,0,0,0);

    static Cost Measure(ModelRoot model)
    {
        long faces = 0, batches = 0, bytes = 0, skinVertices = 0, secondSet = 0;
        var scene = model.DefaultScene ?? model.LogicalScenes.FirstOrDefault();
        if (scene != null)
        foreach (var node in Node.Flatten(scene))
        {
            if (node.Mesh == null) continue;
            foreach (var part in node.Mesh.Primitives)
            {
                if (part.GetVertexAccessor("POSITION") is not { } position) continue;
                int count = part.IndexAccessor?.Count ?? position.Count;
                int triangles = part.DrawPrimitiveType switch
                {
                    PrimitiveType.TRIANGLES => count / 3,
                    PrimitiveType.TRIANGLE_STRIP or PrimitiveType.TRIANGLE_FAN => Math.Max(0,count-2),
                    _ => 0
                };
                if (triangles == 0) continue;
                faces += triangles;
                batches++;
                bytes += (long)position.Count * Unsafe.SizeOf<Vertex>() + 12L * triangles;
                if (node.Skin == null || part.GetVertexAccessor("WEIGHTS_0") == null) continue;
                skinVertices += position.Count;
                bytes += position.Count * 32L;
                if (part.GetVertexAccessor("WEIGHTS_1") == null) continue;
                secondSet += position.Count;
                bytes += position.Count * 32L;
            }
        }
        long imageBytes = 0, texels = 0;
        int largest = 0, unknown = 0;
        foreach (var image in model.LogicalImages)
        {
            var data = image.Content.Content.Span;
            imageBytes += data.Length;
            var (w,h) = Size(data);
            if (w is <= 0 or > 65535 || h is <= 0 or > 65535) { unknown++; continue; }
            texels += (long)w*h;
            largest = Math.Max(largest,Math.Max(w,h));
        }
        return new(faces,batches,bytes,skinVertices,secondSet,imageBytes,texels*4,largest,unknown);
    }

    // Read only bounded image headers. Inspecting the asset tree must not decode
    // a full-resolution albedo or allocate a large texture on the GPU.
    static (int Width, int Height) Size(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 24 && data[0] == 137 && data[1..8].SequenceEqual("PNG\r\n\u001a\n"u8)
            && data[12..16].SequenceEqual("IHDR"u8))
            return (BinaryPrimitives.ReadInt32BigEndian(data[16..]),BinaryPrimitives.ReadInt32BigEndian(data[20..]));
        if (data.Length < 4 || data[0] != 255 || data[1] != 216) return default;
        int pos = 2;
        while (pos < Math.Min(data.Length-8,2*1024*1024) && data[pos++] == 255)
        {
            while (pos < data.Length && data[pos] == 255) pos++;
            if (pos + 8 > data.Length) break;
            int tag = data[pos++];
            if (tag is 0xda or 0xd9) break;
            int length = BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
            if (length < 2 || length > data.Length - pos) break;
            if (length >= 7 && tag is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc))
                return (BinaryPrimitives.ReadUInt16BigEndian(data[(pos+5)..]),
                    BinaryPrimitives.ReadUInt16BigEndian(data[(pos+3)..]));
            pos += length;
        }
        return default;
    }
}
