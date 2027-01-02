using CuiGuang.Core;
using System;
using System.Collections.Generic;
using System.Numerics;

static partial class Ocean
{
    // CGS stores a repeated mesh only once, retaining the instance batch after export.
    static Mesh BuoyShell(int n, int m)
    {
        var vertices = new Vertex[(m + 1) * (n + 1)];
        var indices = new List<int>(6 * n * (m - 1));
        var color = new Vector4(.815f, .012f, .118f, 1);
        for (int j = 0; j <= m; j++)
        {
            float v = j / (float)m;
            var (y, ring) = MathF.SinCos(MathF.PI * (v - .5f));
            for (int i = 0; i <= n; i++)
            {
                float u = i / (float)n;
                var (s, c) = MathF.SinCos(MathF.Tau * u);
                var normal = new Vector3(ring * c, y, ring * s);
                int k = j * (n + 1) + i;
                vertices[k] = new Vertex(normal, normal, color, new Vector2(u, 1-v));
                if (i == n || j == m) continue;
                if (j != 0) indices.AddRange([k, k+n+1, k+1]);
                if (j != m-1) indices.AddRange([k+1, k+n+1, k+n+2]);
            }
        }
        // A wider dielectric lobe keeps the highlight visible on the smallest beads.
        return new Mesh(vertices, indices.ToArray(), new Material("朱漆 · 湿润浮子", .26f, .012f, .009f));
    }

    static void Beads()
    {
        var shell = BuoyShell(14, 10);
        var random = new Random(7269);
        float Jitter() => random.NextSingle() - random.NextSingle();
        var occupied = new List<(Vector2 center, float r)>();
        void Place(Vector2 xz, float radius, Mesh model)
        {
            var obj = Add($"浮珠 · {occupied.Count:000}", new Vector3(xz.X, radius * .44f, xz.Y));
            obj.Scale = new Vector3(radius);
            obj.Meshes.Add(model);
            occupied.Add((xz, radius));
        }
        void Scatter(int number, Func<float, Vector2> path)
        {
            int remaining = number;
            for (int trial = 0; remaining > 0 && trial < number * 80; trial++)
            {
                var point = path(random.NextSingle());
                float radius = .040f + .029f * random.NextSingle();
                bool free = true;
                foreach (var (other, r) in occupied)
                {
                    float distance = radius + r + .004f;
                    if (Vector2.DistanceSquared(point, other) >= distance * distance) continue;
                    free = false;
                    break;
                }
                if (!free) continue;
                Place(point, radius, shell);
                remaining--;
            }
            if (remaining > 0) throw new InvalidOperationException("No room for the full shoal");
        }

        // Overlapping eddies pack the leading edge and leave irregular gaps
        // between the two strands that have drifted towards the shallows.
        void Eddy(int count, float x, float z, float dx, float dz, float shear)
        {
            Scatter(count, t =>
            {
                float r = MathF.Sqrt(random.NextSingle());
                var (s, c) = MathF.SinCos(MathF.Tau*t);
                return new Vector2(x + r*(dx*c + shear*s), z + r*dz*s);
            });
        }
        Place(new Vector2(5.97f, 2.22f), .284f, BuoyShell(32, 20));
        Eddy(91, 7.45f, -.62f, .98f, 1.04f, -.52f);
        Eddy(64, 6.39f, 1.41f, .67f, .96f, -.36f);
        Eddy(57, 7.38f, -1.68f, 1.16f, 1.24f, .41f);
        Eddy(20, 7.51f, -3.35f, 1.21f, .7f, -.37f);
        Eddy(42, 5.79f, .12f, 1.09f, 1.4f, -.61f);
        Eddy(35, 2.86f, 1.58f, 1.06f, .43f, .05f);
        Eddy(16, 3.03f, 3.10f, .48f, .56f, .12f);
        Eddy(11, 2.39f, 2.44f, .41f, .39f, .08f);
        Scatter(38, t => new Vector2(1.14f + 4.55f*t + .29f*Jitter(),
            .69f - 2.9f*t*t + 1.67f*Jitter()));
        Scatter(35, t => new Vector2(2.48f + 3.07f*t + .37f*Jitter(),
            2.06f - .76f*MathF.Sin(t*4.82f) + .84f*Jitter()));
        Scatter(11, t => new Vector2(2.38f + 2.5f*t + .27f*Jitter(), 3.43f + .67f*Jitter()));
    }
}
