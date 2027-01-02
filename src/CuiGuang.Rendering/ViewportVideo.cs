using System.Numerics;
using CuiGuang.Core;
using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    readonly bool _videoSupport;

    public sealed partial class WindowOutput
    {
        readonly Dictionary<Component,VideoFrame> videoFrames = [];
        readonly List<VideoFrame> visibleVideos = [];
        // Borrow the uploaded frame for this viewport only. A receiver never owns the texture.
        readonly Dictionary<string,VideoFrame> renderTextures = new(StringComparer.Ordinal);

        sealed class VideoFrame(ID3D11Device device, Component clip, int width, int height)
            : RenderTexture(device,width,height)
        {
            public readonly Component Clip = clip;
            public bool Attached;
            public GameObject? Owner;
            int ownerIndex = -1;
            public bool StillIn(Scene scene)
            {
                // Sync omits inactive owners, and the editor can present a filtered scene.
                // Keep their paused frame without retaining objects removed from the session.
                if (Owner != null && Owner.Components.Contains(Clip))
                {
                    if ((uint)ownerIndex < (uint)scene.Objects.Count && scene.Objects[ownerIndex] == Owner) return true;
                    ownerIndex = scene.Objects.IndexOf(Owner);
                    if (ownerIndex >= 0) return true;
                }
                for (int i=0;i<scene.Objects.Count;i++)
                    if (scene.Objects[i].Components.Contains(Clip))
                    {
                        Owner = scene.Objects[i];
                        ownerIndex = i;
                        return true;
                    }
                return false;
            }
            public Vector2 DisplayScale => Clip is VideoPlayerComponent { VideoWidth: > 0, VideoHeight: > 0 } video
                ? new((float)Width/video.VideoWidth, (float)Height/video.VideoHeight) : Vector2.One;
        }

        /// <summary>Upload top-down BGRX on the renderer thread. The decoder can reuse the buffer on return.</summary>
        public void UpdateVideo(VideoPlayerComponent clip, nint buffer, int width, int height, int stride)
            => UpdateFrame(clip,buffer,width,height,stride);

        void UpdateFrame(Component clip, nint buffer, int width, int height, int stride)
        {
            if (buffer == 0) throw new ArgumentNullException(nameof(buffer));
            if (width is < 1 or > 16384 || height is < 1 or > 16384 || stride < width * 4)
                throw new ArgumentException("Invalid RV32 frame dimensions or pitch.");
            var frame = VideoTarget(clip,width,height);
            owner._context.UpdateSubresource(frame.Texture,0,null,buffer,(uint)stride,0);
        }

        VideoFrame VideoTarget(Component clip, int width, int height)
        {
            if (!videoFrames.TryGetValue(clip,out var frame) || frame.Width != width || frame.Height != height)
            {
                ClearFrame(clip);
                videoFrames.Add(clip,frame = new VideoFrame(owner._device,clip,width,height));
            }
            return frame;
        }

        public void ClearVideo(VideoPlayerComponent clip) => ClearFrame(clip);

        /// <summary>Borrow a named video texture for a custom HUD pass. Reacquire each frame, do not dispose.</summary>
        public ID3D11ShaderResourceView? RenderTextureView(string? name) =>
            string.IsNullOrWhiteSpace(name) ? null : renderTextures.GetValueOrDefault(name.Trim())?.View;

        internal void CollectVideoDisplays()
        {
            foreach (var (channel,frame) in renderTextures)
                owner._displayViews.Add((channel,frame.View,true));
        }

        void ClearFrame(Component clip)
        {
            if (!videoFrames.Remove(clip,out var frame)) return;
            visibleVideos.Remove(frame);
            foreach (var (name,source) in renderTextures)
                if (source == frame) { renderTextures.Remove(name); break; }
            frame.Dispose();
        }

        void ReleaseVideos()
        {
            foreach (var frame in videoFrames.Values) frame.Dispose();
            videoFrames.Clear();
            visibleVideos.Clear();
            renderTextures.Clear();
        }

        // A paused or hidden clip keeps its last frame. Drop detached textures on
        // scene changes even if the next frame is presented in the editor view.
        internal unsafe void PrepareVideos(Scene scene, PlaySession? session)
        {
            visibleVideos.Clear();
            renderTextures.Clear();
            foreach (var frame in videoFrames.Values) frame.Attached = false;
            foreach (var (obj,component) in owner._activeWorld.VideoItems)
            {
                bool shown = session != null && (session.Scene == scene || session.Scene.Objects.Contains(obj))
                    && component.Enabled;
                if (shown && component is Stage2DComponent stage && !stage.Pixels.IsEmpty)
                {
                    fixed (int* pixels = stage.Pixels)
                        UpdateFrame(stage,(nint)pixels,stage.FrameWidth,stage.FrameHeight,stage.FrameWidth * 4);
                }
                if (!videoFrames.TryGetValue(component,out var frame)) continue;
                frame.Attached = true;
                frame.Owner = obj;
                if (!shown) continue;
                if (component is VideoPlayerComponent { TargetTexture.Length: > 0 } video)
                    renderTextures.TryAdd(video.TargetTexture,frame);
                else visibleVideos.Add(frame);
            }
            foreach (var (clip,frame) in videoFrames)
                if (!frame.Attached && !frame.StillIn(session?.Scene ?? scene)) ClearFrame(clip);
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
                var displayScale = frame.DisplayScale;
                var data = new HudData
                {
                    Rect = new(width*w*displayScale.X,height*h*displayScale.Y,0,0),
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
