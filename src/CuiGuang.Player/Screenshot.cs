using System.Runtime.InteropServices;

namespace CuiGuang.Player;

// Check mode only. GDI+ accepts the DXGI BGRA buffer directly. Ignore the
// compositor's unused alpha channel so the exported image is fully opaque.
internal static class Screenshot
{
    [StructLayout(LayoutKind.Sequential)]
    struct Startup { public uint Version; public nint Callback; public int Background, External; }
    const string Gdi = "gdiplus.dll";
    [DllImport(Gdi)] static extern int GdiplusStartup(out nint token, ref Startup options, nint data);
    [DllImport(Gdi)] static extern void GdiplusShutdown(nint token);
    [DllImport(Gdi)] static extern int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, nint pixels, out nint image);
    [DllImport(Gdi, CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GdipSaveImageToFile(nint image, string path, ref Guid encoder, nint parameters);
    [DllImport(Gdi)] static extern int GdipDisposeImage(nint image);

    public static unsafe void Save(byte[] bgra, int width, int height)
    {
        if (bgra.Length != checked(width * height * 4)) throw new InvalidDataException("截图尺寸不一致。");
        Startup options = new() { Version = 1, External = 1 };
        if (GdiplusStartup(out var token, ref options, 0) != 0) throw new IOException("无法启动 GDI+。");
        try
        {
            fixed (byte* data = bgra)
            {
                const int PixelFormat32bppRgb = 9 | (32 << 8) | 0x20000;
                int status = GdipCreateBitmapFromScan0(width, height, width * 4, PixelFormat32bppRgb, (nint)data, out var bitmap);
                if (status != 0) throw new IOException($"无法读取画面。GDI+ {status}");
                try
                {
                    var png = new Guid("557cf406-1a04-11d3-9a73-0000f81ef32e");
                    if (GdipSaveImageToFile(bitmap, Path.GetFullPath("player.png"), ref png, 0) != 0)
                        throw new IOException("无法写入 player.png。");
                }
                finally { GdipDisposeImage(bitmap); }
            }
        }
        finally { GdiplusShutdown(token); }
    }
}
