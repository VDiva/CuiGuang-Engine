using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using CuiGuang.Runtime;

namespace CuiGuang.Core;

/// <summary>Build-time artwork. Read it through the same local-only path checks as game assets.</summary>
public static class ProjectIcon
{
    internal static bool ValidPath(string relative) => RuntimeAssets.IsRuntimePath(relative) &&
        Path.GetExtension(relative).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".ico";

    public static byte[]? Png(string? root, string relative, int size, bool opaque = false)
    {
        if (relative == "") return null;
        if (root == null || !ValidPath(relative)) throw new InvalidDataException("请选择 Assets 下的游戏图标。");
        if (size is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(size));
        using var input = RuntimeAssets.OpenStream(Path.GetFullPath(root), relative);
        return Render(Read(input), size, opaque);
    }

    internal static byte[] Read(Stream input)
    {
        if (input.Length is 0 or > 16 * 1024 * 1024) throw new InvalidDataException("游戏图标不能为空或超过 16 MB。");
        var data = new byte[input.Length];
        input.ReadExactly(data);
        var bytes = data.AsSpan();
        if (!bytes.StartsWith(PngHeader) && !bytes.StartsWith(IcoHeader) && !bytes.StartsWith([ (byte)255, (byte)216, (byte)255 ]))
            throw new InvalidDataException("无法识别图标文件，请选择有效的 PNG、JPG 或 ICO 图片。");
        return data;
    }

    static ReadOnlySpan<byte> PngHeader => [137,80,78,71,13,10,26,10];
    static ReadOnlySpan<byte> IcoHeader => [0,0,1,0];

    internal static byte[] Render(byte[] source, int size, bool opaque = false)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("请在 Windows 编辑器中生成游戏图标。");
        // GDI+ may pick a small legacy frame or fail to open a PNG-only ICO.
        if (source.AsSpan().StartsWith(IcoHeader) && source.Length >= 6)
        {
            int count = BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(4));
            int best = 0, start = 0, length = 0;
            for (int i = 0; i < count && 22 + i * 16 <= source.Length; i++)
            {
                var entry = source.AsSpan(6 + i * 16, 16);
                int width = entry[0] == 0 ? 256 : entry[0];
                int n = BinaryPrimitives.ReadInt32LittleEndian(entry[8..]);
                int at = BinaryPrimitives.ReadInt32LittleEndian(entry[12..]);
                if (width > best && at >= 0 && n >= 8 && at <= source.Length - n &&
                    source.AsSpan(at,8).SequenceEqual(PngHeader))
                    (best, start, length) = (width, at, n);
            }
            if (best > 0) source = source.AsSpan(start,length).ToArray();
        }
        return ImageDecoder.IconPng(source, size, opaque);
    }
}

internal static partial class ImageDecoder
{
    [DllImport(Gdi)] static extern int GdipSetInterpolationMode(nint graphics, int mode);
    [DllImport(Gdi)] static extern int GdipSetPixelOffsetMode(nint graphics, int mode);
    [DllImport(Gdi)] static extern int GdipGraphicsClear(nint graphics, uint color);
    [DllImport(Gdi)] static extern int GdipCreateImageAttributes(out nint attributes);
    [DllImport(Gdi)] static extern int GdipSetImageAttributesWrapMode(nint attributes,int mode,uint color,int clamp);
    [DllImport(Gdi)] static extern int GdipDisposeImageAttributes(nint attributes);
    [DllImport(Gdi)] static extern int GdipDrawImageRectRectI(nint graphics,nint image,int x,int y,int w,int h,
        int srcX,int srcY,int srcWidth,int srcHeight,int unit,nint attributes,nint callback,nint data);
    [DllImport(Gdi)] static extern int GdipSaveImageToStream(nint image, IStream stream, ref Guid encoder, nint parameters);
    [DllImport("ole32.dll", PreserveSig=false)] static extern void CreateStreamOnHGlobal(nint memory, bool release, out IStream stream);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static byte[] IconPng(byte[] source, int size, bool opaque)
    {
        static void Check(int status)
        {
            if (status != 0) throw new InvalidDataException("无法处理游戏图标，请选择有效的 PNG、JPG 或 ICO 图片。");
        }
        Startup options = new() { Version = 1, External = 1 };
        Check(GdiplusStartup(out var token, ref options, 0));
        nint stream = 0, image = 0, bitmap = 0, graphics = 0, attributes = 0;
        try
        {
            stream = SHCreateMemStream(source, (uint)source.Length);
            Check(GdipLoadImageFromStream(stream, out image));
            Check(GdipGetImageWidth(image, out int w));
            Check(GdipGetImageHeight(image, out int h));
            if (w is < 1 or > 4096 || h is < 1 or > 4096)
                throw new InvalidDataException("游戏图标的宽高不能超过 4096 像素。");
            // iOS asset catalogs require RGB with no alpha channel, even for fully opaque pixels.
            Check(GdipCreateBitmapFromScan0(size, size, 0, opaque ? 0x21808 : 0x26200A, 0, out bitmap));
            Check(GdipGetImageGraphicsContext(bitmap, out graphics));
            Check(GdipGraphicsClear(graphics, opaque ? 0xff000000 : 0u));
            Check(GdipSetInterpolationMode(graphics, 7)); // High quality bicubic
            Check(GdipSetPixelOffsetMode(graphics, 4)); // Half-pixel sampling
            double scale = size / (double)Math.Max(w,h);
            int width = Math.Max(1,(int)Math.Round(w * scale));
            int height = Math.Max(1,(int)Math.Round(h * scale));
            Check(GdipCreateImageAttributes(out attributes));
            Check(GdipSetImageAttributesWrapMode(attributes,3,0,0)); // Mirror edge pixels when resampling.
            Check(GdipDrawImageRectRectI(graphics,image,(size-width)/2,(size-height)/2,width,height,
                0,0,w,h,2,attributes,0,0));
            GdipDeleteGraphics(graphics);
            graphics = 0;
            CreateStreamOnHGlobal(0,true,out var output);
            try
            {
                var png = new Guid("557cf406-1a04-11d3-9a73-0000f81ef32e");
                Check(GdipSaveImageToStream(bitmap,output,ref png,0));
                output.Stat(out var info,1);
                var bytes = new byte[info.cbSize];
                output.Seek(0,0,0);
                output.Read(bytes,bytes.Length,0);
                return bytes;
            }
            finally { Marshal.ReleaseComObject(output); }
        }
        finally
        {
            if (attributes != 0) GdipDisposeImageAttributes(attributes);
            if (graphics != 0) GdipDeleteGraphics(graphics);
            if (bitmap != 0) GdipDisposeImage(bitmap);
            if (image != 0) GdipDisposeImage(image);
            if (stream != 0) Marshal.Release(stream);
            GdiplusShutdown(token);
        }
    }
}
