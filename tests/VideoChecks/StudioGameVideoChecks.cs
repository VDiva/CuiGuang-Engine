using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using CuiGuang.Core;
using CuiGuang.Rendering;
using CuiGuang.StudioBridge;
using CuiGuang.Runtime;

// Use the real Studio decoder, D3D upload and presentation path on a hidden WARP window.
static partial class StudioGameVideoChecks
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint CreateWindowExW(uint ex, string cls, string name, uint style,
        int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint hwnd);

    static byte[] GreenPicture()
    {
        // Opaque green fallback (one 24-bit BMP pixel).
        var bmp = new byte[58];
        bmp[0]=66; bmp[1]=77; bmp[2]=58; bmp[10]=54; bmp[14]=40;
        bmp[18]=1; bmp[22]=1; bmp[26]=1; bmp[28]=24; bmp[55]=255;
        return bmp;
    }

    // Inject known RV32 pixels. Read the composited backbuffer before flip-discard,
    // independently of the decoder's timing and color conversion.
    static void CheckTextureRouting(Renderer renderer, Renderer.WindowOutput output, int width, int height)
    {
        var scene = new Scene();
        var source = new GameObject("Movie");
        var video = source.Add(new VideoPlayerComponent { TargetTexture="  Intro  " });
        var monitor = World.Primitive("立方体");
        var display = monitor.Add(new CaptureDisplayComponent { Channel="Intro", Slot=0 });
        scene.Objects.AddRange([source,monitor]);

        UiWidget ImageAt(int offset)
        {
            var image = new GameObject($"Screen {offset}");
            image.Add(new RectTransformComponent { SizeDelta=new(32,32), AnchoredPosition=new(offset,0) });
            var widget = new UiWidget { Kind=UiKind.RawImage, RenderTexture="Intro " };
            image.Add(new HudComponent { Text="", Color="#FFFFFF", Widget=widget });
            scene.Objects.Add(image);
            return widget;
        }
        var left = ImageAt(-50);
        left.PreserveAspect = true;
        left.Picture = GreenPicture();
        var right = ImageAt(50);
        using var session = new PlaySession(scene);
        var eye = new Vector3(0,0,3);
        var frame = new RenderFrame(width,height,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
            Matrix4x4.CreatePerspectiveFieldOfView(.9f,(float)width/height,.05f,60),eye,Vector3.UnitY,1,0,false,false,false,null)
            { Pipeline=new RenderPipelineAsset { PostProcessing=false } };
        byte[] pixels = [];
        void Draw()
        {
            output.CaptureNextFrame = data => pixels=data;
            output.Present(scene,frame,session);
        }
        int Pixel(int x,int y=0) => BitConverter.ToInt32(pixels,((height/2+y)*width+width/2+x)*4) & 0xffffff;
        void Check(bool valid,string stage)
        {
            if (!valid) throw new Exception($"Video RenderTexture {stage}: left #{Pixel(-50):X6}, mesh #{Pixel(0):X6}, right #{Pixel(50):X6}");
        }
        unsafe void Upload(int color,int w)
        {
            int* data = stackalloc int[w*2];
            new Span<int>(data,w*2).Fill(color);
            output.UpdateVideo(video,(nint)data,w,2,w*4);
        }

        const int red=0xff0000, blue=0x0000ff, green=0x00ff00;
        Draw();
        int material = Pixel(0), background = Pixel(50), outside = Pixel(0,-36);
        Check(Pixel(-50)==green,"initial picture");
        Upload(red,4);
        Draw();
        Check(Pixel(-50)==red && Pixel(50)==red && Pixel(0,-36)==outside,"shared RawImages without overlay");
        Check(Pixel(-50,-12)!=red && Pixel(50,-12)==red,"per-receiver aspect ratio");
        // The mesh is tone mapped, so test channel dominance instead of exact RGB.
        Check((Pixel(0)>>16) > (Pixel(0)&255)+60,"mesh red");
        var original = output.RenderTextureView("Intro");
        Check(original != null && output.RenderTextureView("intro") == null,"named view");
        var camera = source.Add(new SceneCaptureComponent { Channel="Intro", Width=32, Height=32, CullingMask=0 });
        Draw();
        Check(renderer.CaptureView("Intro")==null && output.RenderTextureView("Intro")==original,"video priority");
        video.Enabled = false;
        Draw();
        Check(renderer.CaptureView("Intro")!=null && output.RenderTextureView("Intro")==null &&
            Pixel(-50)==green && Pixel(50)==background,"camera and image fallbacks on disable");
        video.Enabled = true;
        Draw();
        Check(renderer.CaptureView("Intro")==null && output.RenderTextureView("Intro")==original,"resume previous frame");
        camera.Enabled = false;
        var filtered = new Scene();
        filtered.Objects.AddRange(scene.Objects.Skip(1));
        output.Present(filtered,frame,session);
        Check(output.RenderTextureView("Intro")==null,"filtered view hides the source");
        source.Enabled = false;
        Draw();
        Check(Pixel(-50)==green && Pixel(50)==background,"inactive owner restores both fallbacks");
        source.Enabled = true;
        Draw();
        Check(output.RenderTextureView("Intro")==original && Pixel(50)==red,"reactivate without a second upload");
        var raw = scene.Objects[^1];
        scene.Objects[^1] = new GameObject("Replacement");
        Draw();
        Check(Pixel(50)==background,"same-length object replacement");
        scene.Objects[^1] = raw;
        display.Slot = 1;
        right.RenderTexture = "intro";
        Draw();
        Check(Pixel(0)==material && Pixel(50)==background && Pixel(-50)==red,"mesh slot and case-sensitive rebinding");
        display.Slot = 0;
        right.RenderTexture = "Intro";
        Upload(blue,2);
        Draw();
        Check(Pixel(-50,-12)==blue && Pixel(50)==blue && (Pixel(0)&255) > (Pixel(0)>>16)+60,"resized frame");
        video.TargetTexture = " ";
        Draw();
        Check(Pixel(0)==blue && Pixel(-50)==green,"legacy overlay after unbinding");
        video.TargetTexture = "Intro";
        Draw();
        Check(Pixel(-50)==blue && Pixel(50)==blue,"rebind without uploading");
        output.ClearVideo(video);
        Check(output.RenderTextureView("Intro") == null,"release named view");
        Draw();
        Check(Pixel(-50)==green && Pixel(50)==background && Pixel(0)==material,"clear and restore fallbacks");
        Console.WriteLine($"PASS  Video RenderTexture / shared RawImages / aspect / mesh slot / camera / resize / overlay / clear on {renderer.DeviceName}");
    }

    public static async Task Run(string root, bool forceSoftware=true)
    {
        const int width=160, height=120;
        nint hwnd = CreateWindowExW(0,"STATIC","Studio video",0x80000000,0,0,width,height,0,0,0,0);
        if (hwnd == 0) throw new Exception("Failed to create test window");
        try
        {
            using var renderer = new Renderer(forceSoftware);
            using var output = new Renderer.WindowOutput(renderer,hwnd,width,height);
            CheckTextureRouting(renderer,output,width,height);
            var camera = new FlyCamera();
            var frame = new RenderFrame(width,height,camera.View,camera.Projection((float)width/height),
                camera.Position,Vector3.UnitY,1,0,false,false,false,null);
            var scene = World.Create(false);
            var owner = new GameObject("Studio intro");
            scene.Objects.Add(owner);
            var clip = owner.Add(new VideoPlayerComponent { File="Assets/Video/test.avi", Mute=true });
            string? error = null;
            clip.OnError += message => error=message;
            using var session = new PlaySession(scene);
            session.Start(projectRoot:root);
            using var video = new GameVideo(session,root,output);

            void Draw(bool game = true, bool paused = false)
            {
                if (!paused) session.Step(.016f);
                video.Tick(game,paused);
                if (error != null) throw new Exception(error);
                output.Present(scene,frame,game ? session : null,previewUi:!game);
            }
            async Task Until(Func<bool> done, string stage, bool paused = false)
            {
                var timer = Stopwatch.StartNew();
                do
                {
                    Draw(paused:paused);
                    if (done()) return;
                    if (paused && !video.NeedsTick) throw new Exception($"Studio slept before {stage}");
                    if (timer.Elapsed.TotalSeconds > 12) throw new TimeoutException($"Studio {stage}");
                    await Task.Delay(16);
                } while (true);
            }

            await Until(() => clip.IsPrepared,"paused first frame",paused:true);
            if (clip.IsPlaying || clip.VideoWidth != 64 || clip.VideoHeight != 48)
                throw new Exception("Studio paused video metadata");
            // A script can move or replace an owner without changing the UI version.
            (scene.Objects[0],scene.Objects[^1]) = (scene.Objects[^1],scene.Objects[0]);
            clip.Seek(.5f);
            await Until(() => !video.NeedsTick,"paused seek",paused:true);
            if (Math.Abs(clip.CurrentTimeSeconds-1) > .15) throw new Exception("Studio seek position");
            await Until(() => clip.CurrentTimeSeconds > 1.05,"resume");
            Draw(game:false);
            if (clip.IsPlaying) throw new Exception("Studio scene view pause");
            Draw();
            if (!clip.IsPlaying) throw new Exception("Studio game view resume");
            video.Tick(game:false,paused:true);
            if (clip.IsPlaying) throw new Exception("Studio hidden viewport pause");
            session.Paused = true;
            Draw();
            if (clip.IsPlaying) throw new Exception("Studio session pause");
            session.Paused = false;
            owner.Enabled = false;
            Draw();
            if (clip.IsPlaying) throw new Exception("Studio owner disabled");
            owner.Enabled = true;
            using var stream = CuiGuang.Runtime.Resources.OpenStream("Video/test.avi");
            int loops = 0;
            clip.OnLoopPointReached += () => loops++;
            clip.Play(stream,isLoop:true);
            await Until(() => clip.IsPrepared && clip.CurrentTimeSeconds > .05,"stream playback");
            clip.Pause();
            clip.Seek(.75f);
            await Until(() => Math.Abs(clip.CurrentTimeSeconds-1.5)<.15,"stream seek");
            if (clip.IsPlaying || !stream.CanRead) throw new Exception("Studio paused stream");
            clip.Resume();
            await Until(() => loops == 1 && clip.CurrentTimeSeconds is > .1 and < 1,"stream loop");
            clip.MaxTextureSize = 32;
            clip.Play(CuiGuang.Runtime.Resources.Load<byte[]>("Video/test.avi"),isLoop:true);
            clip.MaxTextureSize = 0; // A new limit only applies to the next playback.
            await Until(() => clip.IsPrepared && clip.CurrentTimeSeconds > .05,"memory playback");
            if (stream.CanRead) throw new Exception("Studio retained replaced stream");
            // Reroute an already decoded frame, then stop via the actual game host.
            var preview = new GameObject("Paused movie");
            preview.Add(new RectTransformComponent { SizeDelta=new(64,48) });
            preview.Add(new HudComponent { Text="", Color="#FFFFFF",
                Widget=new UiWidget { Kind=UiKind.RawImage, RenderTexture="Paused", Picture=GreenPicture() } });
            scene.Objects.Add(preview);
            clip.Pause();
            clip.TargetTexture = "Paused";
            int CenterPixel()
            {
                int pixel = -1;
                output.CaptureNextFrame = data => pixel=BitConverter.ToInt32(data,(height/2*width+width/2)*4) & 0xffffff;
                Draw(paused:true);
                return pixel;
            }
            if (CenterPixel() is -1 or 0x00ff00) throw new Exception("Paused video missing from RawImage");
            using (var resource = output.RenderTextureView("Paused")!.Resource)
            using (var texture = resource.QueryInterface<Vortice.Direct3D11.ID3D11Texture2D>())
            {
                var size = texture.Description;
                if (size.Width != 32 || size.Height != 24 || clip.VideoWidth != 64 || clip.VideoHeight != 48)
                    throw new Exception($"Expected 64x48 source, 32x24 texture, got {clip.VideoWidth}x{clip.VideoHeight} and {size.Width}x{size.Height}");
                Console.WriteLine("PASS  64x48 video → 32x24 output, original metadata preserved");
            }
            clip.Stop();
            if (CenterPixel()!=0x00ff00) throw new Exception("Stopped video retained in RawImage");
            using var detached = CuiGuang.Runtime.Resources.OpenStream("Video/test.avi");
            clip.Play(detached);
            await Until(() => clip.IsPrepared && clip.CurrentTimeSeconds > .05,"stream before detach");
            scene.Objects[scene.Objects.IndexOf(owner)] = new GameObject("Replaced owner");
            Draw();
            if (clip.IsPlaying || detached.CanRead) throw new Exception("Studio detached video");
            Console.WriteLine($"PASS  Studio LibVLC / {renderer.DeviceName} / paused seek / view switch / stream loop / memory / replace / detach");
        }
        finally { DestroyWindow(hwnd); }
    }
}
