using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

// One player per selection. Its clock and transport are independent of PlaySession.
internal sealed class MediaPreview : Border, IDisposable
{
    public static bool IsVideo(string path) => Runtime.RuntimeAssets.Video(Path.GetExtension(path).ToLowerInvariant());
    public static bool Supports(string path) => IsVideo(path) || Path.GetExtension(path).ToLowerInvariant() is
        ".wav" or ".mp3" or ".m4a" or ".wma" or ".ogg" or ".aac" or ".flac" or ".opus";

    readonly VlcMediaView media = new() { Stretch=Stretch.Uniform };
    readonly DispatcherTimer clock = new() { Interval=TimeSpan.FromMilliseconds(50) };
    readonly Slider progress = new() { Minimum=0, Maximum=1, IsEnabled=false, Cursor=Cursors.Hand, Focusable=false, Opacity=.4 };
    readonly TextBlock time = Text("00:00 / --:--", Soft, 12);
    readonly TextBlock message = Text("正在载入…", Soft);
    readonly Button play, pause;
    bool disposed, updating, ended, resumeAfterDrag;

    public MediaPreview(string path)
    {
        bool video = IsVideo(path);
        string format = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        Background = B(Bg);
        Padding = new(12);
        UseLayoutRounding = true;
        var name = Text(Path.GetFileName(path), Fg, 13, true);
        name.ToolTip = path;
        var details = Text((video ? "视频" : "音频") + "   ·   " + format, Muted, 12);
        var title = new StackPanel { Children = { name, details.Margin(0, 3, 0, 0) } };
        var stage = new Grid { Background=B(Dark), Height=video ? 160 : 110 };
        stage.Children.Add(media);
        var symbol = Icon("bars", "#D0A6FF", 42);
        symbol.Visibility = Visibility.Collapsed;
        stage.Children.Add(symbol);
        message.TextAlignment = TextAlignment.Center;
        message.TextWrapping = TextWrapping.Wrap;
        stage.Children.Add(message.Margin(10));
        void FitVideo()
        {
            double ratio = media.VideoWidth > 0 ? (double)media.VideoHeight/media.VideoWidth : 9.0/16;
            stage.Height = Math.Clamp(stage.ActualWidth * ratio, 128, 360);
        }
        if (video) stage.SizeChanged += (_,e) => { if (e.WidthChanged) FitVideo(); };

        play = Transport("play", "播放", Play);
        pause = Transport("pause", "暂停", Pause);
        AutomationProperties.SetName(progress, "播放进度");
        time.HorizontalAlignment = HorizontalAlignment.Right;
        Child = new StackPanel
        {
            Children =
            {
                Docked(Icon(video ? "camera" : "bars", Accent, 23).Margin(0,0,10), null, title),
                stage.Margin(0, 12, 0, 5),
                progress,
                Docked(Row(play, pause.Margin(4,0,0)), null, time).Margin(0,5)
            }
        };

        media.Opened += () =>
        {
            if (disposed) return;
            message.Visibility = Visibility.Collapsed;
            if (media.HasVideo)
            {
                details.Text = $"视频   ·   {format}   ·   {media.VideoWidth} × {media.VideoHeight}";
                FitVideo();
            }
            else symbol.Visibility = Visibility.Visible;
            if (media.Duration > 0)
            {
                progress.Maximum = media.Duration;
                progress.IsEnabled = true;
                progress.Opacity = 1;
            }
            play.IsEnabled = true;
            Display(0);
        };
        media.Failed += Fail;
        media.Ended += () =>
        {
            if (disposed || progress.IsMouseCaptured) return;
            ended = true;
            ShowPaused(progress.IsEnabled ? progress.Maximum : media.Position);
        };
        clock.Tick += (_,_) => Display(media.Position);
        progress.ValueChanged += (_,e) =>
        {
            if (updating || disposed || !progress.IsEnabled) return;
            ended = e.NewValue >= progress.Maximum;
            media.Seek(e.NewValue);
            ShowTime(e.NewValue);
        };
        // Capture the whole track so a drag can start anywhere, not only on the thumb.
        progress.PreviewMouseLeftButtonDown += (_,e) =>
        {
            if (!progress.CaptureMouse()) return;
            e.Handled = true;
            resumeAfterDrag = clock.IsEnabled;
            if (resumeAfterDrag) Pause();
            Seek(e);
        };
        progress.PreviewMouseMove += (_,e) => { if (progress.IsMouseCaptured) Seek(e); };
        progress.PreviewMouseLeftButtonUp += (_,e) =>
        {
            if (!progress.IsMouseCaptured) return;
            e.Handled = true;
            Seek(e);
            progress.ReleaseMouseCapture();
        };
        progress.LostMouseCapture += (_,_) =>
        {
            if (resumeAfterDrag && !ended && !disposed) Play();
            resumeAfterDrag = false;
        };
        Unloaded += (_,_) => Dispose();
        Loaded += (_,_) =>
        {
            if (disposed) return;
            try { media.Open(LocalFile(path)); }
            catch (Exception ex) { Fail(ex); }
        };
    }

