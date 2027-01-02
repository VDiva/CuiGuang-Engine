using CuiGuang.Core;
using CuiGuang.Rendering;
using System.Numerics;
using System.Runtime.InteropServices;

static class LiveFlowBench
{
    const int Width = 1920, Height = 1080, Warmup = 60, Count = 180, Delay = 16;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern nint CreateWindowExW(uint ex, string cls, string title, uint style,
        int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint hwnd);

    public static void Run()
    {
        using var gpu = new Renderer { EnableGpuProfiling = true };
        if (gpu.IsSoftware) throw new InvalidOperationException("Hardware D3D11 required for --bench");
        Console.WriteLine($"LiveFlow isolated test only | {gpu.DeviceName} | D3D11 timestamp queries, hidden DXGI, {Width}x{Height}");
        Console.WriteLine($"BuiltIn forward High60, native scale, no post, weather, pixel or simulation readback. " +
            $"60 Hz scene clock, {Warmup} warmup + {Count} sampled frames per case, uncapped submissions.");
        Console.WriteLine("One full-screen XY field, 8 m, three moving emitters. GPU ms median / p95. " +
            "Frame includes solver and drawing. Solver includes only frames that stepped. Transparent includes surface drawing.");
        nint hwnd = CreateWindowExW(0, "STATIC", "LiveFlow", 0x80000000, 0, 0, Width, Height, 0, 0, 0, 0);
        if (hwnd == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            using var output = new Renderer.WindowOutput(gpu, hwnd, Width, Height) { Auxiliary = true, EnableGameResolution = true };
            Measure(gpu, output, FluidDisplay.Hidden, 0, 0);
            Measure(gpu, output, FluidDisplay.Dye, 128, 30);
            Measure(gpu, output, FluidDisplay.Dye, 256, 60);
            Measure(gpu, output, FluidDisplay.Tracks, 256, 60);
            Measure(gpu, output, FluidDisplay.Water, 256, 60);
        }
        finally { DestroyWindow(hwnd); }
    }

    static string Stats(IEnumerable<double> values)
    {
        var a = values.Order().ToArray();
        if (a.Length == 0) return "-";
        double median = .5 * (a[(a.Length - 1) / 2] + a[a.Length / 2]);
        return $"{median:F3}/{a[(int)Math.Ceiling(a.Length * .95) - 1]:F3}";
    }

    static void Measure(Renderer gpu, Renderer.WindowOutput output, FluidDisplay mode, int side, int hz)
    {
        var scene = new Scene();
        var sources = new GameObject[side > 0 ? 3 : 0];
        bool tracks = mode == FluidDisplay.Tracks;
        if (side > 0)
        {
            var owner = new GameObject("Field");
            owner.Add(new FluidFieldComponent { Display = mode, Size = 8, Vertical = true, Readback = false,
                Resolution = side, UpdateRate = hz, PressureIterations = 8, TrailsOnly = tracks });
            scene.AddObject(owner);
            for (int j = 0; j < sources.Length; j++)
            {
                var obj = sources[j] = new GameObject($"Source {j}");
                obj.Add(new FluidEmitterComponent { Radius = .55f, Swirl = j == 1 ? -2 : 2, Density = 4 });
                scene.AddObject(obj);
            }
        }
        var eye = new Vector3(0, 0, 7);
        var view = new RenderFrame(Width, Height, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
            Matrix4x4.CreateOrthographic(8, 8f * Height / Width, .1f, 20), eye, Vector3.UnitZ, 1, 0, false, false, false, null)
            { Pipeline = new() { PerformanceMode = RenderPerformance.High60, PostProcessing = false, Weather = false } };
        // Fetch by frame ID after a delay. A busy query ring may skip frames.
        var pending = new (int Frame, bool Step)[Count];
        var times = new List<Renderer.GpuTiming>();
        var solve = new List<double>();
        for (int i = -Warmup; i < Count + Delay; i++)
        {
            float t = (i + Warmup) / 60f;
            for (int j = 0; j < sources.Length; j++)
                sources[j].Position = new(2.6f * MathF.Sin(1.2f * t + 2*j), 1.4f * MathF.Cos(2.3f * t + j), 0);
            output.Present(scene, view with { Time = t });
            if (gpu.InternalWidth != Width || gpu.InternalHeight != Height || gpu.FluidReadbacks != 0 ||
                gpu.FluidEmitterCount != sources.Length || gpu.ActiveFluidFields != (side > 0 ? 1 : 0))
                throw new InvalidOperationException("Unexpected resolution, field configuration or readback");
            if (i >= 0 && i < Count) pending[i] = (gpu.FrameNumber, gpu.FluidSteps > 0);
            if (i < Delay) continue;
            var sample = pending[i - Delay];
            if (gpu.TimingFor(sample.Frame) is not { } timing) continue;
            times.Add(timing);
            if (sample.Step) solve.Add(timing.Fluid);
        }
        if (times.Count < Count / 2 || (side > 0 && !solve.Any(ms => ms > 0)))
            throw new InvalidOperationException($"Insufficient hardware timestamps ({times.Count} frames, {solve.Count} steps)");
        string label = side == 0 ? "Empty" : $"{mode} {side}^2 {hz}Hz Jacobi={(tracks ? 0 : 8)}";
        Console.WriteLine($"{label,-30} MSAA={gpu.Samples}  frames={times.Count}  steps={solve.Count}  " +
            $"frame={Stats(times.Select(v => v.Total))}  solver={Stats(solve)}  transparent={Stats(times.Select(v => v.Transparent))}");
    }
}
