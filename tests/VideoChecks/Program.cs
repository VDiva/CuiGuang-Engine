using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using CuiGuang;
using CuiGuang.Core;

// Windows-only smoke test. The fixture is generated locally, has no audio track,
// and never requires downloading media or changing system sound settings.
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
                await Run(surface,temp.FullName);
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
        var file = Path.Combine(folder,"Assets","Video","test.avi");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        WriteTestVideo(file);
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
        var timer = Stopwatch.StartNew();
        async Task Until(Func<bool> done, string stage)
        {
            do
            {
                game.Step(.016f);
                surface.Draw(camera,.016f);
                await Task.Delay(16);
                if (failure != null) throw new InvalidOperationException(failure);
                if (timer.Elapsed.TotalSeconds > 15)
                    throw new TimeoutException($"{stage} at {clip.CurrentTimeSeconds:F2}, {clip.VideoWidth}×{clip.VideoHeight}");
            } while (!done());
        }

        await Until(() => prepared == 1 && times > 2,"prepare");
        if (clip.VideoWidth != 64 || clip.VideoHeight != 48 || Math.Abs(clip.DurationSeconds-2) > .1)
            throw new Exception("Unexpected decoded size or duration");
        Console.WriteLine($"PASS  WPF MediaOpened {clip.VideoWidth}×{clip.VideoHeight} {clip.DurationSeconds:F2}s");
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
    }

    // 24-bit uncompressed AVI, 2 seconds of moving color bands, 10 frames per second.
    static void WriteTestVideo(string path)
    {
        const int width=64,height=48,frames=20,fps=10,size=width*height*3;
        using var output = File.Create(path);
        using var writer = new BinaryWriter(output);
        void Tag(string name) => writer.Write(Encoding.ASCII.GetBytes(name));
        void Ints(params int[] values) { foreach (int value in values) writer.Write(value); }
        void Chunk(string name, Action data)
        {
            Tag(name);
            long at = output.Position;
            writer.Write(0);
            data();
            long end = output.Position;
            output.Position=at;
            writer.Write((int)(end-at-4));
            output.Position=end;
        }
        Chunk("RIFF",() =>
        {
            Tag("AVI ");
            Chunk("LIST",() =>
            {
                Tag("hdrl");
                Chunk("avih",() => Ints(1000000/fps,size*fps,0,16,frames,0,1,size,width,height,0,0,0,0));
                Chunk("LIST",() =>
                {
                    Tag("strl");
                    Chunk("strh",() =>
                    {
                        Tag("vids"); Tag("DIB ");
                        Ints(0,0,0,1,fps,0,frames,size,-1,0,0,width | height<<16);
                    });
                    Chunk("strf",() => Ints(40,width,height,1 | 24<<16,0,size,0,0,0,0));
                });
            });
            Chunk("LIST",() =>
            {
                Tag("movi");
                for (int i=0;i<frames;i++) Chunk("00db",() =>
                {
                    for (int y=0;y<height;y++)
                    for (int x=0;x<width;x++)
                    {
                        writer.Write((byte)(x*4+i*12));
                        writer.Write((byte)(y*5));
                        writer.Write((byte)(255-i*12));
                    }
                });
            });
            Chunk("idx1",() =>
            {
                for (int i=0;i<frames;i++) { Tag("00db"); Ints(16,4+i*(size+8),size); }
            });
        });
    }
}
