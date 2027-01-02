using System;
using System.Linq;
using System.Numerics;
using CuiGuang.Core;

// A shallow draft swarm. Only the two large actors need full water interaction.
// Each bead samples the same ocean wave spectrum and a delayed local current.
public sealed class Shoal
{
    const float Cell = .15f;
    readonly GameObject sea;
    readonly GameObject[] nodes;
    readonly FluidFieldComponent? flow;
    readonly Vector3[] points;
    readonly Vector4[] ocean;
    readonly Vector2[] home, xz, velocity, current;
    readonly float[] radius, lift;
    readonly int[] bins = new int[2048], next;
    readonly int large;

    public Shoal(Scene scene)
    {
        sea = scene.Objects.First(o => o.Name == "潮海");
        flow = scene.Objects.Select(o => o.Get<FluidFieldComponent>()).FirstOrDefault(f =>
            f is { Vertical:false, Readback:true });
        nodes = scene.Objects.Where(o => o.Name.StartsWith("浮珠 · ", StringComparison.Ordinal)).ToArray();
        int n = nodes.Length;
        points = new Vector3[n];
        ocean = new Vector4[n];
        home = new Vector2[n];
        xz = new Vector2[n];
        velocity = new Vector2[n];
        current = new Vector2[n];
        radius = new float[n];
        lift = new float[n];
        next = new int[n];
        large = -1;
        for (int i = 0; i < n; ++i)
        {
            points[i] = nodes[i].Position;
            home[i] = xz[i] = Plane(points[i]);
            radius[i] = nodes[i].Scale.X;
            lift[i] = radius[i] * (.085f + .14f * MathF.Sin(i * 2.4f));
            if (radius[i] > Cell*.5f) large = i;
        }
    }

    static Vector2 Plane(Vector3 p) => new Vector2(p.X,p.Z);
    static int Hash(int x, int z) => unchecked((x * 73856093 ^ z * 19349663) & 2047);

    void Deflect(int i, Vector2 center, float size)
    {
        var d = xz[i] - center;
        float limit = size + radius[i], l2 = d.LengthSquared();
        if (l2 >= limit * limit) return;
        float length = MathF.Sqrt(l2);
        var n = length > .00001f ? d / length : Vector2.UnitX;
        xz[i] = center + n * limit;
        velocity[i] += n * (MathF.Min(.48f, (limit-length)*4) -
            1.12f*MathF.Min(0, Vector2.Dot(velocity[i],n)));
    }

    void Separate(int i, int j)
    {
        var d = xz[i] - xz[j];
        float limit = radius[i]+radius[j], l2 = d.LengthSquared();
        if (l2 >= limit*limit) return;
        float length = MathF.Sqrt(l2);
        var n = length > .00001f ? d / length : Vector2.UnitX;
        float a = radius[i]*radius[i], b = radius[j]*radius[j];
        float w = b/(a+b);
        var push = n * (limit-length);
        xz[i] += w * push;
        xz[j] -= (1-w) * push;
        float closing = Vector2.Dot(velocity[i]-velocity[j],n);
        if (closing >= 0) return;
        var impulse = -1.19f * closing * n;
        velocity[i] += impulse * w;
        velocity[j] -= impulse * (1-w);
    }

    void Contact(Vector2 hero, Vector2 ball)
    {
        // The single large buoy spans several bins and is tested separately.
        Array.Fill(bins, -1);
        for (int i = 0; i < nodes.Length; ++i)
        {
            if (!nodes[i].Enabled) continue;
            Deflect(i, hero, .32f);
            Deflect(i, ball, .69f);
            if (i == large) continue;
            if (large >= 0 && nodes[large].Enabled) Separate(i, large);
            int x = (int)MathF.Floor(xz[i].X / Cell), z = (int)MathF.Floor(xz[i].Y / Cell);
            for (int dz = -1; dz <= 1; ++dz)
            for (int dx = -1; dx <= 1; ++dx)
                for (int j = bins[Hash(x+dx,z+dz)]; j >= 0; j = next[j])
                    Separate(i,j);
            int bucket = Hash(x,z);
            next[i] = bins[bucket];
            bins[bucket] = i;
        }
    }

    public void Step(float dt, float time, Vector3 hero, Vector3 bigBall)
    {
        if (nodes.Length == 0 || !WaterFlow.SampleSurface(sea, time, points, ocean)) return;
        dt = Math.Clamp(dt,0,.066667f);
        int count = Math.Clamp((int)MathF.Ceiling(dt*60-.00001f),1,4);
        float h = dt/count;
        float response = 1-MathF.Exp(-6.7f*h);
        bool read = flow?.HasSamples == true;
        for (int i = 0; i < nodes.Length; ++i)
        {
            var wave = ocean[i];
            if (!float.IsFinite(wave.W)) continue;
            var ambient = new Vector2(wave.X, wave.Z)*.81f;
            if (read && flow!.TrySample(points[i], out var local) && !local.Solid)
            {
                var wake = Plane(local.Velocity);
                ambient += .57f*wake/MathF.Max(1,wake.Length()/1.45f);
            }
            current[i] = ambient;
        }
        for (int step = 0; step < count; ++step)
        {
            for (int i = 0; i < nodes.Length; ++i)
            {
                if (!nodes[i].Enabled) continue;
                // Weak mooring keeps the shoal within its original patch in a long run.
                var desired = current[i] + (home[i]-xz[i])*.61f;
                velocity[i] = Vector2.Lerp(velocity[i], desired, response);
                xz[i] += h*velocity[i];
            }
            Contact(Plane(hero), Plane(bigBall));
        }
        for (int i = 0; i < nodes.Length; ++i)
        {
            if (!nodes[i].Enabled) continue;
            var s = ocean[i];
            float y = (float.IsFinite(s.W) ? s.W - .032f*s.Y : sea.WorldPosition.Y) + lift[i];
            nodes[i].Position = points[i] = new Vector3(xz[i].X, y, xz[i].Y);
        }
    }
}
