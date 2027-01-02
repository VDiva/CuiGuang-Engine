using System.Diagnostics;
using System.IO;
using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;
using CuiGuang.StudioBridge;

static partial class StudioGameVideoChecks
{
    // Include decoding and frame delivery. Draw only on a new frame so the
    // sampling interval is independent of the hidden swap chain's frame rate.
    public static void BenchmarkMovie(string path)
    {
        const int w=320,h=180;
        var data=File.ReadAllBytes(path);
        nint hwnd=CreateWindowExW(0,"STATIC","MP4 benchmark",0x80000000,0,0,w,h,0,0,0,0);
        if (hwnd==0) throw new Exception("No benchmark window");
        try
        {
            using var renderer = new Renderer();
            using var output = new Renderer.WindowOutput(renderer,hwnd,w,h) { Auxiliary=true };
            var camera = new FlyCamera();
            var frame = new RenderFrame(w,h,camera.View,camera.Projection((float)w/h),
                camera.Position,Vector3.UnitY,1,0,false,false,false,null)
                { Pipeline=new RenderPipelineAsset { PostProcessing=false } };
            var scene = new Scene();
            var movie = new GameObject("Movie");
            var clip = movie.Add(new VideoPlayerComponent { Mute=true });
            scene.Objects.Add(movie);
            using var game = new PlaySession(scene);
            using var host = new GameVideo(game,"",output);
            using var process = Process.GetCurrentProcess();
            clip.Play(data);
            int frames=0;
            double tickMs=0;
            var timer=Stopwatch.StartNew();
            var cpu=process.TotalProcessorTime;
            while (clip.Playback!=null && timer.Elapsed.TotalSeconds<30)
            {
                long transferred=host.TextureTransfers, bytes=host.UploadBytes;
                long start=Stopwatch.GetTimestamp();
                host.Tick(true,false);
                tickMs+=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (host.TextureTransfers!=transferred || host.UploadBytes!=bytes)
                {
                    if (++frames==1)
                        Console.WriteLine($"{renderer.DeviceName} / {clip.VideoWidth}x{clip.VideoHeight} / {clip.DurationSeconds:F2}s / first frame {timer.Elapsed.TotalMilliseconds:F0}ms");
                    output.Present(scene,frame,game);
                }
                Thread.Sleep(4);
            }
            if (frames==0) throw new Exception("No video frames");
            Console.WriteLine($"{frames} frames in {timer.Elapsed.TotalSeconds:F2}s, {host.TextureTransfers} D3D11 transfers, " +
                $"{host.UploadBytes/1048576d:F2} MiB uploaded, {tickMs:F1}ms in Tick, {(process.TotalProcessorTime-cpu).TotalMilliseconds:F0}ms process CPU. {host.FallbackReason}");
        }
        finally { DestroyWindow(hwnd); }
    }

    // Isolate texture routing and attachment costs from the media clock. Use a
    // small unsynchronised output and the same renderer for all sample groups.
    public static unsafe void Benchmark()
    {
        const int w=320,h=180;
        nint hwnd=CreateWindowExW(0,"STATIC","Video benchmark",0x80000000,0,0,w,h,0,0,0,0);
        if (hwnd==0) throw new Exception("No benchmark window");
        try
        {
            using var renderer = new Renderer();
            using var output = new Renderer.WindowOutput(renderer,hwnd,w,h) { Auxiliary=true };
            Console.WriteLine($"{renderer.DeviceName} {w}x{h}, CPU wall time per call, no v-sync");
            var eye = new Vector3(0,0,3);
            var frame = new RenderFrame(w,h,Matrix4x4.CreateLookAt(eye,default,Vector3.UnitY),
                Matrix4x4.CreatePerspectiveFieldOfView(.9f,(float)w/h,.05f,60),eye,Vector3.UnitY,1,0,false,false,false,null)
                { Pipeline=new RenderPipelineAsset { PostProcessing=false } };
            var scene = new Scene();
            using var game = new PlaySession(scene);
            var camera = World.FindMainCamera(World.Create(false))!;
            scene.Objects.Add(camera);
            var movie = new GameObject("Movie");
            var video = movie.Add(new VideoPlayerComponent { TargetTexture="Video" });
            scene.Objects.Add(movie);
            var pixels = new int[1920*1080];
            Array.Fill(pixels,0x2457d8);
            void Upload()
            {
                fixed(int* ptr=pixels) output.UpdateVideo(video,(nint)ptr,1920,1080,1920*4);
            }
            void Draw() => output.Present(scene,frame,game);
            Upload();
            for (int i=0;i<8;i++)
            {
                var screen=new GameObject("Screen");
                screen.Add(new RectTransformComponent { AnchoredPosition=new((i%4-1.5f)*72,(i/4-.5f)*44),SizeDelta=new(64,36) });
                screen.Add(new HudComponent { Color="#FFFFFF",Widget=new UiWidget { Kind=UiKind.RawImage, RenderTexture="Video" } });
                scene.Objects.Add(screen);
            }
            Time("1080p upload + present, 8 views",()=>{Upload();Draw();},8);
            Time("Present 8 views, unchanged video",Draw,16);
            for (int i=0;i<20000;i++)
            {
                var item = new GameObject("Prop");
                item.Add(new ColliderComponent());
                scene.Objects.Add(item);
            }
            // Put all producers after the unrelated scene objects.
            scene.Objects.Remove(movie);
            scene.Objects.Add(movie);
            for (int i=0;i<7;i++)
            {
                var other=new GameObject("Standby");
                other.Add(new VideoPlayerComponent { PlayOnStart=false });
                scene.Objects.Add(other);
            }
            using var host = new GameVideo(game,"",output);
            Time("Tick 8 idle players, 20k objects",()=>host.Tick(true,false),256);
            Time("Present 8 views, 20k objects",Draw,16);
            if (output.RenderTextureView("Video")==null) throw new InvalidOperationException("Missing texture");
        }
        finally { DestroyWindow(hwnd); }
    }

    static void Time(string name,Action action,int batch)
    {
        for(int i=0;i<batch*2;i++) action();
        var samples=new double[21];
        long startBytes=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<samples.Length;i++)
        {
            long start=Stopwatch.GetTimestamp();
            for(int j=0;j<batch;j++) action();
            samples[i]=Stopwatch.GetElapsedTime(start).TotalMicroseconds/batch;
        }
        long bytes=GC.GetAllocatedBytesForCurrentThread()-startBytes;
        Array.Sort(samples);
        Console.WriteLine($"{name,-36} median {samples[10],9:F3} us   p95 {samples[19],9:F3} us   {bytes/(batch*samples.Length)} B/call");
    }
}
