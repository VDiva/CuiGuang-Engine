using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    sealed partial class Viewport
    {
        // Read only the composited swap chain of this viewport. Never sample
        // the desktop, even when the editor is covered by another window.
        object McpCapture()
        {
            if (scene == null || width <= 0 || height <= 0)
                throw new InvalidOperationException("请先打开并显示场景视口。");
            if (chain == null) Draw();
            var output = chain ?? throw new InvalidOperationException("视口仍在初始化，请稍后再试。");
            byte[]? pixels = null;
            output.CaptureNextFrame = data => pixels = data;
            try
            {
                dirty = true;
                Draw();
            }
            finally { output.CaptureNextFrame = null; }
            if (pixels == null) throw new InvalidOperationException("视口暂时无法截图，请稍后再试。");

            BitmapSource image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
            double scale = 1280d / Math.Max(width, height);
            if (scale < 1) image = new TransformedBitmap(image, new ScaleTransform(scale, scale));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return new { png = stream.ToArray() };
        }
    }
}
