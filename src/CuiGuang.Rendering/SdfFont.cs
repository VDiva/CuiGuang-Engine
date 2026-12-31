using System.ComponentModel;
using System.Runtime.InteropServices;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

/// <summary>One grapheme in baseline coordinates, positive Y down. Pixels are
/// tightly packed R8. 128 is the contour and values above it are inside.</summary>
public readonly record struct SdfGlyph(byte[] Pixels, int Width, int Height, int Left, int Top, float Advance)
{
    public const float Range = 12;
}

/// <summary>Owned by one renderer thread. Faces returned by GetFont are borrowed
/// for text layout and drawing. Private fonts are never installed on the system.</summary>
public sealed class SdfFontCache : IDisposable
{
    public const int MaxFontBytes = UiFontFile.MaxBytes;
    readonly List<SdfFont> faces = [];
    bool disposed;

    // Layout runs before drawing and can run on another thread. Only borrow
    // live faces owned by this thread, without keeping an old viewport alive.
    [ThreadStatic] static List<WeakReference<SdfFontCache>>? caches;

    public SdfFontCache()
    {
        if (!OperatingSystem.IsWindows()) return;
        UiLayout.MeasureText ??= UiTextLayout.MeasurePreferred;
        caches ??= [];
        caches.RemoveAll(static item => !item.TryGetTarget(out var cache) || cache.disposed);
        caches.Add(new(this));
    }

    internal static SdfFontCache? Current
    {
        get
        {
            if (caches != null)
                foreach (var item in caches)
                    if (item.TryGetTarget(out var cache) && !cache.disposed) return cache;
            return null;
        }
    }

    public SdfFont GetFont(string? family, byte[]? data, bool bold, bool italic)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if (string.IsNullOrWhiteSpace(family) || family.Length >= 32 || family.Contains('\0'))
            family = UiTextStyle.Default.FontFamily;
        if (data is { Length: 0 or > MaxFontBytes }) data = null;
        for (int i=faces.Count-1;i>=0;i--)
        {
            var face = faces[i];
            if (face.Key != (family,data,bold,italic)) continue;
            if (i != faces.Count-1) { faces.RemoveAt(i); faces.Add(face); }
            return face;
        }
        var created = new SdfFont(family,data,bold,italic);
        if (faces.Count == 8) { faces[0].Release(); faces.RemoveAt(0); }
        faces.Add(created);
        return created;
    }

    public void Dispose()
    {
        foreach (var face in faces) face.Release();
        faces.Clear();
        disposed = true;
    }

    /// <summary>Validate a standalone TrueType or OpenType asset before embedding it.
    /// Ask Windows to accept it too. A readable name table alone is insufficient.</summary>
    public static string? FamilyName(byte[] data)
    {
        var family = Register(data,out var handle);
        if (handle != 0) RemoveFontMemResourceEx(handle);
        return family;
    }

    internal static string? Register(byte[] data, out nint handle)
    {
        handle = 0;
        if (data is not { Length: >= 12 and <= MaxFontBytes } || !OperatingSystem.IsWindows()) return null;
        var family = UiFontFile.ReadFamily(data);
        if (family == null) return null;
        handle = AddFontMemResourceEx(data,(uint)data.Length,0,out _);
        return handle == 0 ? null : family;
    }

    [DllImport("gdi32.dll")] static extern nint AddFontMemResourceEx(byte[] data,uint size,nint reserved,out uint count);
    [DllImport("gdi32.dll")] internal static extern bool RemoveFontMemResourceEx(nint handle);
}

public sealed class SdfFont
{
    const int Supersample = 2;
    const int MaxMaskBytes = 4 * 1024 * 1024;
    readonly Dictionary<string,SdfGlyph> glyphs = new(StringComparer.Ordinal);
    readonly Queue<string> order = new();
    Dictionary<int,float>? pairs;
    int maskBytes;
    nint dc, font, bitmap, memoryFont, pixels;
    int width, height;
    internal readonly (string Family,byte[]? Data,bool Bold,bool Italic) Key;
    public int EmSize => 64;
    public int Ascent { get; }
    public int Descent { get; }
    public int LineHeight { get; }

