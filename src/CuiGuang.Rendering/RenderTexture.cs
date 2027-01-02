using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // Media Engine requires a typed surface. X8 also makes LibVLC's unused alpha
    // byte opaque. One view serves both the HUD and the scene display shader.
    class RenderTexture : IDisposable
    {
        public readonly int Width, Height;
        public readonly ID3D11Texture2D Texture;
        public readonly ID3D11ShaderResourceView View;
        public const Format PixelFormat = Format.B8G8R8X8_UNorm;

        public RenderTexture(ID3D11Device device, int width, int height)
        {
            Width = width;
            Height = height;
            Texture = device.CreateTexture2D(new Texture2DDescription(PixelFormat,
                (uint)width,(uint)height,mipLevels:1,bindFlags:BindFlags.ShaderResource | BindFlags.RenderTarget));
            try { View = device.CreateShaderResourceView(Texture); }
            catch { Texture.Dispose(); throw; }
        }

        public void Dispose()
        {
            View.Dispose();
            Texture.Dispose();
        }
    }

    VideoInputs? videoInputs;
    public VideoInputs VideoTextures => videoInputs ??= new();

    // Classic WPF renders the scene separately from its HUD. Freeze changed video
    // frames on the UI thread so the optional DirectFrames thread never touches WPF.
    public sealed class VideoInputs
    {
        internal VideoInputs() { }
        sealed class Entry
        {
            public RenderTexture? Target;
            public int Width, Height;
            public long Revision;
            public byte[] Pixels = [];
            public bool Active, Dirty;
        }
        readonly Dictionary<string,Entry> entries = new(StringComparer.Ordinal);

        internal void Discard()
        {
            foreach (var entry in entries.Values) entry.Active = false;
        }

        /// <summary>Supply tightly packed BGRX pixels for the next scene draw. Use a unique revision per decoded frame.</summary>
        public void Submit(string channel, int width, int height, long revision, Action<byte[]> copy)
        {
            if (width is < 1 or > 16384 || height is < 1 or > 16384 || (long)width*height > 4096L*8192)
                throw new ArgumentException("Invalid video frame dimensions.");
            if (!entries.TryGetValue(channel,out var entry)) entries.Add(channel,entry = new Entry());
            if (entry.Revision != revision || entry.Width != width || entry.Height != height)
            {
                int size = width*height*4;
                if (entry.Pixels.Length != size) entry.Pixels = GC.AllocateUninitializedArray<byte>(size);
                copy(entry.Pixels);
                entry.Width = width;
                entry.Height = height;
                entry.Revision = revision;
                entry.Dirty = true;
            }
            entry.Active = true;
        }

        internal unsafe void Collect(Renderer renderer)
        {
            foreach (var (channel,entry) in entries)
            {
                if (!entry.Active)
                {
                    entry.Target?.Dispose();
                    entries.Remove(channel);
                    continue;
                }
                entry.Active = false;
                if (entry.Target == null || entry.Width != entry.Target.Width || entry.Height != entry.Target.Height)
                {
                    entry.Target?.Dispose();
                    entry.Target = new RenderTexture(renderer._device,entry.Width,entry.Height);
                }
                if (entry.Dirty)
                {
                    fixed (byte* pixels = entry.Pixels)
                        renderer._context.UpdateSubresource(entry.Target.Texture,0,null,(nint)pixels,(uint)entry.Width*4,0);
                    entry.Dirty = false;
                }
                renderer._displayViews.Add((channel,entry.Target.View,true));
            }
        }

        internal void Release()
        {
            foreach (var entry in entries.Values) entry.Target?.Dispose();
            entries.Clear();
        }
    }
}