    static string LocalFile(string path)
    {
        if (!Supports(path) || !Path.IsPathFullyQualified(path)) throw new IOException("请使用本地媒体文件。");
        string file = Path.GetFullPath(path);
        if (file.StartsWith(@"\\") || file.AsSpan(2).Contains(':') ||
            new DriveInfo(Path.GetPathRoot(file)!).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
            throw new IOException("请使用本地媒体文件。");
        var parents = new Stack<string>();
        for (string? part = file; part != null; part = Path.GetDirectoryName(part))
            parents.Push(part);
        foreach (var part in parents)
            if (File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("不支持链接文件。");
        if (!File.Exists(file)) throw new IOException("找不到媒体文件。");
        return file;
    }

    static Button Transport(string icon, string label, Action command)
    {
        var button = Btn(Row(Icon(icon, Fg, 14), Text(label, Fg, 12).Margin(5,0,0)), label, command);
        AutomationProperties.SetName(button,label);
        button.Background = B(icon == "play" ? Active : Header);
        button.Focusable = button.IsEnabled = false;
        return button;
    }

    void Seek(MouseEventArgs e)
    {
        if (progress.Template.FindName("PART_Track",progress) is Track track)
        {
            double value = track.ValueFromPoint(e.GetPosition(track));
            if (double.IsFinite(value)) progress.Value = Math.Clamp(value, 0, progress.Maximum);
        }
    }

    void Play()
    {
        if (disposed || !play.IsEnabled) return;
        if (ended) { Display(0); ended = false; }
        media.Play();
        if (disposed) return;
        clock.Start();
        play.IsEnabled = false;
        pause.IsEnabled = true;
    }

    void Pause()
    {
        if (disposed || !pause.IsEnabled) return;
        media.Pause();
        ShowPaused(media.Position);
    }

    void ShowPaused(double seconds)
    {
        if (disposed) return;
        clock.Stop();
        Display(seconds);
        play.IsEnabled = true;
        pause.IsEnabled = false;
    }

    void Display(double seconds)
    {
        updating = true;
        progress.Value = seconds;
        updating = false;
        ShowTime(seconds);
    }

    void ShowTime(double seconds)
    {
        string format = Math.Max(seconds, progress.Maximum) >= 3600 ? @"h\:mm\:ss"
            : progress.IsEnabled && progress.Maximum < 10 ? @"mm\:ss\.f" : @"mm\:ss";
        string Stamp(double value) => TimeSpan.FromSeconds(value).ToString(format);
        time.Text = Stamp(seconds) + " / " + (progress.IsEnabled ? Stamp(progress.Maximum) : "--:--");
    }

    void Fail(Exception error)
    {
        if (disposed) return;
        Dispose();
        message.Visibility = Visibility.Visible;
        message.Text = "无法预览，请检查文件是否完整或格式是否受支持。";
        message.ToolTip = error.GetBaseException().Message;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        clock.Stop();
        play.IsEnabled = pause.IsEnabled = progress.IsEnabled = false;
        media.Dispose();
    }
}
