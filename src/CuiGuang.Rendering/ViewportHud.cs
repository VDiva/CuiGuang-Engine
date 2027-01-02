using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CuiGuang.Core;
using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public sealed partial class WindowOutput
    {
        readonly Dictionary<HudComponent, Label> labels = [];
        readonly List<Label> visible = [];
        readonly List<HudComponent> stale = [];
        readonly Stack<Label> spareLabels = new();
        ID3D11VertexShader? hudVertices;
        ID3D11PixelShader? hudShader;
        ID3D11BlendState? hudBlend;
        ID3D11Buffer? hudBuffer;
        ID3D11Buffer? scrollBuffer;
        UiClipProjection[]? scrollMasks;
        PlaySession? displayed;
        Scene? displayedScene;
        UiView displayedView;

        [StructLayout(LayoutKind.Sequential)]
        struct HudData
        {
            public Vector4 Rect, Ink, Style, UV, Params;
            public Vector4 TopLeft, TopRight, BottomLeft, BottomRight, DepthScale, ButtonTint;
        }

        static bool IsVisible(PlaySession? game, GameObject obj, HudComponent spec) =>
            obj.ActiveInHierarchy && spec.Enabled && (!spec.OnlyOnWin || game?.Won == true);

        bool Hit(Label item, float x, float y, out Vector2 uv)
        {
            if (item.BoxWidth > 0)
                return item.Quad.TryHit(new(x,y),out uv) &&
                    displayedView.InsideScrollViews(item.Owner,new(x,y)) &&
                    (item.Quad.Overlay || !displayedView.Occluded(item.Quad,uv));
            uv = new((x-item.X)/item.DrawWidth,(y-item.Y)/item.DrawHeight);
            return uv.X >= 0 && uv.Y >= 0 && uv.X < 1 && uv.Y < 1;
        }

        /// <summary>Hit-test the editor preview without dispatching button or script events.</summary>
        public GameObject? PickUi(Scene scene, float x, float y)
        {
            if (displayed != null || displayedScene != scene || !(x >= 0 && y >= 0 && x < w && y < h)) return null;
            for (int i = visible.Count - 1; i >= 0; --i)
            {
                var item = visible[i];
                if (Hit(item,x,y,out _) &&
                    IsVisible(null,item.Owner,item.Spec) && item.Owner.Components.Contains(item.Spec) &&
                    scene.Objects.Contains(item.Owner)) return item.Owner;
            }
            return null;
        }

        /// <summary>Dispatch one pointer press, in swapchain pixels, to the topmost visible button.</summary>
        public bool ClickHud(PlaySession session, float x, float y)
        {
            if (displayed != session || !(x >= 0 && y >= 0 && x < w && y < h)) return false;
            for (int i = visible.Count - 1; i >= 0; --i)
            {
                var item = visible[i];
                var spec = item.Spec;
                if (!UiInput.Clickable(spec) || spec.Widget?.RaycastTarget == false || !Hit(item,x,y,out var uv) ||
                    !IsVisible(session, item.Owner, spec) || !item.Owner.Components.Contains(spec) ||
                    !session.Scene.Objects.Contains(item.Owner)) continue;
                return UiInput.DeferScrollClick(session,item.Owner,spec,uv) ||
                    UiInput.Activate(session,item.Owner,spec,uv.X,uv.Y);
            }
            return false;
        }

        void ReleaseLabels()
        {
            displayed = null;
            displayedScene = null;
            foreach (var label in labels.Values) label.Dispose();
            labels.Clear();
            spareLabels.Clear();
            visible.Clear();
            stale.Clear();
        }

        // All descendants with the same nearest scroll viewport share its mask stack.
        // The depth limit matches UiLayout.Resolve. Invisible ancestors hide their subtree.
        unsafe int BindScrollMasks(GameObject viewport)
        {
            scrollMasks ??= new UiClipProjection[256];
            int count = 0;
            for (GameObject? p = viewport; p != null; p = UiLayout.ScrollParent(p))
            {
                if (count >= scrollMasks.Length || !displayedView.TryProject(p,out var quad) ||
                    !UiClipProjection.TryCreate(quad,out scrollMasks[count])) return -1;
                count++;
            }
            scrollBuffer ??= owner._device.CreateBuffer((uint)(scrollMasks.Length*Unsafe.SizeOf<UiClipProjection>()),
                BindFlags.ConstantBuffer,ResourceUsage.Dynamic,CpuAccessFlags.Write);
            var context = owner._context;
            var mapping = context.Map(scrollBuffer,0,MapMode.WriteDiscard);
            try { scrollMasks.AsSpan(0,count).CopyTo(new Span<UiClipProjection>(mapping.DataPointer.ToPointer(),count)); }
            finally { context.Unmap(scrollBuffer,0); }
            context.PSSetConstantBuffer(6,scrollBuffer);
            return count;
        }

        // Preview anchored UI directly from the document without starting a play session.
        void DrawUi(ID3D11Texture2D image, Scene? scene, PlaySession? session)
        {
            if (session != displayed || scene != displayedScene) ReleaseLabels();
            if (scene == null) return;
            displayedScene = scene;
            displayed = session;
            // The studio can project a filtered scene without disabling its objects in play mode.
            if (session != null) session.InputView = displayedView;
            foreach (var item in visible) item.Visible = false;
            visible.Clear();
            var projector = new UiView.HudProjector(displayedView);
            // DrawScene has already synchronized the exact (possibly filtered) scene.
            var world = owner.renderWorlds.GetValue(scene,static _ => new RenderWorld());
            foreach (var (obj,spec) in world.HudItems)
            {
                if (!IsVisible(session,obj,spec)) continue;
                VideoFrame? video = null;
                if (session != null && spec.Widget is { Kind:UiKind.RawImage } raw)
                {
                    if (raw.RenderTexture.Length != 0) renderTextures.TryGetValue(raw.RenderTexture,out video);
                    if (video == null && raw.Picture == null) continue;
                }
                var rect = obj.Get<RectTransformComponent>();
                bool anchored = rect != null;
                UiQuad quad = default;
                if (anchored ? !projector.TryVisible(obj,rect!,out quad) : session == null) continue;
                var layout = quad.Box;
                if (!labels.TryGetValue(spec, out var label))
                {
                    if (!spareLabels.TryPop(out label)) label = new Label();
                    label.Spec = spec;
                    labels.Add(spec,label);
                }
                label.Visible = true;
                label.Video = video;
                label.Owner = obj;
                label.WindowOrder = session == null ? 0 : UiManager.GetLayer(obj);
                label.Layer = UiLayout.SortingLayer(obj);
                label.Order = visible.Count;
                label.CanvasOrder = layout.SortingOrder;
                label.Quad = quad;
                if (!anchored)
                {
                    label.X = (int)MathF.Round(Math.Clamp(spec.X,0,100) * w / 100f);
                    label.Y = (int)MathF.Round(Math.Clamp(spec.Y,0,100) * h / 100f);
                }
                label.BoxWidth = anchored ? (int)Math.Clamp(MathF.Round(layout.Width),1,32767) : 0;
                label.BoxHeight = anchored ? (int)Math.Clamp(MathF.Round(layout.Height),1,32767) : 0;
                label.Scale = anchored ? layout.Scale : Math.Min(1,w/1050f);
                visible.Add(label);
            }
            if (visible.Count < labels.Count)
            {
                foreach (var (key,item) in labels)
                    if (!item.Visible)
                    {
                        item.Dispose();
                        stale.Add(key);
                        if (spareLabels.Count < 128)
                        {
                            item.Reset();
                            spareLabels.Push(item);
                        }
                    }
                foreach (var key in stale) labels.Remove(key);
                stale.Clear();
            }
            if (visible.Count == 0 && visibleVideos.Count == 0) return;
            // Keep a canvas together when tilted. The root depth is shared by its children.
            visible.Sort(static (a,b) =>
            {
                if (a.Overlay != b.Overlay) return a.Overlay ? 1 : -1;
                if (a.WindowOrder != b.WindowOrder) return a.WindowOrder.CompareTo(b.WindowOrder);
                if (a.Layer != b.Layer) return a.Layer.CompareTo(b.Layer);
                if (a.CanvasOrder != b.CanvasOrder) return a.CanvasOrder.CompareTo(b.CanvasOrder);
                if (!a.Overlay && a.Quad.Depth != b.Quad.Depth) return b.Quad.Depth.CompareTo(a.Quad.Depth);
                return a.Order.CompareTo(b.Order);
            });
            hudVertices ??= owner._device.CreateVertexShader(ShaderLibrary.Get("Hud","VSHud").Span);
            hudShader ??= owner._device.CreatePixelShader(ShaderLibrary.Get("Hud","PSHud").Span);
            hudBlend ??= owner._device.CreateBlendState(BlendDescription.AlphaBlend);
            hudBuffer ??= owner._device.CreateBuffer((uint)Unsafe.SizeOf<HudData>(),BindFlags.ConstantBuffer);
            var context = owner._context;
            var target = owner.AcquireRenderTargetView(image, out var owned);
            using var temporary = owned ? target : null;
            context.OMSetRenderTargets(target);
            try
            {
                context.OMSetBlendState(hudBlend);
                context.RSSetState(owner._doubleSided);
                context.RSSetViewport(0,0,w,h);
                context.VSSetShader(hudVertices);
                context.VSSetConstantBuffer(3,hudBuffer);
                context.PSSetShader(hudShader);
                context.PSSetConstantBuffer(3,hudBuffer);
                context.PSSetShaderResource(3,owner._postDepthView);
                // World-space canvases read the scene depth directly, with no full-size depth copy.
                var depthScale = new Vector4((float)owner._width/w,(float)owner._height/h,0,0);
                if (visibleVideos.Count != 0) DrawVideos();
                GameObject? boundViewport = null;
                int boundCount = 0;
                foreach (var label in visible)
                {
                    var viewport = label.BoxWidth > 0 ? UiLayout.ScrollParent(label.Owner) : null;
                    if (viewport != null && viewport != boundViewport)
                    {
                        boundViewport = viewport;
                        boundCount = BindScrollMasks(viewport);
                    }
                    int maskCount = viewport != null ? boundCount : 0;
                    if (maskCount < 0) continue;
                    var spec = label.Spec;
                    int size = float.IsFinite(spec.FontSize)
                        ? (int)MathF.Round(Math.Clamp(spec.FontSize * label.Scale,10,140)) : 18;
                    bool canvasText = label.BoxWidth > 0 && spec.HasCanvasText();
                    if (!canvasText && label.Video == null)
                        label.Update(owner,session,size,Math.Clamp(Math.Max(label.BoxWidth,w),64,4096));
                    var view = label.Video?.View ?? label.View;
                    var scale = label.Video?.DisplayScale ?? Vector2.One;
                    float progress = spec.Widget is {Kind:UiKind.Slider} range ? range.Progress : spec.Kind == HudKind.Progress
                        ? Math.Clamp((session?.Score ?? 0) / (float)Math.Max(1,session?.Goal ?? 0),0,1) : -1;
                    // Resize the control without reallocating or stretching its text texture.
                    int width = label.DrawWidth, height = label.DrawHeight;
                    bool plain = spec.Kind == HudKind.Label && label.BoxWidth > 0 && spec.Widget?.Kind!=UiKind.InputField;
                    var picture = spec.Widget?.Kind is UiKind.Image or UiKind.RawImage;
                    var data = new HudData
                    {
                        Rect = new(width*scale.X,height*scale.Y,label.Overlay ? 0 : 1,maskCount),
                        DepthScale = depthScale,
                        Ink = UiRichText.SceneColor(spec.Color),
                        UV = spec.Widget?.UV ?? default,
                        Params = new(UiLayout.Opacity(label.Owner),spec.Widget?.Fill??1,spec.Widget?.PreserveAspect==true?1:0,spec.Widget?.Direction??0),
                        Style = new(canvasText ? 1.5f : picture ? view==null?2:3 : spec.Widget?.Kind==UiKind.Slider ? 4 : spec.Kind == HudKind.Button ? 1 : plain ? -1 : 0,progress,
                            spec.Kind == HudKind.Button ? Math.Max(0,(width-label.Width)/2) : plain ? -15 : 0,
                            (height-label.Height)/2)
                    };
                    if (spec.Kind == HudKind.Button && spec.ButtonStyle is { } style)
                    {
                        var mouse = Input.MousePosition;
                        bool hover = session != null && Hit(label, mouse.X, mouse.Y, out _);
                        var state = UiInput.ButtonState(session, label.Owner, spec, hover, Input.GetMouseButton(0));
                        data.ButtonTint = UiRichText.SceneColor(style.Background(state));
                        data.DepthScale.Z = 1;
                    }
                    if (label.BoxWidth > 0)
                    {
                        data.TopLeft = label.Quad.TopLeft;
                        data.TopRight = label.Quad.TopRight;
                        data.BottomLeft = label.Quad.BottomLeft;
                        data.BottomRight = label.Quad.BottomRight;
                    }
                    else
                    {
                        // Legacy HUD uses percentage offsets and a size measured from the glyphs.
                        data.TopLeft = new(label.X*2f/w-1,1-label.Y*2f/h,0,1);
                        data.TopRight = data.TopLeft + new Vector4(width*2f/w,0,0,0);
                        data.BottomLeft = data.TopLeft - new Vector4(0,height*2f/h,0,0);
                        data.BottomRight = data.TopRight - new Vector4(0,height*2f/h,0,0);
                    }
                    context.UpdateSubresource(data,hudBuffer);
                    if (!canvasText || spec.Kind == HudKind.Button)
                    {
                        context.PSSetShaderResource(2,view!);
                        context.Draw(6,0);
                    }
                    if (canvasText) DrawText(label,session);
                }
            }
            finally
            {
                context.PSSetShaderResource(2,null!);
                context.PSSetShaderResource(3,null!);
                context.VSSetConstantBuffer(3,null!);
                context.PSSetConstantBuffer(3,null!);
                context.PSSetConstantBuffer(6,null!);
                context.OMSetBlendState(null!);
                context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
                context.RSSetViewport(0,0,w,h);
            }
        }

        // Only changed strings and font sizes touch GDI. Movement, tint and the
        // progress bar are driven by shader constants, with no scene readback.
        sealed class Label : IDisposable
        {
            public HudComponent Spec = null!;
            public GameObject Owner = null!;
            public int WindowOrder, Layer, Order, X, Y, Width, Height, CanvasOrder;
            public int BoxWidth, BoxHeight;
            public UiQuad Quad;
            public bool Overlay => BoxWidth == 0 || Quad.Overlay;
            public int DrawWidth => BoxWidth > 0 ? BoxWidth : Video?.Width ?? Width;
            public int DrawHeight => BoxHeight > 0 ? BoxHeight : Video?.Height ?? Height;
            public VideoFrame? Video;
            public float Scale;
            public UiTextLayout? Layout;
            public bool Visible;
            public ID3D11ShaderResourceView? View;
            ID3D11Texture2D? texture;
            (string Text, int Score, int Goal, bool Paused, int Time, int Size, int Limit, bool Bar, bool? Checked) previous;
            byte[]? picture;

            public void Reset()
            {
                Spec = null!;
                Owner = null!;
                Video = null;
                Layout = null;
                picture = null;
                previous = default;
                Width = Height = X = Y = 0;
            }

            public void Update(Renderer renderer, PlaySession? session, int size, int limit)
            {
                if(Spec.Widget is {Kind:UiKind.Image or UiKind.RawImage} image)
                {
                    // A widget may switch modes without leaving the visible set.
                    // Only an image view can satisfy an image cache hit.
                    if(texture==null && picture==image.Picture)return;
                    Dispose();
                    previous=default;
                    Width=Height=0;
                    picture=image.Picture;
                    if(picture!=null && ImageDecoder.Decode(picture,out int width,out int height) is {} pixels)
                    {
                        Width=width;Height=height;
                        View=UploadTexture(renderer._device,renderer._context,pixels,width,height);
                    }
                    return;
                }
                if(picture!=null)
                {
                    Dispose();
                    picture=null;
                }
                var text = Spec.Text ?? "";
                float time = session?.CompletionTime ?? session?.Elapsed ?? 0;
                var state = (Text: text, Score: text.Contains("{score}") ? session?.Score ?? 0 : 0,
                    Goal: text.Contains("{goal}") ? session?.Goal ?? 0 : 0,
                    Paused: session?.Paused == true && text.Contains("{state}"),
                    Time: text.Contains("{time}") ? (int)Math.Round(time*10d,MidpointRounding.AwayFromZero) : 0,
                    Size: size, Limit: limit, Bar: Spec.Kind == HudKind.Progress,
                    Checked: Spec.Widget is { Kind:UiKind.Toggle } toggle ? toggle.Checked : (bool?)null);
                if (state == previous && View != null) return;
                if (text.Contains('{')) text = Spec.DisplayText(session);
                if (state.Checked is bool on) text=(on?"☑ ":"☐ ")+text;
                Rasterize(renderer,text.Length > 1024 ? text[..1024] : text,size,limit,state.Bar);
                previous = state;
            }

            unsafe void Rasterize(Renderer renderer, string text, int size, int limit, bool bar)
            {
                const uint flags = 0x800 | 0x20; // DT_NOPREFIX | DT_SINGLELINE
                nint dc = CreateCompatibleDC(0);
                if (dc == 0) throw new Win32Exception();
                nint font=0, bitmap=0, oldFont=0, oldBitmap=0;
                try
                {
                    font = CreateFontW(-size,0,0,0,600,0,0,0,1,0,0,4,0,"Microsoft YaHei UI");
                    if (font == 0 || (oldFont = SelectObject(dc,font)) == 0) throw new Win32Exception();
                    Rect rect = default;
                    DrawTextW(dc,text,text.Length,ref rect,flags|0x400);
                    int width = Math.Min(limit,Math.Max(bar ? 160 : 28,rect.Right + 27));
                    int height = Math.Clamp(Math.Max(size,rect.Bottom)+11+(bar ? 9 : 0),16,256);
                    var info = new BitmapInfo { Size=40, Width=width, Height=-height, Planes=1, Bits=32 };
                    bitmap = CreateDIBSection(dc,ref info,0,out var pixels,0,0);
                    if (bitmap == 0 || pixels == 0 || (oldBitmap = SelectObject(dc,bitmap)) == 0) throw new Win32Exception();
                    new Span<byte>((void*)pixels,width*height*4).Clear();
                    SetBkMode(dc,1);
                    SetTextColor(dc,0xffffff);
                    rect = new Rect { Left=15, Top=5, Right=width-12, Bottom=height };
                    DrawTextW(dc,text,text.Length,ref rect,flags|0x8000);
                    GdiFlush();
                    if (Width != width || Height != height || View == null)
                    {
                        Dispose();
                        Width = width;
                        Height = height;
                        texture = renderer._device.CreateTexture2D(new Texture2DDescription(ColorFormat,
                            (uint)width,(uint)height,mipLevels:1,bindFlags:BindFlags.ShaderResource));
                        View = renderer._device.CreateShaderResourceView(texture);
                    }
                    renderer._context.UpdateSubresource(texture!,0,null,pixels,(uint)width*4,0);
                }
                finally
                {
                    if (oldBitmap != 0) SelectObject(dc,oldBitmap);
                    if (oldFont != 0) SelectObject(dc,oldFont);
                    if (bitmap != 0) DeleteObject(bitmap);
                    if (font != 0) DeleteObject(font);
                    DeleteDC(dc);
                }
            }

            public void Dispose()
            {
                View?.Dispose(); View = null;
                texture?.Dispose(); texture = null;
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

            const string Gdi = "gdi32.dll";
            [DllImport(Gdi)] static extern nint CreateCompatibleDC(nint dc);
            [DllImport(Gdi, CharSet=CharSet.Unicode, ExactSpelling=true)]
            static extern nint CreateFontW(int h,int w,int angle,int orient,int weight,uint italic,uint underline,
                uint strike,uint charset,uint precision,uint clip,uint quality,uint pitch,string face);
            [DllImport(Gdi)] static extern nint CreateDIBSection(nint dc,ref BitmapInfo info,uint usage,out nint pixels,nint file,uint offset);
            [DllImport(Gdi)] static extern nint SelectObject(nint dc,nint obj);
            [DllImport(Gdi)] static extern uint SetTextColor(nint dc,uint color);
            [DllImport(Gdi)] static extern int SetBkMode(nint dc,int mode);
            [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
            static extern int DrawTextW(nint dc,string text,int length,ref Rect bounds,uint flags);
            [DllImport(Gdi)] static extern bool GdiFlush();
            [DllImport(Gdi)] static extern bool DeleteObject(nint obj);
            [DllImport(Gdi)] static extern bool DeleteDC(nint dc);
        }
    }
}
