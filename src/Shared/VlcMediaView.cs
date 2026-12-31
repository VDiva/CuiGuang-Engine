using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CuiGuang;

// A bitmap can sit under game UI and in Studio's transparent child window
// without a separate native video window covering the controls.
internal sealed class VlcMediaView : Image, IDisposable
{
    readonly VlcPlayback playback = new();
    readonly DispatcherTimer pump = new(DispatcherPriority.Render);
    readonly Action<nint,int,int,int> present;

    public VlcMediaView()
    {
        present = Present;
        pump.Tick += (_,_) => playback.Tick(present);
        playback.Opened += () => Opened?.Invoke();
        playback.Ended += () => { pump.Stop(); Ended?.Invoke(); };
        playback.Failed += error => { pump.Stop(); Failed?.Invoke(error); };
        pump.Interval = TimeSpan.FromMilliseconds(16);
    }

    public event Action? Opened, Ended;
    public event Action<Exception>? Failed;
    public int VideoWidth => playback.VideoWidth;
    public int VideoHeight => playback.VideoHeight;
    public bool HasVideo => playback.HasVideo;
    public double Duration => playback.Duration;
    public double Position => playback.Position;
    public double Volume { get => playback.Volume; set => playback.Volume=value; }
    public bool IsMuted { get => playback.IsMuted; set => playback.IsMuted=value; }
    public double SpeedRatio { get => playback.SpeedRatio; set => playback.SpeedRatio=value; }

    public void Open(string file) { playback.Open(file); pump.Start(); }
    public void Open(Core.VideoPlayerComponent.VideoPlayback request,string? root) { playback.Open(request,root); pump.Start(); }
    public void Play() { playback.Play(); pump.Start(); }
    public void Pause() => playback.Pause();
    public void Seek(double seconds) { playback.Seek(seconds); pump.Start(); }

    void Present(nint buffer,int width,int height,int stride)
    {
        if (Source is not WriteableBitmap bitmap || bitmap.PixelWidth != width || bitmap.PixelHeight != height)
        {
            double dpiX = VideoWidth > 0 ? 96d*width/VideoWidth : 96;
            double dpiY = VideoHeight > 0 ? 96d*height/VideoHeight : 96;
            Source = bitmap = new WriteableBitmap(width,height,dpiX,dpiY,PixelFormats.Bgr32,null);
        }
        bitmap.WritePixels(new Int32Rect(0,0,width,height),buffer,stride*height,stride);
    }

    public void Dispose()
    {
        pump.Stop();
        playback.Dispose();
        Source = null;
    }
}
