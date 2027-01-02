using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;
using CuiGuang.Runtime;
using CuiGuang.StudioBridge;
using Vortice.Direct3D11;

static partial class StudioGameVideoChecks
{
    public const string Mp4Path = "Assets/Video/rgb.mp4";

    // Synthetic H.264 Main 320×180, 30 fps, one second each of red, green and blue.
    // Embed a gzipped clip so tests don't depend on a local encoder or network.
    public static void WriteMp4(string path)
    {
        const string data = """
            H4sIAAAAAAACCmNgYFBIK6ksyCzOz2VgYGIA0UBslFiWbJhbYGLIwMAyNTc/v4yBgSEntywjhQEFML9gYODewcDIAEIIwIiq
            Cp3vwIAXMAHNPVBSlJgNZMeUZIPtZMY0DWgvA357sNnLCCK2gLkqqSklxUBaJjWnuAShA2ouWC+zRW5KZiKQoZCbgu53G7BB
            oUfAHN2MlJwimExZZkoqssowID/fIzEvJScVpIbpcW5mXhqQIVKWCzYU2ZkqKRA5mZSi1DQkb/CUFuUoQNhMi4tLknKA7N3F
            JcUpSGpWgyINR1CAPL6FwQPI8IAJiPgA1ZsZ6xnqGRoYKeRkJlUYmZkga5H4/x9IGgJVOTP6OvD+f8ggmQ6kbzI6zp/PKACK
            FBDBfOCj05IGRgbWjNeHT4OcKFCQWFwAdQIIiySVFEHDV/gvzOjiEnDYw5waBY52oLeBXoKJM0Pl5IHYFiqXjKQHqg+c+mqA
            clVITgeJOwIxP8hSkBvoiJ1GmL0ixSXJ+Yh4YTkKpBNLU0pA+SYyNxVMg4Aich4B5quixIKCHOT0ppMJyYgqK0vy88F5IBGs
            GZyWgYk1DZZYgVyOtKJUYCZjb88FKgIlkNSOFu7//25Hf9aZxqW14eTGQ8/W7Y+x2vS9YKXDxSnGWz7FLUtgEPK5IfpH2WOu
            VBjDLAYGvgd7GkUPpio0vGkEFSeOs6wF9v/r2cDADyoA+B1n+XOknEoEmgkS2glK146ziiqcT0450PofrgwoNglZDKpuExax
            S1jEPmGKzRbCtGO2ERaxICx6sbhv9iQsYljcNxuL+2Zjcd8sLO6bhcV9s7C4j3D47SAy/HYQGX47qRx+O3GEn11qRxPz/n+P
            V/8Q2VGQ7vSrI+DpRZNk//Mi03M+CZvLrP/HXmuawKCTOO2L5jGfqW4XGHUYGIQOnG0zmLXypG1uA03T3w4K0h+28NuJJfx2
            UBB+O7Ckvx1Epr+dWNLfTizpbweVw28HBfl3J1npr/6fhQODrSJy+LX8//uRgWF6AyT9tfD9B6e/GwEhJT5HNf61biE6/aGV
            fzsx098OOqS/HRSkP2zht5PI8m8HkeXfDiLLv51Eln87iSz/KAm/HRTk353Epj8AzTr+AUQMAAA=
            """;
        using var gzip = new GZipStream(new MemoryStream(Convert.FromBase64String(data)),CompressionMode.Decompress);
        using var file = File.Create(path);
        gzip.CopyTo(file);
    }