    internal SdfFont(string family,byte[]? data,bool bold,bool italic)
    {
        Key = (family,data,bold,italic);
        try
        {
            if (data != null) family = SdfFontCache.Register(data,out memoryFont) ?? family;
            dc = CreateCompatibleDC(0);
            if (dc == 0) throw new Win32Exception();
            // ANTIALIASED_QUALITY, never ClearType: the mask contains one coverage channel.
            font = CreateFontW(-EmSize*Supersample,0,0,0,bold ? 700 : 400,italic ? 1u : 0u,
                0,0,1,0,0,4,0,family);
            if (font == 0 || SelectObject(dc,font) == 0 || !GetTextMetricsW(dc,out var metrics))
                throw new Win32Exception();
            Ascent = Math.Clamp((metrics.Ascent+1)/Supersample,0,256);
            Descent = Math.Clamp((metrics.Descent+1)/Supersample,0,256);
            LineHeight = Math.Max(1,Ascent+Descent+Math.Clamp(metrics.ExternalLeading/Supersample,0,256));
            SetBkMode(dc,1);
            SetTextColor(dc,0xffffff);
        }
        catch { Release(); throw; }
    }

    internal void Release()
    {
        // Delete the private DC first to unselect its font and DIB.
        if (dc != 0) DeleteDC(dc);
        if (bitmap != 0) DeleteObject(bitmap);
        if (font != 0) DeleteObject(font);
        if (memoryFont != 0) SdfFontCache.RemoveFontMemResourceEx(memoryFont);
        dc = bitmap = font = memoryFont = pixels = 0;
        glyphs.Clear();
        order.Clear();
        pairs = null;
    }

    public float Kerning(string left,string right)
    {
        ObjectDisposedException.ThrowIf(dc == 0,this);
        if (left.Length != 1 || right.Length != 1) return 0;
        if (pairs == null)
        {
            pairs = [];
            uint count = GetKerningPairsW(dc,0,null);
            if (count is > 0 and <= 65536)
            {
                var data = new Pair[count];
                uint read = GetKerningPairsW(dc,count,data);
                for (int i=0;i<read && i<count;i++)
                    pairs[(data[i].First<<16) | data[i].Second] = (float)data[i].Amount / Supersample;
            }
        }
        return pairs.GetValueOrDefault((left[0]<<16) | right[0]);
    }

    public SdfGlyph GetGlyph(string textElement) => GetGlyph(textElement,false);

    internal SdfGlyph GetGlyph(string textElement,bool measureOnly)
    {
        ObjectDisposedException.ThrowIf(dc == 0,this);
        if (textElement.Length == 0) return new([],0,0,0,0,0);
        if (textElement.Length > 128) textElement = "\uFFFD";
        if (glyphs.TryGetValue(textElement,out var glyph)) return glyph;
        glyph = Rasterize(textElement,measureOnly);
        if (measureOnly) return glyph;
        while (order.Count > 0 && (order.Count >= 1024 || maskBytes + glyph.Pixels.Length > MaxMaskBytes))
        {
            glyphs.Remove(order.Dequeue(),out var old);
            maskBytes -= old.Pixels.Length;
        }
        glyphs.Add(textElement,glyph);
        order.Enqueue(textElement);
        maskBytes += glyph.Pixels.Length;
        return glyph;
    }

    void EnsureBitmap(int w,int h)
    {
        if (width >= w && height >= h) return;
        var info = new BitmapInfo { Size=40, Width=w, Height=-h, Planes=1, Bits=32 };
        var next = CreateDIBSection(dc,ref info,0,out var ptr,0,0);
        if (next == 0) throw new Win32Exception();
        if (SelectObject(dc,next) == 0) { DeleteObject(next); throw new Win32Exception(); }
        if (bitmap != 0) DeleteObject(bitmap);
        (bitmap,pixels,width,height) = (next,ptr,w,h);
    }

