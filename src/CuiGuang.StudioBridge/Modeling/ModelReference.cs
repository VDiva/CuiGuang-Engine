using System.Numerics;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace CuiGuang.StudioBridge.Modeling;

// A window-local guide, kept out of the editable mesh, undo history and GLB.
// Its anchor and fitted size are in world units, so pan and zoom move the
// drawing and the model together. The three panels share the same scale.
internal sealed class ModelReference(ModelView view) : FrameworkElement
{
    Vector3 anchor;
    double width, height;
    public BitmapSource? Source { get; private set; }
    public bool Split { get; set; }
    public double Scale { get; set; } = 1;
    public double Spacing { get; set; } = 1;

    internal sealed record Guide(ModelTexture File, Vector3 Center,double Width,double Height,bool Split,double Scale,double Spacing,double Opacity,bool Visible);
    ModelTexture? texture;
    internal Guide? Capture()=>texture==null?null:new(texture,anchor,width,height,Split,Scale,Spacing,Opacity,Visibility==Visibility.Visible);
    internal void Restore(Guide? g)
    {
        SetTexture(g?.File);
        if(g==null)return;
        anchor=g.Center; width=g.Width; height=g.Height; Split=g.Split; Scale=g.Scale;
        Spacing=g.Spacing; Opacity=g.Opacity; Visibility=g.Visible?Visibility.Visible:Visibility.Collapsed;
        InvalidateVisual();
    }
    public void SetImage(string? path)=>SetTexture(path==null?null:ModelTexture.Load(path));
    void SetTexture(ModelTexture? file)
    {
        if (file == null) Source = null;
        else
        {

            var data = Core.ImageDecoder.Decode(file.Data, out int w, out int h, 4096, resize:true)
                ?? throw new InvalidDataException("无法读取参考图，请检查图片尺寸和格式。");
            var image = BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,data,w*4);
            image.Freeze();
            Source = image;
        }
        texture=file;
        Split = false;
        Spacing = 1;
        Align();
    }

    public void Align()
    {
        anchor = view.Center;
        width = view.ActualWidth / view.Zoom;
        height = view.ActualHeight / view.Zoom;
        Scale = 1;
        Visibility = Source == null ? Visibility.Collapsed : Visibility.Visible;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Source == null) return;
        int panel = 0, columns = Split ? 3 : 1;
        if (Split)
        {
            // Do not leave a misleading front view behind a freely orbited mesh.
            if (Math.Abs(view.Pitch) > .001f) return;
            float yaw = MathF.IEEERemainder(view.Yaw, MathF.Tau);
            if (Math.Abs(yaw - MathF.PI / 2) < .001f) panel = 1;
            else if (Math.Abs(Math.Abs(yaw) - MathF.PI) < .001f) panel = 2;
            else if (Math.Abs(yaw) > .001f) return;
        }
        var center = view.Project(anchor);
        double ratio = (double)Source.PixelWidth / (columns * Source.PixelHeight);
        double h = Math.Min(height, width / ratio) * Scale * view.Zoom;
        double w = h * ratio, x = center.X - w/2, y = center.Y - h/2;
        // Move both dividers symmetrically. Widening the two outer panels
        // keeps their hands or tools from leaking into the side elevation.
        double bleed = (1 - Spacing) * w * (panel == 1 ? -2 : 1);
        if (Split) dc.PushClip(new RectangleGeometry(new(x - bleed, y, w + 2*bleed, h)));
        double shift = Split ? 1 + (panel-1)*Spacing : 0;
        dc.DrawImage(Source, new(x - shift*w, y, columns*w, h));
        if (Split) dc.Pop();
    }
}

internal sealed partial class ModelStudio
{
    void ReferencePanel()
    {
        var guide = view.Reference;
        actions.Children.Add(Command("参考图…","frame",() =>
        {
            var dialog = new OpenFileDialog { Title="打开建模参考图", Filter="PNG / JPEG|*.png;*.jpg;*.jpeg" };
            if (dialog.ShowDialog(this) != true) return;
            guide.SetImage(dialog.FileName);TouchProject();
            RefreshPanel();
            Tell("已载入参考图。横排正、侧、背三视图可选「三等分」。保存工程可保留参考图。");
        }));
        if (guide.Source == null) return;
        void Show(int panel)
        {
            guide.Split = panel >= 0;TouchProject();
            guide.Visibility = Visibility.Visible;
            if (guide.Split) Look(panel * MathF.PI / 2, 0);
            else guide.InvalidateVisual();
            RefreshPanel();
        }
        Duo(actions, Wrap("整图",()=>Show(-1),!guide.Split), Wrap("三等分",()=>Show(0),guide.Split));
        if (guide.Split)
        {
            var row = new UniformGrid { Columns=3 };
            row.Children.Add(Wrap("正面",()=>Show(0)));
            row.Children.Add(Wrap("侧面",()=>Show(1)));
            row.Children.Add(Wrap("背面",()=>Show(2)));
            actions.Children.Add(row);
            Range(actions,"视图间距",guide.Spacing,.8,1.2,v=>{guide.Spacing=v;TouchProject();guide.InvalidateVisual();});
            actions.Children.Add(Note("切换正、侧、后视自动对齐。其他角度暂时隐藏。"));
        }
        Range(actions,"不透明度",guide.Opacity,0,1,v=>{guide.Opacity=v;TouchProject();});
        Range(actions,"参考图缩放",guide.Scale,.25,3,v=>{guide.Scale=v;TouchProject();guide.InvalidateVisual();});
        bool visible = guide.Visibility == Visibility.Visible;
        Duo(actions, Wrap(visible?"隐藏":"显示",()=>
        {
            guide.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;TouchProject();
            RefreshPanel();
        }), Wrap("移除",()=>{guide.SetImage(null);TouchProject();RefreshPanel();}));
        actions.Children.Add(Wrap("按当前视野对齐",()=>{guide.Align();TouchProject();RefreshPanel();}));
    }
}
