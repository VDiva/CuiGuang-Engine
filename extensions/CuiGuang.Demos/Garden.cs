using System;
using System.Collections.Generic;
using System.Numerics;
using static System.MathF;

namespace CuiGuang.Core;

/// <summary>
/// 云霞渡. The demonstration scene is authored in metres. Each generated object
/// has a local pivot, with one indexed draw batch per surface, not per tile/leaf.
/// </summary>
public static partial class Garden
{
    public static Scene Create()
    {
        var scene = new Builder().Build();
        scene.Objects.InsertRange(0, World.Create(empty: true).Objects);
        return scene;
    }

    private sealed partial class Builder
    {
        private static readonly Material
            Stone = new("青石", .82f, Kind: 2),
            Rock = new("山岩", .93f, Kind: 2),
            Wood = new("朱漆", .42f, .04f, .026f, 3),
            Bark = new("树皮", .91f, Kind: 3),
            Tile = new("黛瓦", .37f, .05f, 0, 5),
            Brass = new("鎏金", .33f, .66f, .05f),
            Leaf = new("枝叶", .81f, 0, .055f, 4),
            Silk = new("灯笼 · 绢", .58f, 0, 1.45f, 6),
            Paper = new("石灯 · 和纸", .69f, 0, 2.6f, 6),
            Lake = new("碧水", .13f, 0, 0, 1);

        private static readonly Vector3 X = Vector3.UnitX, Y = Vector3.UnitY, Z = Vector3.UnitZ;
        private readonly Scene scene = new() { Name = "云霞渡" };
        private readonly Random random = new(706);
        private readonly Dictionary<Material, Batch> batches = new();
        private GameObject group = null!;
        private GameObject? node;
        private Vector3 nodePivot;
        private Batch batch = null!;

        private sealed class Batch
        {
            public readonly List<Vertex> Vertices = new();
            public readonly List<int> Indices = new();
        }

        internal Scene Build()
        {
            var gate = Group("山门建筑", new(0, .63f, GateZ));
            var path = Group("庭院石径", new(0, .125f, 2.89f));
            var trees = Group("庭院草木", new(.275f, 0, 1.9f));
            var lake = Group("湖岸远景", new(0, 0, 0));
            var hanging = Group("檐下花灯", new(0, 3.26f, -.82f), gate);
            var lamps = Group("引路石灯", new(0, .13f, 2.89f), path);

            group = lake;
            Begin("烟波湖", new(0, -.45f, 0), Lake);
            Quad(new(-80, -.45f, -80), new(-80, -.45f, 80), new(80, -.45f, 80),
                 new(80, -.45f, -80), C(0x36867E), Y);
            group = path; Terrace();
            group = gate; Gate();
            foreach (int side in new[] { -1, 1 })
            {
                var x = side * 1.77f;
                group = hanging;
                HangingLight(new(side * 1.64f, 3.26f, -.82f), side);
                group = lamps;
                StoneLight(new(x, .13f, 1.4f), side > 0 ? "石灯 · 右前" : "石灯 · 左前");
                StoneLight(new(x, .13f, 4.38f), side > 0 ? "石灯 · 右后" : "石灯 · 左后");
                group = lake; Shore(side);
            }
            group = trees;
            Maple();
            Pine();
            FallenLeaves();
            group = lake; FarShore();
            Flush();
            return scene;
        }

        private GameObject Group(string name, Vector3 pivot, GameObject? parent = null)
        {
            var obj = new GameObject(name) { Parent = parent, WorldPosition = pivot };
            scene.Objects.Add(obj);
            return obj;
        }

        private void Begin(string name, Vector3 pivot, Material material)
        {
            Flush();
            node = new GameObject(name) { Parent = group, WorldPosition = pivot };
            nodePivot = node.WorldPosition;
            Use(material);
        }

        private void Use(Material material)
        {
            if (!batches.TryGetValue(material, out var current))
                batches[material] = current = new Batch();
            batch = current;
        }

        private void Flush()
        {
            if (node == null) return;
            foreach (var (material, data) in batches)
                if (data.Indices.Count > 0)
                    node.Meshes.Add(new Mesh(data.Vertices.ToArray(), data.Indices.ToArray(), material));
            scene.Objects.Add(node);
            batches.Clear();
        }

