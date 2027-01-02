using System.Numerics;
using System.Runtime.InteropServices;
using CuiGuang.Core;
using CuiGuang.Rendering;
using Vortice.Mathematics;

internal static class WindowOutputChecks
{
    [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    static extern nint CreateWindowExW(uint ex, string cls, string title, uint style,
        int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint hwnd);

    public static void Run()
    {
        foreach (bool warp in new[] { true, false })
        {
            using var gpu = new Renderer(warp);
            if (!warp && gpu.IsSoftware) continue;
            // Keep the temporal history and sample phase in lockstep with the window.
            using var reference = new Renderer(warp);
            nint hwnd = CreateWindowExW(0,"STATIC","WindowOutputChecks",0x80000000,
                0,0,127,81,0,0,0,0);
            if (hwnd==0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                using var output = new Renderer.WindowOutput(gpu,hwnd,127,81) { Auxiliary=true };
                Compare(gpu,reference,output);
                Console.WriteLine($"PASS DXGI vs offscreen pixels, temporal history, resize, custom post, {gpu.DeviceName}");
            }
            finally { DestroyWindow(hwnd); }
        }
    }

    static void Compare(Renderer gpu, Renderer reference, Renderer.WindowOutput output)
    {
        var scene = World.Create(true);
        var cube = SceneObjectFactory.Create(scene,"cube");
        cube.Rotation = new(12,25,11);
        cube.Tint = new(.8f,.32f,.12f,1);
        var look = cube.Add(new PostProcessVolumeComponent { Bloom=.25f, Sharpen=.2f });
        var eye = new Vector3(0,0,4);
        var view = new RenderFrame(127,81,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
            Matrix4x4.CreateOrthographic(3,2,.1f,20),eye,new(.3f,.4f,1),1,0,false,false,false,null);
        var plain = new RenderPipelineAsset { PostProcessing=false };
        var high = new RenderPipelineAsset(RenderPipelinePreset.HDRP) { PerformanceMode=RenderPerformance.High60 };
        int step=0;
        void Check(RenderPipelineAsset pipeline, int w=127, int h=81)
        {
            var frame = view with { Width=w, Height=h, Time=++step/60f, Pipeline=pipeline };
            var expected = reference.Render(scene,frame);
            byte[]? actual=null;
            output.CaptureNextFrame = pixels => actual=pixels.ToArray();
            // A hidden window may report occlusion after the capture has completed.
            output.Present(scene,frame);
            if (actual==null || output.CaptureNextFrame!=null || actual.Length!=w*h*4 ||
                !actual.AsSpan().SequenceEqual(expected) ||
                gpu.InternalWidth!=reference.InternalWidth || gpu.InternalHeight!=reference.InternalHeight)
                throw new InvalidOperationException($"DXGI differs from offscreen on step {step}, {w}x{h}, {pipeline.PerformanceMode}");
        }

        Check(plain);
        Check(high);
        look.TemporalAA=true;
        Check(high);
        cube.Position=new(.11f,0,0);
        Check(high);
        var temporal = high with { TemporalUpscale=true,RenderScale=.85f };
        Check(temporal);
        cube.Position=new(.28f,.05f,0);
        Check(temporal);
        Check(temporal,129,83);
        Check(temporal with { TemporalUpscale=false },129,83);
        look.TemporalAA=false;
        Check(high with { RenderScale=.5f });
        Check(high with { RenderScale=.5f },128,81); // Same internal size, different back buffer.
        Check(high,128,81);
        Check(plain,93,75);

        reference.Pipeline=gpu.Pipeline=new RenderPipeline(plain,graph =>
            graph.SetPostProcess(c => c.Commands.ClearRenderTargetView(c.Resources.Target!,new Color4(.2f,.7f,.1f,1))));
        Check(plain);
        reference.Pipeline=gpu.Pipeline=new RenderPipeline(high,graph =>
            graph.AddPass("Stamp",RenderStage.PostProcess,
                c => c.Commands.ClearRenderTargetView(c.Resources.Target!,new Color4(.8f,.1f,.3f,1))));
        Check(high);
        reference.Pipeline=gpu.Pipeline=RenderPipeline.Default;

        // A failed overlay must not leave a bound back buffer blocking ResizeBuffers.
        output.DrawOverlay = _ => throw new OperationCanceledException();
        try
        {
            output.Present(scene,view with { Pipeline=high });
            throw new InvalidOperationException("Missing overlay exception");
        }
        catch (OperationCanceledException) { }
        finally { output.DrawOverlay=null; }
        Check(plain,101,67);
        Check(high);
    }
}
