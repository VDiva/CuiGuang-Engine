using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using CuiGuang.Core;
using CuiGuang.Rendering;
using CuiGuang.StudioBridge;
using CuiGuang.Runtime;

// Use the real Studio decoder, D3D upload and presentation path on a hidden WARP window.
static class StudioGameVideoChecks
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint CreateWindowExW(uint ex, string cls, string name, uint style,
        int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint hwnd);

    public static async Task Run(string root)
    {
        const int width=160, height=120;
        nint hwnd = CreateWindowExW(0,"STATIC","Studio video",0x80000000,0,0,width,height,0,0,0,0);
        if (hwnd == 0) throw new Exception("Failed to create test window");
        try
        {
            using var renderer = new Renderer(forceSoftware:true);
            using var output = new Renderer.WindowOutput(renderer,hwnd,width,height);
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
            clip.Play(CuiGuang.Runtime.Resources.Load<byte[]>("Video/test.avi"),isLoop:true);
            await Until(() => clip.IsPrepared && clip.CurrentTimeSeconds > .05,"memory playback");
            if (stream.CanRead) throw new Exception("Studio retained replaced stream");
            using var detached = CuiGuang.Runtime.Resources.OpenStream("Video/test.avi");
            clip.Play(detached);
            await Until(() => clip.IsPrepared && clip.CurrentTimeSeconds > .05,"stream before detach");
            scene.Objects.Remove(owner);
            Draw();
            if (clip.IsPlaying || detached.CanRead) throw new Exception("Studio detached video");
            Console.WriteLine("PASS  Studio LibVLC / WARP / paused seek / view switch / stream loop / memory / replace / detach");
        }
        finally { DestroyWindow(hwnd); }
    }
}