        private static Vector3 C(int rgb) => new((rgb >> 16) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f);
        private float Rand(float min, float max) => min + (max - min) * random.NextSingle();
        private Vector3 Vary(Vector3 color, float d = .08f) => color * Rand(1 - d, 1 + d);
        private static Vector3 Unit(Vector3 v) => v.LengthSquared() < 1e-14f ? Y : Vector3.Normalize(v);
        private void VertexAt(Vector3 v, Vector3 n, Vector3 color, float u, float t) =>
            batch.Vertices.Add(new Vertex(v - nodePivot, n, new Vector4(Vector3.Clamp(color, Vector3.Zero, Vector3.One), 1), new Vector2(u, t)));

        private void Tri(Vector3 a, Vector3 b, Vector3 c, Vector3 color, Vector3 outward)
        {
            var n = Unit(Vector3.Cross(b - a, c - a));
            if (Vector3.Dot(n, outward) < 0) { n = -n; (b, c) = (c, b); }
            var i = batch.Vertices.Count;
            VertexAt(a, n, color, 0, 0); VertexAt(b, n, color, 1, 0); VertexAt(c, n, color, 1, 1);
            Indices(i, i + 1, i + 2);
        }

        private void Indices(int a, int b, int c)
        {
            batch.Indices.Add(a);
            batch.Indices.Add(b);
            batch.Indices.Add(c);
        }

        private void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 color, Vector3 outward)
        {
            var n = Unit(Vector3.Cross(c - a, d - b));
            if (Vector3.Dot(n, outward) < 0) { n = -n; (b, d) = (d, b); }
            int i = batch.Vertices.Count;
            VertexAt(a, n, color, 0, 0); VertexAt(b, n, color, 1, 0);
            VertexAt(c, n, color, 1, 1); VertexAt(d, n, color, 0, 1);
            Indices(i, i + 1, i + 2);
            Indices(i, i + 2, i + 3);
        }

        private void Box(Vector3 center, float w, float h, float d, Vector3 color) =>
            Solid(center, X * (w * .5f), Y * (h * .5f), Z * (d * .5f), color);

        private void Solid(Vector3 center, Vector3 a, Vector3 b, Vector3 c, Vector3 color)
        {
            FacePair(a, b, c); FacePair(c, a, b); FacePair(b, c, a);
            void FacePair(Vector3 u, Vector3 v, Vector3 n)
            {
                var p = center + n;
                Quad(p - u - v, p + u - v, p + u + v, p - u + v, color, n);
                p = center - n;
                Quad(p - u - v, p + u - v, p + u + v, p - u + v, color, -n);
            }
        }

        // Square section on a diagonal across the front elevation.
        private void Rail(Vector3 a, Vector3 b, float width, float depth, Vector3 color)
        {
            var side = Unit(Vector3.Cross(b - a, Z)) * (width * .5f);
            Solid((a + b) * .5f, side, (b - a) * .5f, Z * (depth * .5f), color);
        }

        private void Tube(Vector3 start, Vector3 end, float r, float r2, Vector3 color, int steps = 10, bool caps = false)
        {
            var delta = end - start;
            var axis = Unit(delta);
            var u = Unit(Vector3.Cross(axis, Abs(axis.Z) > .96f ? Y : Z));
            var v = Vector3.Cross(axis, u);
            var normalOffset = axis * ((r - r2) / Max(.001f, delta.Length()));
            int first = batch.Vertices.Count;
            for (var k = 0; k <= steps; k++)
            {
                var t = (float)k / steps;
                var dir = u * Cos(Tau * t) + v * Sin(Tau * t);
                var normal = Unit(dir + normalOffset);
                var lo = start + dir * r;
                var hi = end + dir * r2;
                VertexAt(lo, normal, color, t, 0);
                VertexAt(hi, normal, color, t, 1);
                if (k == 0) continue;
                int i = first + 2 * k;
                Indices(i - 2, i, i + 1); Indices(i - 2, i + 1, i - 1);
            }
            if (!caps) return;
            for (int k = 0; k < steps; k++)
            {
                var a = u * Cos(Tau * k / steps) + v * Sin(Tau * k / steps);
                var b = u * Cos(Tau * (k + 1) / steps) + v * Sin(Tau * (k + 1) / steps);
                Tri(start, start + r * a, start + r * b, color, -axis);
                Tri(end, end + r2 * a, end + r2 * b, color, axis);
            }
        }
    }
}
