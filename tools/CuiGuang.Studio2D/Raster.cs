using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CuiGuang.Studio2D;

internal sealed partial class Raster
{
    internal WriteableBitmap Image { get; private set; } = null!;
    partial void OnResize() => Image = new WriteableBitmap(W,H,96,96,PixelFormats.Bgr32,null);
    partial void Present() => Image.WritePixels(new Int32Rect(0,0,W,H),Pixels,W*4,0);
}
