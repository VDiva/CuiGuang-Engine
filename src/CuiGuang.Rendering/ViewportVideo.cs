using System.Numerics;
using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public sealed partial class WindowOutput
    {
        readonly Dictionary<Component,VideoFrame> videoFrames = [];
        readonly List<VideoFrame> visibleVideos = [];

        sealed class VideoFrame : IDisposable
        {
            public readonly Component Clip;
            public readonly int Width, Height;
            public readonly ID3D11Texture2D Texture;
            public readonly ID3D11ShaderResourceView View;
            public bool Attached;

            public VideoFrame(ID3D11Device device, Component clip, int width, int height)
            {
                Clip = clip;
                Width = width;
                Height = height;
                // RV32's unused fourth byte can be zero. X8 samples as opaque alpha.
                Texture = device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8X8_UNorm,
                    (uint)width,(uint)height,mipLevels:1,bindFlags:BindFlags.ShaderResource));
                try { View = device.CreateShaderResourceView(Texture); }
                catch { Texture.Dispose(); throw; }
            }

            public void Dispose()
            {
                View.Dispose();
                Texture.Dispose();
            }
        }

        /// <summary>Upload top-down BGRX on the renderer thread. The decoder can reuse the buffer on return.</summary>
        public void UpdateVideo(VideoPlayerComponent clip, nint buffer, int width, int height, int stride)
            => UpdateFrame(clip,buffer,width,height,stride);

        void UpdateFrame(Component clip, nint buffer, int width, int height, int stride)
        {
            if (buffer == 0) throw new ArgumentNullException(nameof(buffer));
            if (width is < 1 or > 16384 || height is < 1 or > 16384 || stride < width * 4)
                throw new ArgumentException("Invalid RV32 frame dimensions or pitch.");
            if (!videoFrames.TryGetValue(clip,out var frame) || frame.Width != width || frame.Height != height)
            {
                ClearFrame(clip);
                videoFrames.Add(clip,frame = new VideoFrame(owner._device,clip,width,height));
            }
            owner._context.UpdateSubresource(frame.Texture,0,null,buffer,(uint)stride,0);
        }

        public void ClearVideo(VideoPlayerComponent clip) => ClearFrame(clip);

        void ClearFrame(Component clip)
        {
            if (!videoFrames.Remove(clip,out var frame)) return;
            visibleVideos.Remove(frame);
            frame.Dispose();
        }

        void ReleaseVideos()
        {
            foreach (var frame in videoFrames.Values) frame.Dispose();
            videoFrames.Clear();
            visibleVideos.Clear();
        }

        // A paused or hidden clip keeps its last frame. Drop detached textures on
        // scene changes even if the next frame is presented in the editor view.
        unsafe void PrepareVideos(Scene scene, PlaySession? session)
        {
            visibleVideos.Clear();
            foreach (var frame in videoFrames.Values) frame.Attached = false;
            // Keep paused video textures attached while their owner is hidden
            // by the editor's temporary visibility filter.
            foreach (var obj in (session?.Scene ?? scene).Objects)
            foreach (var component in obj.Components)
            {
                if (component is not (VideoPlayerComponent or Stage2DComponent)) continue;
                bool shown = session != null && (session.Scene == scene || scene.Objects.Contains(obj))
                    && component.Enabled && obj.ActiveInHierarchy;
                if (shown && component is Stage2DComponent stage && !stage.Pixels.IsEmpty)
                {
                    fixed (int* pixels = stage.Pixels)
                        UpdateFrame(stage,(nint)pixels,stage.FrameWidth,stage.FrameHeight,stage.FrameWidth * 4);
                }
                if (!videoFrames.TryGetValue(component,out var frame)) continue;
                frame.Attached = true;
                if (shown) visibleVideos.Add(frame);
            }
            foreach (var (clip,frame) in videoFrames)
                if (!frame.Attached) ClearFrame(clip);
        }

        // Share the HUD's textured-quad pass and uniform scaling. Movies are
        // composited in scene order, before the first interactive HUD element.
        void DrawVideos()
        {
            static float Fraction(float value) => float.IsFinite(value) ? Math.Clamp(value,0,100)/100 : 0;
            foreach (var frame in visibleVideos)
            {
                var clip = frame.Clip as VideoPlayerComponent;
                float width, height, x, y;
                if (clip == null)
                {
                    float scale = Math.Min((float)w/frame.Width, (float)h/frame.Height);
                    width = scale * frame.Width / w;
                    height = scale * frame.Height / h;
                    x = (1-width)/2; y = (1-height)/2;
                }
                else
                {
                    width = Fraction(clip.WidthPercent); height = Fraction(clip.HeightPercent);
                    x = Fraction(clip.X); y = Fraction(clip.Y);
                }
                if (width == 0 || height == 0) continue;
                // The shader divides Rect by the texture dimensions. Normalize
                // those dimensions to the visible size reported by the decoder.
                float scaleX = clip?.VideoWidth > 0 ? (float)frame.Width/clip.VideoWidth : 1;
                float scaleY = clip?.VideoHeight > 0 ? (float)frame.Height/clip.VideoHeight : 1;
                var data = new HudData
                {
                    Rect = new(width*w*scaleX,height*h*scaleY,0,0),
                    Ink = Vector4.One, Style = new(3,0,0,0), UV = new(0,0,1,1), Params = new(1,1,1,0),
                    TopLeft = new(2*x-1,1-2*y,0,1)
                };
                data.TopRight = data.TopLeft + new Vector4(2*width,0,0,0);
                data.BottomLeft = data.TopLeft - new Vector4(0,2*height,0,0);
                data.BottomRight = data.TopRight - new Vector4(0,2*height,0,0);
                owner._context.UpdateSubresource(data,hudBuffer!);
                owner._context.PSSetShaderResource(2,frame.View);
                owner._context.Draw(6,0);
            }
        }
    }
}
