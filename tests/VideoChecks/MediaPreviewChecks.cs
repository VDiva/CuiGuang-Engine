using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang;
using CuiGuang.Editor;

static class MediaPreviewChecks
{
    public static async Task Run(Window window,string video)
    {
        window.Width=340;
        window.Height=440;
        window.Resources.Source=new Uri("pack://application:,,,/Styles.xaml");
        var audio=Path.ChangeExtension(video,".WAV");
        WriteSilence(audio);
        if (!MediaPreview.Supports(audio) || !MediaPreview.Supports(video) || MediaPreview.IsVideo(audio)
            || !MediaPreview.IsVideo(video) || MediaPreview.Supports("scene.cgs"))
            throw new InvalidOperationException("Media preview file types");
        await Check(window,video);
        await Check(window,audio);
        var broken=Path.Combine(Path.GetDirectoryName(video)!,"invalid.mp4");
        File.WriteAllText(broken,"invalid media");
        await Check(window,broken,invalid:true);
    }

    static async Task Check(Window window,string path,bool invalid=false)
    {
        using var preview=new MediaPreview(path);
        var media=Walk(preview).OfType<VlcMediaView>().Single();
        Exception? error=null;
        bool ended=false;
        media.Failed+=e=>error=e;
        media.Ended+=()=>ended=true;
        window.Content=preview;
        window.UpdateLayout();
        var elements=Walk(preview).ToArray();
        var slider=elements.OfType<Slider>().Single();
        Button Find(string name) => elements.OfType<Button>().Single(b => AutomationProperties.GetName(b)==name);
        var play=Find("播放");
        var pause=Find("暂停");
        async Task Until(Func<bool> done,string stage)
        {
            var timer=Stopwatch.StartNew();
            while (!done())
            {
                if (error!=null && !invalid) throw error;
                if (timer.Elapsed.TotalSeconds>10)
                    throw new TimeoutException($"{path} preview: {stage} at {media.Position:F2}s, slider={slider.Value:F2}, playing={pause.IsEnabled}");
                await Task.Delay(20);
            }
        }

        if (invalid)
        {
            await Until(()=>error!=null,"decode error");
            if (play.IsEnabled || pause.IsEnabled || slider.IsEnabled)
                throw new InvalidOperationException("Broken media still playable");
            Console.WriteLine("PASS  preview rejects invalid media");
            return;
        }
        bool video=MediaPreview.IsVideo(path);
        bool ChangedFrame(int prior)
        {
            int color=CenterColor(media);
            return color!=0 && color!=prior;
        }
        await Until(()=>play.IsEnabled && slider.IsEnabled && media.Duration>0,"load");
        if (video) await Until(()=>ChangedFrame(0),"first frame");
        await Task.Delay(250);
        if (media.Position>.1 || pause.IsEnabled || Math.Abs(media.Duration-2)>.1 ||
            media.HasVideo!=video || (video && (media.VideoWidth!=64 || media.VideoHeight!=48)))
            throw new InvalidOperationException("Preview should load paused with correct duration and dimensions");
        int initial=CenterColor(media);
        slider.Value=slider.Maximum*.4;
        await Until(()=>Math.Abs(media.Position-.8)<.15,"initial seek");
        if (video) await Until(()=>ChangedFrame(initial),"paused video frame after seek");
        int seeked=CenterColor(media);
        play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(()=>pause.IsEnabled && media.Position>.9 && slider.Value>.85 &&
            (!video || ChangedFrame(seeked)),"play and progress");
        slider.Value=slider.Maximum*.2;
        await Until(()=>media.Position is >=.3 and <.75 && pause.IsEnabled,"seek while playing");
        pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(()=>play.IsEnabled,"pause");
        double paused=media.Position;
        await Task.Delay(250);
        if (Math.Abs(media.Position-paused)>.1) throw new InvalidOperationException("Preview still playing after pause");

        slider.Value=slider.Maximum*.7;
        await Until(()=>Math.Abs(media.Position-1.4)<.15,"seek while paused");
        play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(()=>ended && play.IsEnabled && slider.Value==slider.Maximum,"end");
        play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(()=>media.Position is >.1 and <1 && pause.IsEnabled,"replay");

        if (video) { window.Content=null; await Task.Delay(150); }
        else preview.Dispose();
        await Until(()=>
        {
            try { using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None); return true; }
            catch (IOException) { return false; }
        },"release media file");
        Console.WriteLine($"PASS  {Path.GetExtension(path)} preview / play / pause / seek / replay / release");
    }

    // The generated AVI's color bands move every frame. Inspect the displayed bitmap
    // itself so a working clock with a black or frozen video surface fails this check.
    static int CenterColor(VlcMediaView media)
    {
        if (media.Source is not BitmapSource bitmap) return 0;
        var frame=new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0);
        var pixel=new byte[4];
        frame.CopyPixels(new Int32Rect(frame.PixelWidth/2,frame.PixelHeight/2,1,1),pixel,4,0);
        return pixel[0] | pixel[1]<<8 | pixel[2]<<16;
    }

    static IEnumerable<DependencyObject> Walk(DependencyObject parent)
    {
        yield return parent;
        for (int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            foreach (var child in Walk(VisualTreeHelper.GetChild(parent,i))) yield return child;
    }

    static void WriteSilence(string path)
    {
        const int rate=44100, bytes=rate*2*2; // Two seconds of mono PCM16.
        using var wav=new BinaryWriter(File.Create(path));
        wav.Write("RIFF"u8); wav.Write(36+bytes); wav.Write("WAVEfmt "u8);
        wav.Write(16); wav.Write((short)1); wav.Write((short)1); wav.Write(rate); wav.Write(rate*2);
        wav.Write((short)2); wav.Write((short)16); wav.Write("data"u8); wav.Write(bytes); wav.Write(new byte[bytes]);
    }
}
