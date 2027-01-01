using System.Diagnostics;
using System.IO;
using System.Windows;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Runtime;

// Windows-only smoke test. Both fixtures are generated locally and silent.
static class Program
{
    static int result = 1;

    [STAThread]
    static int Main()
    {
        var app = new Application();
        using var surface = new GameSurface();
        var window = new Window
        {
            WindowStyle=WindowStyle.None, Width=160, Height=120, Left=-20000, Top=-20000,
            ShowActivated=false, ShowInTaskbar=false, Opacity=0, Content=surface
        };
        window.Loaded += async (_,_) =>
        {
            var temp = Directory.CreateTempSubdirectory("CuiGuang-Video-");
            try
            {
                var file = Path.Combine(temp.FullName,"Assets","Video","test.avi");
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                TestVideo.Write(file);
                await Run(surface,temp.FullName);
                await StudioGameVideoChecks.Run(temp.FullName);
                var output = temp.CreateSubdirectory("Game").FullName;
                GameFiles.Build(World.Create(false),temp.FullName,output,null);
                using (var locked = File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None))
                using (GameFiles.Mount(output))
                {
                    await StudioGameVideoChecks.Run(output);
                    if (File.Exists(Path.Combine(output,"Assets","Video","test.avi")))
                        throw new Exception("Packed video extracted to disk");
                    Console.WriteLine("PASS  encrypted game video / locked source / seek / loop / release");
                }
                await MediaPreviewChecks.Run(window,file);
                result = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally
            {
                surface.Dispose();
                temp.Delete(true);
                window.Close();
            }
        };
        app.Run(window);
        return result;
    }

    static async Task Run(GameSurface surface,string folder)
    {
        var scene = World.Create(false);
        var owner = new GameObject("intro");
        scene.Objects.Add(owner);
        var clip = owner.Add(new VideoPlayerComponent { File="Assets/Video/test.avi", PlayOnStart=true, Mute=true, Loop=true });
        int prepared=0, times=0, seeks=0, loops=0, ended=0;
        string? failure=null;
        clip.OnPrepared += () => prepared++;
        clip.OnError += message => failure=message;
        clip.OnTimeChanged += (_,_) => times++;
        clip.OnSeekCompleted += _ => seeks++;
        clip.OnLoopPointReached += () => loops++;
        clip.OnCompleted += () => ended++;
        using var game = new PlaySession(scene);
        surface.Bind(game,folder);
        game.Start(projectRoot:folder);
        var camera = new FlyCamera();
        async Task Until(Func<bool> done, string stage, bool expectError=false)
        {
            var timer = Stopwatch.StartNew();
            do
            {
                game.Step(.016f);
                surface.Draw(camera,.016f);
                await Task.Delay(16);
                if (failure != null && !expectError) throw new InvalidOperationException(failure);
                if (timer.Elapsed.TotalSeconds > 15)
                    throw new TimeoutException($"{stage} at {clip.CurrentTimeSeconds:F2}, {clip.VideoWidth}×{clip.VideoHeight}");
            } while (!done());
        }

        await Until(() => prepared == 1 && times > 2,"prepare");
        if (clip.VideoWidth != 64 || clip.VideoHeight != 48 || Math.Abs(clip.DurationSeconds-2) > .1)
            throw new Exception("Unexpected decoded size or duration");
        Console.WriteLine($"PASS  LibVLC video {clip.VideoWidth}×{clip.VideoHeight} {clip.DurationSeconds:F2}s");
        game.Act(GameAction.PauseVideo,owner.Name,owner);
        await Until(() => !clip.IsPlaying,"pause");
        clip.Seek(.6f);
        await Until(() => seeks == 1,"seek");
        if (Math.Abs(clip.CurrentTimeSeconds-1.2) > .15) throw new Exception("seek destination");
        game.Act(GameAction.ResumeVideo,owner.Name,owner);
        game.Paused = true;
        await Until(() => !clip.IsPlaying,"pause session");
        game.Paused = false;
        await Until(() => loops > 0,"loop");
        clip.SetLoop(false);
        clip.SetTimeMs(1700);
        await Until(() => ended == 1,"completion");
        if (loops != 1 || seeks != 2 || clip.IsPlaying) throw new Exception("loop state");
        Console.WriteLine("PASS  pause / seek / resume / pause session / loop / completion");
        game.Act(GameAction.PlayVideo,owner.Name,owner);
        await Until(() => prepared == 2,"replay");
        surface.Draw(camera,0);
        if (clip.IsPlaying) throw new Exception("editor pause");
        await Until(() => clip.IsPlaying,"editor resume");
        owner.Enabled = false;
        await Until(() => !clip.IsPlaying,"owner disable");
        owner.Enabled = true;
        await Until(() => clip.IsPlaying,"owner re-enable");
        game.Act(GameAction.StopVideo,owner.Name,owner);
        await Until(() => !clip.IsPlaying,"stop");
        if (clip.Playback != null || clip.CurrentTimeSeconds != 0) throw new Exception("stop state");
        Console.WriteLine("PASS  replay / stop / cleanup");
        var player = owner.Get<VideoPlayerComponent>()!;
        var video = CuiGuang.Runtime.Resources.Load<byte[]>("Video/test.avi")!;
        player.Play(video);
        await Until(() => prepared == 3 && player.CurrentTimeSeconds > .05,"loaded video");
        player.Pause();
        player.Seek(.5f);
        await Until(() => seeks == 3,"loaded video seek");
        if (player.IsPlaying || Math.Abs(player.CurrentTimeSeconds-1) > .15) throw new Exception("loaded clip position");
        player.Resume();
        await Until(() => player.CurrentTimeSeconds > 1.1,"loaded video resume");
        player.Stop();
        await Until(() => !player.IsPlaying,"loaded video stop");
        Console.WriteLine("PASS  Resources.Load<byte[]> / Play / pause / seek / resume / stop");

        using var pending = CuiGuang.Runtime.Resources.OpenStream("Video/test.avi");
        using var stream = CuiGuang.Runtime.Resources.OpenStream("Video/test.avi");
        if (!pending.CanSeek || !pending.CanRead || !stream.CanSeek || !stream.CanRead ||
            pending.Seek(8,SeekOrigin.Begin) != 8 || pending.ReadByte() != 'A' || stream.Position != 0)
            throw new Exception("LoadStream should give each reader a separate position");
        pending.Position = 0;
        player.Play(pending);
        player.Stop(); // No frame has been drawn to bind the decoder yet.
        if (pending.CanRead || !stream.CanRead) throw new Exception("Unbound video stream ownership");
        int previousLoops = loops;
        player.Play(stream,isLoop:true);
        await Until(() => player.IsPrepared && player.CurrentTimeSeconds > .05,"stream playback");
        player.Pause();
        player.Seek(.75f);
        await Until(() => Math.Abs(player.CurrentTimeSeconds-1.5)<.15,"paused stream seek");
        if (player.IsPlaying || !stream.CanRead || clip.Playback?.Data != null)
            throw new Exception("Expected a paused stream, not a buffered copy");
        player.Resume();
        await Until(() => loops == previousLoops+1 && player.CurrentTimeSeconds is > .1 and < 1,"stream loop");
        player.Stop();
        await Until(() => clip.Playback == null && !stream.CanRead,"release stopped stream");
        Console.WriteLine("PASS  CuiGuang.Runtime.Resources.OpenStream / independent readers / early stop / pause / seek / loop / stop");

        string file = Path.Combine(folder,"Assets","Video","test.avi");
        string packFile = Path.Combine(folder,"videos.cgpack");
        await AssetPack.BuildAsync(packFile,new Dictionary<string,string> { [clip.File] = file });
        var bytes = CuiGuang.Runtime.Resources.Load<byte[]>("Video/test.avi");
        using var fileLock = File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None);
        var beforeMemory = (prepared,seeks,loops);
        player.Play(bytes,isLoop:true);
        player.SetTimeMs(1300);
        await Until(() => prepared == beforeMemory.prepared+1 && seeks == beforeMemory.seeks+1,"memory clip seek");
        if (player.VideoWidth != 64 || player.VideoHeight != 48 || player.CurrentSource != "" ||
            !ReferenceEquals(clip.Playback?.Data,bytes)) throw new Exception("Expected original memory clip");
        await Until(() => loops == beforeMemory.loops+1,"memory clip loop");
        player.SetLoop(false);
        await Until(() => player.CurrentTimeSeconds is > .1 and < 1,"memory clip rewind");
        player.Stop();
        await Until(() => clip.Playback == null,"memory clip stop");
        Console.WriteLine("PASS  LibVLC / Resources.Load<byte[]> / locked source / seek / loop / stop");

