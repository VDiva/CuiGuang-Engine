using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

// Project once per drag. Each two-pixel cell keeps only its front-most vertex.
internal sealed class VertexSnap
{
    readonly Dictionary<(int, int), (Vector2 Pixel, float Depth, Vector3 World)> cells = [];
    readonly float radius;
    public Vector3? Source { get; }
    public Vector2? Marker { get; private set; }

    public VertexSnap(Scene scene, GameObject[] roots, Matrix4x4 vp, int width, int height,
        float dpi, Vector2 start)
    {
        radius = Math.Clamp(16 * dpi, 12, 48);
        var selected = roots.ToHashSet();
        bool Owns(GameObject node)
        {
            for (var parent = node; parent != null; parent = parent.Parent)
                if (selected.Contains(parent)) return true;
            return false;
        }
        void Index(bool source)
        {
            foreach (var node in scene.Objects)
            {
                if (!node.ActiveInHierarchy || node.Meshes.Count == 0 || Owns(node) != source) continue;
                var world = node.World;
                var transform = world * vp;
                foreach (var mesh in node.Meshes)
                    foreach (ref readonly var vertex in mesh.Vertices.AsSpan())
                    {
                        var q = Vector4.Transform(new Vector4(vertex.Position, 1), transform);
                        if (!(q.W > 0 && q.Z >= 0 && q.Z <= q.W && MathF.Abs(q.X) <= q.W && MathF.Abs(q.Y) <= q.W)) continue;
                        var at = new Vector2((1 + q.X/q.W) * width/2, (1 - q.Y/q.W) * height/2);
                        if (source && Vector2.DistanceSquared(at, start) > radius * radius) continue;
                        var cell = ((int)at.X / 2, (int)at.Y / 2);
                        if (!cells.TryGetValue(cell, out var old) || q.Z/q.W < old.Depth)
                            cells[cell] = (at, q.Z/q.W, Vector3.Transform(vertex.Position, world));
                    }
            }
        }
        Index(true);
        Source = Nearest(start);
        cells.Clear();
        if (Source.HasValue) Index(false);
    }

    Vector3? Nearest(Vector2 point)
    {
        Marker = null;
        var best = radius * radius;
        Vector3? result = null;
        var range = (int)MathF.Ceiling(radius/2);
        int x = (int)point.X / 2, y = (int)point.Y / 2;
        for (int i = x - range; i <= x + range; i++)
            for (int j = y - range; j <= y + range; j++)
                if (cells.TryGetValue((i, j), out var vertex))
                {
                    var distance = Vector2.DistanceSquared(point, vertex.Pixel);
                    if (distance >= best) continue;
                    best = distance;
                    result = vertex.World;
                    Marker = vertex.Pixel;
                }
        return result;
    }

    public Vector3? Offset(Vector2 destination) => Nearest(destination) - Source;
}
