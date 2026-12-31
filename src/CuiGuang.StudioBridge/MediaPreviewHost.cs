using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using CuiGuang.Editor;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    // A sibling of the scene HWND, with its own STA so that playback works
    // even when the on-demand render thread is waiting for a command.
    sealed class MediaPreviewHost : IDisposable
    {
        [DllImport("user32.dll")] static extern nint GetParent(nint window);
        [DllImport("user32.dll")] static extern bool SetWindowPos(nint window, nint after,
            int x, int y, int width, int height, uint flags);

        readonly nint viewport;
        readonly Dispatcher dispatcher;
        HwndSource? source;
        MediaPreview? player;
        string? file;

        public MediaPreviewHost(nint viewport)
        {
            this.viewport = viewport;
            var ready = new TaskCompletionSource<Dispatcher>();
            var thread = new Thread(() =>
            {
                ready.SetResult(Dispatcher.CurrentDispatcher);
                Dispatcher.Run();
            }) { Name="Studio media preview", IsBackground=true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            dispatcher = ready.Task.GetAwaiter().GetResult();
        }

        public void Show(string path, int x, int y, int width, int height) => dispatcher.BeginInvoke(() =>
        {
            try
            {
                nint parent = GetParent(viewport);
                if (parent == 0 || width <= 0 || height <= 0) { Close(); return; }
                if (source == null)
                {
                    source = new HwndSource(new HwndSourceParameters("淬光 · 媒体预览", width, height)
                    {
                        ParentWindow=parent, PositionX=x, PositionY=y,
                        // GPUI uses DirectComposition without a redirection bitmap.
                        // Give WPF its own surface instead of drawing into the parent.
                        UsesPerPixelTransparency=true,
                        WindowStyle=0x54000000 // WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS
                    });
                    var panel = new ScrollViewer
                    {
                        Background=Kit.B(Kit.Bg), FontFamily=new("Microsoft YaHei UI"), Focusable=false,
                        HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                        VerticalScrollBarVisibility=ScrollBarVisibility.Auto
                    };
                    var assembly = GetType().Assembly.GetName().Name;
                    panel.Resources.Source = new Uri($"/{assembly};component/Styles.xaml", UriKind.Relative);
                    source.RootVisual = panel;
                }
                else SetWindowPos(source.Handle, 0, x, y, width, height, 0x14); // NOZORDER | NOACTIVATE
                if (path == file) return;
                player?.Dispose();
                player = new MediaPreview(path);
                var host = (ScrollViewer)source.RootVisual;
                host.Content = player;
                host.ScrollToTop();
                file = path;
            }
            catch (Exception ex)
            {
                Close();
                Reply(new { kind="mediaError", path, message=ex.GetBaseException().Message });
            }
        });

        void Close()
        {
            file = null;
            player?.Dispose();
            player = null;
            source?.Dispose();
            source = null;
        }

        public void Hide() => dispatcher.BeginInvoke(Close);

        public void Dispose()
        {
            try
            {
                dispatcher.BeginInvoke(() =>
                {
                    Close();
                    dispatcher.InvokeShutdown();
                });
            }
            catch { }
        }
    }
}