        // The original file is still exclusively locked. Decode the pack entry directly.
        var pack = new AssetPack(packFile);
        using var packed = pack.OpenStream(clip.File);
        if (!packed.CanRead || !packed.CanSeek || packed.CanWrite || packed.Length != fileLock.Length)
            throw new Exception("Expected a bounded, read-only, seekable pack entry");
        int priorEnds = ended;
        player.Play(packed);
        await Until(() => player.IsPrepared && player.CurrentTimeSeconds > .05,"packed stream playback");
        if (player.VideoWidth != 64 || player.VideoHeight != 48 || clip.Playback?.Data != null)
            throw new Exception("Unexpected packed video frame");
        player.SetTimeMs(1600);
        await Until(() => ended == priorEnds+1,"packed stream completion");
        if (packed.CanRead || clip.Playback != null) throw new Exception("Completed clip retained pack stream");
        Console.WriteLine("PASS  AssetPack.OpenStream / locked original / seek / completion / release");

        using var broken = new MemoryStream("invalid media"u8.ToArray(),writable:false);
        player.Play(broken);
        await Until(() => failure != null,"stream decode error",expectError:true);
        if (broken.CanRead || clip.Playback != null) throw new Exception("Failed decoder retained its stream");
        failure = null;
        using var closing = pack.OpenStream(clip.File);
        player.Play(closing);
        await Until(() => player.IsPrepared,"stream after decode error");
        surface.Dispose();
        if (closing.CanRead) throw new Exception("Closing game surface retained its stream");
        using var packLock = File.Open(packFile,FileMode.Open,FileAccess.Read,FileShare.None);
        Console.WriteLine("PASS  release streams on decode failure and game surface shutdown");
    }

}
