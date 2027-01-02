using System.Runtime.InteropServices;
using CuiGuang.Rendering;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;

// Exercise the same GPU path as the windowed player. Capture delayed D3D11
// timestamps without downloading the finished frame for PNG/video encoding.
sealed class SeaBench : IDisposable
{
    [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    static extern nint CreateWindowExW(uint ex, string cls, string title, uint style,
        int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint hwnd);
    public const int Count=360, Delay=16;
    readonly nint hwnd;
    readonly Renderer gpu;
    readonly Renderer.WindowOutput output;
    readonly int[] queries=new int[Count];
    readonly List<Renderer.GpuTiming> times=new();
    public SeaBench(Renderer renderer,int w,int h)
    {
        gpu=renderer;
        if(gpu.IsSoftware)throw new InvalidOperationException("Need hardware D3D11");
        hwnd=CreateWindowExW(0,"STATIC","Tidal",0x80000000,0,0,w,h,0,0,0,0);
        if(hwnd==0)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        output=new Renderer.WindowOutput(gpu,hwnd,w,h){Auxiliary=true,EnableGameResolution=true};
    }
    public void Submit(Scene scene,RenderFrame frame,SceneParticles particles,int i)
    {
        output.Present(scene,frame,particles:particles);
        if(gpu.InternalWidth!=frame.Width||gpu.InternalHeight!=frame.Height||gpu.ActiveFluidFields!=1||gpu.FluidEmitterCount!=3)
            throw new InvalidOperationException("Unexpected resolution or simulation");
        if(i>=0&&i<Count)queries[i]=gpu.FrameNumber;
        if(i>=Delay && gpu.TimingFor(queries[i-Delay]) is {} timing) times.Add(timing);
        if(i!=Count+Delay-1)return;
        if(times.Count<Count/2)throw new InvalidOperationException("Insufficient GPU samples");
        string Stats(Func<Renderer.GpuTiming,double> get)
        {
            var samples=times.Select(get).Order().ToArray();
            double median=.5*(samples[(samples.Length-1)/2]+samples[samples.Length/2]);
            return $"{median:F2} / {samples[(int)Math.Ceiling(samples.Length*.95)-1]:F2}";
        }
        Console.WriteLine($"D3D11, hidden DXGI, native resolution, 60Hz time step. GPU med / p95 ms, {times.Count}/{Count} frames after 120 warmup.");
        Console.WriteLine($"Total {Stats(t=>t.Total)}, transparent {Stats(t=>t.Transparent)}, LiveFlow {Stats(t=>t.Fluid)}");
    }
    public void Dispose(){output.Dispose();DestroyWindow(hwnd);}
}
