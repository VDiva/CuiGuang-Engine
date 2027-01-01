using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class GraphPanel
{
    internal void UseLibraryTexture(string path)
    {
        Add(SurfaceNodeKind.Texture,duplicate:new SurfaceNode{Kind=SurfaceNodeKind.Texture,Texture=ReadImage(path)});
        FitGraph();
    }
    internal void UseLibraryFunction(string path)
    {
        if(graph.Nodes.Count>=64)throw new InvalidDataException("节点已满。");
        var f=ImportFunction(path,graph);
        Add(SurfaceNodeKind.Function,duplicate:new SurfaceNode{Kind=SurfaceNodeKind.Function,FunctionName=f.Name,A=selected?.Id??graph.Output});
        FitGraph();
    }
    void SelectTexture(SurfaceNode node)
    {
        var picker = new OpenFileDialog
        {
            Title = "选择采样贴图", Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff"
        };
        if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            node.Texture = ReadImage(picker.FileName);
            selected = node;
            Update();
        }
        catch (Exception ex) { Error("无法载入贴图 · " + ex.Message); }
    }

    static TextureMap ReadImage(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        BitmapSource source = decoder.Frames[0];
        double scale = 2048d / Math.Max(source.PixelWidth, source.PixelHeight);
        if (scale < 1) source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        var image = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var bgra = new byte[checked(image.PixelWidth * image.PixelHeight * 4)];
        image.CopyPixels(bgra, image.PixelWidth * 4, 0);
        return new TextureMap(Path.GetFileName(path), image.PixelWidth, image.PixelHeight, bgra);
    }

    void TextureSettings(StackPanel group, SurfaceNode n)
    {
        Property(group, "采样贴图", Btn(n.Texture?.Name ?? "选择图片…", "将图片嵌入材质，最长边 2048", () => SelectTexture(n)));
        var actions = Row();
        if (OriginalTexture(slot) is { } original)
            actions.Children.Add(Btn("使用原图", original.Name, () => { n.Texture = original; Update(); }));
        if (n.Texture != null)
            actions.Children.Add(Btn("消除接缝", "以 10% 宽度对齐两侧边缘，仅替换此节点的图像，可撤销", () =>
            {
                n.Texture = SurfaceMaps.FeatherEdges(n.Texture, .1f);
                Update();
                preview.InspectTiling(3);
            }));
        if (n.Texture != null)
            actions.Children.Add(Btn("清除", "取消贴图并输出白色", () => { n.Texture = null; Update(); }));
        group.Children.Add(actions);
        if (n.Texture == null)
            group.Children.Add(Text("未指定图片，采样结果为白色。", Gold, 11).Margin(0, 4));
        else
            group.Children.Add(Text($"{n.Texture.Width} × {n.Texture.Height}  ·  {n.Texture.StoredByteCount / 1024:N0} KB",
                Muted, 11).Margin(0, 4));
        Property(group, "输出通道", Choice(["RGB", "Alpha"], n.SampleAlpha ? 1 : 0, i => { n.SampleAlpha = i == 1; Update(); }));
        Property(group, "缩放 U", Number(n.UVScale.X, v => { n.UVScale = new(v, n.UVScale.Y); Update(); }, -128, 128));
        Property(group, "缩放 V", Number(n.UVScale.Y, v => { n.UVScale = new(n.UVScale.X, v); Update(); }, -128, 128));
        Property(group, "偏移 U", Number(n.UVOffset.X, v => { n.UVOffset = new(v, n.UVOffset.Y); Update(); }, -128, 128));
        Property(group, "偏移 V", Number(n.UVOffset.Y, v => { n.UVOffset = new(n.UVOffset.X, v); Update(); }, -128, 128));
    }
}
