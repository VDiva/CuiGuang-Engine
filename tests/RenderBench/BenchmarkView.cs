using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

// Timed runs and pixel comparisons must use identical geometry and camera motion.
sealed class BenchmarkView
{
    public const int Frames = 120, Warmup = 32;
    public readonly Scene Scene;
    public int Width => data.Width;
    public int Height => data.Height;
    readonly string mode;
    readonly bool dense;
    readonly GameObject subject;
    readonly Vector3 origin;
    readonly FlyCamera cam = new();
    readonly RenderFrame data;

    public BenchmarkView(string mode)
    {
        this.mode = mode;
        dense = mode.EndsWith("Instances");
        Scene = dense ? World.Create() : Garden.Create();
        var env = new EnvironmentComponent();
        if (mode is "SSR" or "SSR+DoF") env.Reflections = .85f;
        if (mode is "DoF" or "SSR+DoF") env.Aperture = 4;
        if (mode is "NoAO" or "NoPostLights") env.AmbientOcclusion = 0;
        if (mode is "NoBloom" or "NoPostLights") env.Bloom = 0;
        Scene.Objects[1].Components.Add(env);
        if (dense)
        {
            var template = World.Primitive("立方体");
            for (int z = 0; z < 64; ++z)
            for (int x = 0; x < 64; ++x)
            {
                var cube = template.Clone();
                cube.Scale = new(.36f, .25f + (x * 3 + z * 7) % 13 * .068f, .36f);
                cube.Position = new((x - 32) * .55f, cube.Scale.Y / 2, 5 - z * .55f);
                Scene.Objects.Add(cube);
            }
        }
        subject = dense ? Scene.Objects[32 + 3] : Scene.Objects.Single(o => o.Name == "朱漆山门");
        origin = subject.Position;
        int w = dense ? 1280 : 1920, h = dense ? 720 : 1080;
        data = new RenderFrame(w, h, cam.View, cam.Projection((float)w/h), cam.Position,
            World.Sun(Scene.Objects[1]), 1, 0, true, false, false, subject);
    }

    public RenderFrame At(int i)
    {
        float t = i / 60f, s = MathF.Sin(t * MathF.PI);
        cam.Position = dense ? new(0, 6, 10) : new(2.9f*s, 2.15f, 9+2.2f*(MathF.Cos(t*MathF.PI)-1));
        cam.Look(dense ? 0 : -.43f*s, dense ? -.41f : .095f*MathF.Cos(t*2*MathF.PI));
        if (mode is "Drag" or "Instances") subject.Position = origin + new Vector3(.2f*s, .3f*s, 0);
        return data with { CameraPosition = cam.Position, View = cam.View, Time = t };
    }
}