    unsafe SdfGlyph Rasterize(string text,bool measureOnly)
    {
        // DrawTextW uses Windows font linking for missing characters. Keep a
        // UTF-16 text element intact, including surrogate pairs and combining marks.
        const uint flags = 0x800 | 0x20 | 0x100; // DT_NOPREFIX | DT_SINGLELINE | DT_NOCLIP
        Rect rect = default;
        DrawTextW(dc,text,text.Length,ref rect,flags|0x400);
        int advance = Math.Clamp(rect.Right,0,1536);
        float step = (float)advance / Supersample;
        if (measureOnly || string.IsNullOrWhiteSpace(text)) return new([],0,0,0,0,step);
        int margin = EmSize;
        int w = (Math.Max(advance,EmSize*Supersample)+margin*2+1)&~1;
        int h = (Ascent+Descent)*Supersample+margin*2;
        EnsureBitmap(w,h);
        var surface = new Span<uint>((void*)pixels,width*h);
        surface.Clear();
        rect = new() { Left=margin, Top=margin, Right=w, Bottom=h };
        DrawTextW(dc,text,text.Length,ref rect,flags);
        GdiFlush();
        int left=w, top=h, right=-1, bottom=-1;
        for (int y=0;y<h;y++)
        {
            var row = surface.Slice(y*width,w);
            int first = row.IndexOfAnyExcept(0u);
            if (first < 0) continue;
            left = Math.Min(left,first);
            right = Math.Max(right,row.LastIndexOfAnyExcept(0u));
            top = Math.Min(top,y);
            bottom = y;
        }
        if (right < left) return new([],0,0,0,0,step);
        const int pad = (int)SdfGlyph.Range+1;
        int x0 = left/2-pad, y0 = top/2-pad;
        int gw = right/2+1+pad-x0, gh = bottom/2+1+pad-y0;
        var mask = new byte[gw*gh];
        for (int y=top/2;y<=bottom/2;y++)
        for (int x=left/2;x<=right/2;x++)
        {
            int i = (2*y)*width + x*2;
            mask[(y-y0)*gw+x-x0] = (byte)(((byte)surface[i]+(byte)surface[i+1]+
                (byte)surface[i+width]+(byte)surface[i+width+1]+2)/4);
        }
        GlyphDistance.Encode(mask,gw,gh);
        return new(mask,gw,gh,x0-margin/2,y0-margin/2-Ascent,step);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo
    {
        public int Size, Width, Height;
        public ushort Planes, Bits;
        public int Compression, ImageSize, XPixels, YPixels, Used, Important;
    }
    [StructLayout(LayoutKind.Sequential,Size=60)]
    struct TextMetrics { public int Height, Ascent, Descent, InternalLeading, ExternalLeading; }
    [StructLayout(LayoutKind.Sequential)]
    struct Pair { public ushort First,Second; public int Amount; }

    const string Gdi = "gdi32.dll";
    [DllImport(Gdi)] static extern nint CreateCompatibleDC(nint dc);
    [DllImport(Gdi, CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern nint CreateFontW(int height,int width,int angle,int orientation,int weight,uint italic,
        uint underline,uint strike,uint charset,uint precision,uint clip,uint quality,uint pitch,string face);
    [DllImport(Gdi,ExactSpelling=true)] static extern bool GetTextMetricsW(nint dc,out TextMetrics metrics);
    [DllImport(Gdi,ExactSpelling=true)] static extern uint GetKerningPairsW(nint dc,uint count,[Out] Pair[]? data);
    [DllImport(Gdi)] static extern nint CreateDIBSection(nint dc,ref BitmapInfo info,uint usage,out nint pixels,nint file,uint offset);
    [DllImport(Gdi)] static extern nint SelectObject(nint dc,nint obj);
    [DllImport(Gdi)] static extern uint SetTextColor(nint dc,uint color);
    [DllImport(Gdi)] static extern int SetBkMode(nint dc,int mode);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int DrawTextW(nint dc,string text,int length,ref Rect bounds,uint flags);
    [DllImport(Gdi)] static extern bool GdiFlush();
    [DllImport(Gdi)] static extern bool DeleteObject(nint obj);
    [DllImport(Gdi)] static extern bool DeleteDC(nint dc);
}
