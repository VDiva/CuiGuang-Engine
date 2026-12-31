using System.ComponentModel;
using System.Globalization;
using System.Numerics;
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
        ID3D11PixelShader? hudShader;
        ID3D11BlendState? hudBlend;
        ID3D11Buffer? hudBuffer;
        PlaySession? displayed;
        Scene? displayedScene;

        [StructLayout(LayoutKind.Sequential)]
        struct HudData { public Vector4 Rect, Ink, Style, UV, Params; }

        static bool IsVisible(PlaySession? game, GameObject obj, HudComponent spec) =>
            obj.ActiveInHierarchy && spec.Enabled && (!spec.OnlyOnWin || game?.Won == true);

        /// <summary>Hit-test the editor preview without dispatching button or script events.</summary>
        public GameObject? PickUi(Scene scene, float x, float y)
        {
            if (displayed != null || displayedScene != scene || !(x >= 0 && y >= 0 && x < w && y < h)) return null;
            for (int i = visible.Count - 1; i >= 0; --i)
            {
                var item = visible[i];
                if (x >= item.X && y >= item.Y && x < item.X + item.DrawWidth && y < item.Y + item.DrawHeight &&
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
                if (!UiInput.Clickable(spec) || x < item.X || y < item.Y ||
                    x >= item.X + item.DrawWidth || y >= item.Y + item.DrawHeight ||
                    !IsVisible(session, item.Owner, spec) || !item.Owner.Components.Contains(spec) ||
                    !session.Scene.Objects.Contains(item.Owner)) continue;
                return UiInput.Activate(session,item.Owner,spec,(x-item.X)/item.DrawWidth,(y-item.Y)/item.DrawHeight);
            }
            return false;
        }

        void ReleaseLabels()
        {
            displayed = null;
            displayedScene = null;
            foreach (var label in labels.Values) label.Dispose();
            labels.Clear();
            visible.Clear();
            stale.Clear();
        }

        void DrawHud(ID3D11Texture2D image, PlaySession? session) => DrawUi(image,session?.Scene,session);

        // Preview anchored UI directly from the document without starting a play session.
        void DrawUi(ID3D11Texture2D image, Scene? scene, PlaySession? session)
        {
            if (session != displayed || scene != displayedScene) ReleaseLabels();
            if (scene == null) return;
            displayedScene = scene;
            displayed = session;
            foreach (var item in visible) item.Visible = false;
            visible.Clear();
            foreach (var obj in scene.Objects)
            foreach (var component in obj.Components)
            {
                if (component is not HudComponent spec || !IsVisible(session,obj,spec)) continue;
                if (session != null && spec.Widget is {Kind:UiKind.RawImage,Picture:null}) continue;
                bool anchored=UiLayout.TryResolve(obj,w,h,out var layout);
                if (anchored ? !layout.Visible : session == null) continue;
                if (!labels.TryGetValue(spec, out var label)) labels.Add(spec, label = new Label(spec));
                label.Visible = true;
                label.Owner = obj;
                label.Layer = FrameWork.UiManager.GetLayer(obj);
                label.Order = visible.Count;
                label.CanvasOrder = layout.SortingOrder;
                label.X = (int)MathF.Round(anchored?layout.X:Math.Clamp(spec.X,0,100) * w / 100f);
                label.Y = (int)MathF.Round(anchored?layout.Y:Math.Clamp(spec.Y,0,100) * h / 100f);
                label.BoxWidth = anchored ? (int)Math.Clamp(MathF.Round(layout.Width),1,32767) : 0;
                label.BoxHeight = anchored ? (int)Math.Clamp(MathF.Round(layout.Height),1,32767) : 0;
                label.Scale = anchored ? layout.Scale : Math.Min(1,w/1050f);
                visible.Add(label);
            }
            if (visible.Count < labels.Count)
            {
                foreach (var (key,item) in labels)
                    if (!item.Visible) { item.Dispose(); stale.Add(key); }
                foreach (var key in stale) labels.Remove(key);
                stale.Clear();
            }
            if (visible.Count == 0) return;
            visible.Sort(static (a,b) => a.CanvasOrder != b.CanvasOrder ? a.CanvasOrder.CompareTo(b.CanvasOrder)
                : a.Layer == b.Layer ? a.Order.CompareTo(b.Order) : a.Layer.CompareTo(b.Layer));
            if (hudShader == null)
            {
                var code = ShaderLibrary.Get("Hud","PSHud");
                hudShader = owner._device.CreatePixelShader(code.Span);
            }
            hudBlend ??= owner._device.CreateBlendState(BlendDescription.AlphaBlend);
            hudBuffer ??= owner._device.CreateBuffer(80,BindFlags.ConstantBuffer);
            var context = owner._context;
            using var target = owner._device.CreateRenderTargetView(image);
            context.OMSetRenderTargets(target);
            try
            {
                context.OMSetBlendState(hudBlend);
                context.RSSetState(owner._solid);
                context.VSSetShader(owner._skyVS);
                context.PSSetShader(hudShader);
                context.PSSetConstantBuffer(3,hudBuffer);
                foreach (var label in visible)
                {
                    if (label.X < -Math.Max(label.BoxWidth,4096) || label.X >= w ||
                        label.Y < -Math.Max(label.BoxHeight,4096) || label.Y >= h) continue;
                    var spec = label.Spec;
                    int size = float.IsFinite(spec.FontSize)
                        ? (int)MathF.Round(Math.Clamp(spec.FontSize * label.Scale,10,140)) : 18;
                    label.Update(owner,session,size,Math.Clamp(w,64,4096));
                    float progress = spec.Widget is {Kind:UiKind.Slider} range ? range.Progress : spec.Kind == HudKind.Progress
                        ? Math.Clamp((session?.Score ?? 0) / (float)Math.Max(1,session?.Goal ?? 0),0,1) : -1;
                    // Resize the control without reallocating or stretching its text texture.
                    int width = label.DrawWidth, height = label.DrawHeight;
                    bool plain = spec.Kind == HudKind.Label && label.BoxWidth > 0 && spec.Widget?.Kind!=UiKind.InputField;
                    var picture = spec.Widget?.Kind is UiKind.Image or UiKind.RawImage;
                    var data = new HudData
                    {
                        Rect = new(label.X,label.Y,width,height),
                        Ink = ParseColor(spec.Color),
                        UV = spec.Widget?.UV ?? default,
                        Params = new(UiLayout.Opacity(label.Owner),spec.Widget?.Fill??1,spec.Widget?.PreserveAspect==true?1:0,spec.Widget?.Direction??0),
                        Style = new(picture ? label.View==null?2:3 : spec.Widget?.Kind==UiKind.Slider ? 4 : spec.Kind == HudKind.Button ? 1 : plain ? -1 : 0,progress,
                            spec.Kind == HudKind.Button ? Math.Max(0,(width-label.Width)/2) : plain ? -15 : 0,
                            (height-label.Height)/2)
                    };
                    context.UpdateSubresource(data,hudBuffer);
                    context.RSSetViewport(label.X,label.Y,Math.Min(width,w-label.X),Math.Min(height,h-label.Y));
                    context.PSSetShaderResource(2,label.View!);
                    context.Draw(3,0);
                }
            }
            finally
            {
                context.PSSetShaderResource(2,null!);
                context.PSSetConstantBuffer(3,null!);
                context.OMSetBlendState(null!);
                context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
                context.RSSetViewport(0,0,w,h);
            }
        }

        static Vector4 ParseColor(string text)
        {
            var raw = text.AsSpan().Trim().TrimStart('#');
            if (!uint.TryParse(raw, NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var value)) return Vector4.One;
            if (raw.Length is 3 or 4)
                return new Vector4((value>>8)&15,(value>>4)&15,value&15,raw.Length==4 ? value>>12 : 15)/15;
            return raw.Length is 6 or 8
                ? new Vector4((value>>16)&255,(value>>8)&255,value&255,raw.Length==8 ? value>>24 : 255)/255
                : Vector4.One;
        }

        // Only changed strings and font sizes touch GDI. Movement, tint and the
        // progress bar are driven by shader constants, with no scene readback.
        sealed class Label(HudComponent spec) : IDisposable
        {
            public readonly HudComponent Spec = spec;
            public GameObject Owner = null!;
            public int Layer, Order, X, Y, Width, Height, CanvasOrder;
            public int BoxWidth, BoxHeight;
            public int DrawWidth => BoxWidth > 0 ? BoxWidth : Width;
            public int DrawHeight => BoxHeight > 0 ? BoxHeight : Height;
            public float Scale;
            public bool Visible;
            public ID3D11ShaderResourceView? View;
            ID3D11Texture2D? texture;
            (string Text, int Score, int Goal, bool Paused, int Time, int Size, int Limit, bool Bar, bool Checked) previous;
            byte[]? picture;

            public void Update(Renderer renderer, PlaySession? session, int size, int limit)
            {
                if(Spec.Widget is {Kind:UiKind.Image or UiKind.RawImage} image)
                {
                    if(picture==image.Picture)return;
                    Dispose();
                    picture=image.Picture;
                    if(picture!=null && HudPicture.Decode(picture,out int width,out int height) is {} pixels)
                    {
                        Width=width;Height=height;
                        View=UploadTexture(renderer._device,renderer._context,pixels,width,height);
                    }
                    return;
                }
                var text = Spec.Text ?? "";
                float time = session?.CompletionTime ?? session?.Elapsed ?? 0;
                var state = (Text: text, Score: text.Contains("{score}") ? session?.Score ?? 0 : 0,
                    Goal: text.Contains("{goal}") ? session?.Goal ?? 0 : 0,
                    Paused: session?.Paused == true && text.Contains("{state}"),
                    Time: text.Contains("{time}") ? (int)Math.Round(time*10d,MidpointRounding.AwayFromZero) : 0,
                    Size: size, Limit: limit, Bar: Spec.Kind == HudKind.Progress,Checked:Spec.Widget?.Checked==true);
                if (state == previous && View != null) return;
                if (text.Contains('{'))
                    text = text.Replace("{score}",state.Score.ToString()).Replace("{goal}",state.Goal.ToString())
                        .Replace("{time}",time.ToString("0.0")).Replace("{state}",state.Paused ? "暂停" : "运行");
                if (Spec.Widget?.Kind==UiKind.Toggle) text=(state.Checked?"☑ ":"☐ ")+text;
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
