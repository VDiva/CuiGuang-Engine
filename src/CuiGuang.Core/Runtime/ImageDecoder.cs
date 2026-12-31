using System.Runtime.InteropServices;

namespace CuiGuang.Core;

// WPF-independent decoder for local UI textures in the native swapchain.
internal static partial class ImageDecoder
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
    [DllImport(Gdi)] static extern int GdipCreateBitmapFromScan0(int width,int height,int stride,int format,nint pixels,out nint bitmap);
    [DllImport(Gdi)] static extern int GdipGetImageGraphicsContext(nint bitmap,out nint graphics);
    [DllImport(Gdi)] static extern int GdipDrawImageRectI(nint graphics,nint image,int x,int y,int width,int height);
    [DllImport(Gdi)] static extern int GdipDeleteGraphics(nint graphics);
    [DllImport(Gdi)] static extern int GdipBitmapLockBits(nint image,nint rect,uint mode,int format,out Data data);
    [DllImport(Gdi)] static extern int GdipBitmapUnlockBits(nint image,ref Data data);
    [DllImport(Gdi)] static extern int GdipDisposeImage(nint image);
    [DllImport("shlwapi.dll",ExactSpelling=true)] static extern nint SHCreateMemStream(byte[] bytes,uint length);

    public static byte[]? Decode(byte[] source,out int width,out int height,int limit = 4096,bool resize = false)
    {
        width=height=0;
        Startup options=new(){Version=1,External=1};
        if(GdiplusStartup(out var token,ref options,0)!=0)return null;
        nint stream=0,image=0,thumbnail=0;
        try
        {
            stream=SHCreateMemStream(source,(uint)source.Length);
            if(stream==0 || GdipLoadImageFromStream(stream,out image)!=0 ||
               GdipGetImageWidth(image,out width)!=0 || GdipGetImageHeight(image,out height)!=0 ||
               width < 1 || height < 1)return null;
            if(width > limit || height > limit)
            {
                if(!resize || limit < 1 || (long)width*height > 8192L*8192)return null;
                double scale=(double)limit/Math.Max(width,height);
                width=Math.Max(1,(int)Math.Round(width*scale));
                height=Math.Max(1,(int)Math.Round(height*scale));
                if(GdipCreateBitmapFromScan0(width,height,0,0x26200A,0,out thumbnail)!=0 ||
                   GdipGetImageGraphicsContext(thumbnail,out var graphics)!=0)return null;
                try { if(GdipDrawImageRectI(graphics,image,0,0,width,height)!=0)return null; }
                finally { GdipDeleteGraphics(graphics); }
            }
            var bitmap=thumbnail==0 ? image : thumbnail;
            if(GdipBitmapLockBits(bitmap,0,1,0x26200A,out var data)!=0)return null;
            try
            {
                byte[] result=GC.AllocateUninitializedArray<byte>(width*height*4);
                for(int y=0;y<height;y++)Marshal.Copy(data.Pixels+y*data.Stride,result,y*width*4,width*4);
                return result;
            }
            finally { GdipBitmapUnlockBits(bitmap,ref data); }
        }
        finally
        {
            if(thumbnail!=0)GdipDisposeImage(thumbnail);
            if(image!=0)GdipDisposeImage(image);
            if(stream!=0)Marshal.Release(stream);
            GdiplusShutdown(token);
        }
    }
}