    public static async Task RunMp4(string root,bool requireGpu)
    {
        const int w=160, h=90;
        nint hwnd = CreateWindowExW(0,"STATIC","MP4 test",0x80000000,0,0,w,h,0,0,0,0);
        if (hwnd == 0) throw new Exception("Failed to create MP4 test window");
        try
        {
            using var renderer = new Renderer(forceSoftware:false);
            using var output = new Renderer.WindowOutput(renderer,hwnd,w,h);
            var camera = new FlyCamera();
            var frame = new RenderFrame(w,h,camera.View,camera.Projection((float)w/h),
                camera.Position,Vector3.UnitY,1,0,false,false,false,null)
                { Pipeline = new RenderPipelineAsset { PostProcessing=false } };
            var scene = new Scene();
            var owner = new GameObject("Movie");
            var clip = owner.Add(new VideoPlayerComponent
                { File=Mp4Path, Mute=true, Loop=true, TargetTexture="RGB", MaxTextureSize=w });
            var image = new GameObject("Screen");
            image.Add(new RectTransformComponent { SizeDelta=new(w,h) });
            image.Add(new HudComponent { Text="", Color="#FFFFFF",
                Widget=new UiWidget { Kind=UiKind.RawImage, RenderTexture="RGB" } });
            scene.Objects.AddRange([owner,image]);
            int prepared=0, seeks=0, loops=0, ended=0, pixel=0;
            string? error=null;
            clip.OnPrepared += () => prepared++;
            clip.OnSeekCompleted += _ => seeks++;
            clip.OnLoopPointReached += () => loops++;
            clip.OnCompleted += () => ended++;
            clip.OnError += message => error=message;
            using var session = new PlaySession(scene);
            session.Start(projectRoot:root);
            using var initial = new GameVideo(session,root,output);
            var video = initial;
            bool packed=GameFiles.IsPacked(Path.Combine(root,Mp4Path));
            string label = packed ? "packed MP4" : "loose MP4";
            void Draw(bool paused)
            {
                video.Tick(true,paused);
                if (error != null) throw new Exception(error);
                output.CaptureNextFrame = data => pixel=BitConverter.ToInt32(data,((h/2)*w+w/2)*4) & 0xffffff;
                output.Present(scene,frame,session);
            }
            async Task Until(Func<bool> done,string stage,bool paused=false)
            {
                var timer = Stopwatch.StartNew();
                do
                {
                    Draw(paused);
                    if (done()) return;
                    if (timer.Elapsed.TotalSeconds > 15 || paused && !video.NeedsTick)
                        throw new Exception($"{label} {stage} at {clip.CurrentTimeSeconds:F2}s, pixel #{pixel:X6}, {video.FallbackReason}");
                    await Task.Delay(16);
                } while (true);
            }
            // Allow for codec and YUV conversion rounding, but reject mixed colors.
            bool Primary(int rgb) => ((pixel ^ rgb) & 0xc0c0c0)==0;
            await Until(() => prepared==1 && Primary(0xff0000),"paused red frame",paused:true);
            if (clip.IsPlaying || clip.VideoWidth!=320 || clip.VideoHeight!=180 || Math.Abs(clip.DurationSeconds-3)>.1)
                throw new Exception($"{label} paused metadata");
            var view = output.RenderTextureView("RGB") ?? throw new Exception("Missing MP4 texture");
            using (var resource = view.Resource)
            using (var texture = resource.QueryInterface<ID3D11Texture2D>())
            {
                // VLC can include codec padding in the scaled H.264 buffer.
                var size = texture.Description;
                if (size.Width!=w || (video.TextureTransfers>0 ? size.Height!=h : size.Height is <h or >h+16))
                    throw new Exception($"{label} invalid texture {size.Width}×{size.Height}");
            }
            long frozen=video.TextureTransfers;
            Draw(true);
            if (frozen!=video.TextureTransfers) throw new Exception("Repeated transfer of paused MP4");
            clip.Seek(.5f);
            await Until(() => seeks==1 && Primary(0x00ff00),"paused green frame",paused:true);
            if (clip.IsPlaying || Math.Abs(clip.CurrentTimeSeconds-1.5)>.1 || view!=output.RenderTextureView("RGB"))
                throw new Exception($"{label} paused seek or texture reuse");
            await Until(() => Primary(0x0000ff),"blue frame after resume");
            await Until(() => loops==1 && Primary(0xff0000) && clip.CurrentTimeSeconds is >0 and <1,"loop");
            clip.SetLoop(false);
            clip.SetTimeMs(2500);
            await Until(() => ended==1,"completion");
            if (loops!=1 || prepared!=1 || seeks!=2 || clip.Playback!=null || output.RenderTextureView("RGB")!=null)
                throw new Exception($"{label} event counts or release");
            if (!packed)
            {
                clip.Play(CuiGuang.Runtime.Resources.Load<byte[]>("Video/rgb.mp4"));
                await Until(() => prepared==2 && Primary(0xff0000),"memory MP4",paused:true);
                clip.SetTimeMs(2300);
                await Until(() => seeks==3 && Primary(0x0000ff),"paused memory seek",paused:true);
                // A recreated viewport has to recover the paused frame from a
                // prepared request without firing either callback a second time.
                initial.Dispose();
                using var restored = new GameVideo(session,root,output);
                video = restored;
                await Until(() => Primary(0x0000ff) && !video.NeedsTick,"restore paused MP4",paused:true);
                if (prepared!=2 || seeks!=3 || Math.Abs(clip.CurrentTimeSeconds-2.3)>.1 ||
                    requireGpu && (restored.TextureTransfers==0 || restored.UploadBytes!=0))
                    throw new Exception($"Restored MP4 changed timeline or decoder: {restored.FallbackReason}");
                clip.Stop();
                Draw(true);
                if (output.RenderTextureView("RGB")!=null || ended!=1) throw new Exception("Stopped MP4 retained");
                // Advertise High 4:4:4 in the sample description. The H.264
                // sequence header stays playable by VLC. Avoid opening MF at all.
                var other=File.ReadAllBytes(Path.Combine(root,Mp4Path));
                other[other.AsSpan().IndexOf("avcC"u8)+5]=244;
                long before=restored.TextureTransfers, uploaded=restored.UploadBytes;
                clip.Play(other);
                await Until(() => prepared==3 && Primary(0xff0000),"unsupported AVC profile",paused:true);
                if (restored.TextureTransfers!=before || restored.UploadBytes<=uploaded)
                    throw new Exception("Unsupported AVC profile did not go to VLC");
                clip.Stop();
                Draw(true);
                Console.WriteLine("PASS  restore paused MP4 / alternate AVC profile falls back to LibVLC");
            }
            if (initial.TextureTransfers==0 || initial.UploadBytes!=0)
            {
                string reason = initial.FallbackReason ?? renderer.DeviceName;
                if (requireGpu) throw new Exception($"{label} expected D3D11 transfers only, uploaded {initial.UploadBytes} bytes, {reason}");
                Console.WriteLine($"SKIP  {label} Media Engine / {reason}");
            }
            Console.WriteLine($"PASS  {label} / paused RGB seek / loop / completion / {initial.TextureTransfers} D3D11 transfers / {initial.UploadBytes} CPU upload bytes");
        }
        finally { DestroyWindow(hwnd); }
    }
}
