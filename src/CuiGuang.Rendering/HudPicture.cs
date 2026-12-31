using System.Runtime.InteropServices;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

/// <summary>Embed a validated local image using the same file formats and limits as UI import.</summary>
public static class UiPictureAsset
{
    const int MaxBytes = 4 * 1024 * 1024;
    static bool Supported(string path) => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp";

    public static List<string> Names(string projectRoot)
    {
        if (string.IsNullOrEmpty(projectRoot)) return [];
        try
        {
            var assets = ProjectDatabase.Inside(projectRoot,Path.Combine(projectRoot,"Assets"));
            var options = new EnumerationOptions { RecurseSubdirectories=true, IgnoreInaccessible=true,
                AttributesToSkip=FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };
            return new DirectoryInfo(assets).EnumerateFiles("*",options)
                .Where(f => Supported(f.Name) && f.Length is > 0 and <= MaxBytes)
                .Select(f => Path.GetRelativePath(assets,f.FullName).Replace('\\','/'))
                .Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    public static void Assign(UiWidget widget, string projectRoot, string? name)
    {
        if (widget.Kind is not (UiKind.Image or UiKind.RawImage)) throw new InvalidDataException("请选择图像组件。");
        if (name == null) { widget.Picture = null; widget.PictureName = null; return; }
        if (string.IsNullOrEmpty(projectRoot) || !Supported(name) || Path.IsPathRooted(name) ||
            name.Split('/','\\').Any(part => part is "." or ".." or ""))
            throw new InvalidDataException("请选择项目 Assets 中的 PNG、JPEG 或 BMP。");
        var assets = ProjectDatabase.Inside(projectRoot, Path.Combine(projectRoot,"Assets"));
        string path = ProjectDatabase.Inside(assets, Path.Combine(assets,name));
        AssignFile(widget,path);
        widget.PictureName = Path.GetRelativePath(assets,path).Replace('\\','/');
    }

    /// <summary>For a standalone scene, embed the file selected by the native file picker.</summary>
    public static void AssignFile(UiWidget widget, string path)
    {
        if (widget.Kind is not (UiKind.Image or UiKind.RawImage) || !Supported(path))
            throw new InvalidDataException("请选择 PNG、JPEG 或 BMP 图像。");
        using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > MaxBytes) throw new InvalidDataException("图片大小须在 4 MiB 以内。");
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        if (HudPicture.Decode(bytes,out _,out _) == null) throw new InvalidDataException("请选择有效图片，宽高各不超过 4096 像素。");
        widget.Picture = bytes;
        widget.PictureName = null;
    }
}

// WPF-independent decoder for local UI textures in the native swapchain.
internal static class HudPicture
{
    [StructLayout(LayoutKind.Sequential)]
    struct Startup { public uint Version; public nint Callback; public int Background, External; }
    [StructLayout(LayoutKind.Sequential)]
    struct Data { public int Width, Height, Stride, Format; public nint Pixels, Reserved; }
    const string Gdi="gdiplus.dll";
    [DllImport(Gdi)] static extern int GdiplusStartup(out nint token,ref Startup options,nint data);
    [DllImport(Gdi)] static extern void GdiplusShutdown(nint token);
    [DllImport(Gdi)] static extern int GdipLoadImageFromStream(nint stream,out nint image);
    [DllImport(Gdi)] static extern int GdipGetImageWidth(nint image,out int width);
    [DllImport(Gdi)] static extern int GdipGetImageHeight(nint image,out int height);
    [DllImport(Gdi)] static extern int GdipBitmapLockBits(nint image,nint rect,uint mode,int format,out Data data);
    [DllImport(Gdi)] static extern int GdipBitmapUnlockBits(nint image,ref Data data);
    [DllImport(Gdi)] static extern int GdipDisposeImage(nint image);
    [DllImport("shlwapi.dll",ExactSpelling=true)] static extern nint SHCreateMemStream(byte[] bytes,uint length);

    public static byte[]? Decode(byte[] source,out int width,out int height)
    {
        width=height=0;
        Startup options=new(){Version=1,External=1};
        if(GdiplusStartup(out var token,ref options,0)!=0)return null;
        nint stream=0,image=0;
        try
        {
            stream=SHCreateMemStream(source,(uint)source.Length);
            if(stream==0 || GdipLoadImageFromStream(stream,out image)!=0 ||
               GdipGetImageWidth(image,out width)!=0 || GdipGetImageHeight(image,out height)!=0 ||
               width is <1 or >4096 || height is <1 or >4096 ||
               GdipBitmapLockBits(image,0,1,0x26200A,out var data)!=0)return null;
            try
            {
                byte[] result=GC.AllocateUninitializedArray<byte>(width*height*4);
                for(int y=0;y<height;y++)Marshal.Copy(data.Pixels+y*data.Stride,result,y*width*4,width*4);
                return result;
            }
            finally { GdipBitmapUnlockBits(image,ref data); }
        }
        finally
        {
            if(image!=0)GdipDisposeImage(image);
            if(stream!=0)Marshal.Release(stream);
            GdiplusShutdown(token);
        }
    }
}
