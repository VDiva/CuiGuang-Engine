using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using FilePath=System.IO.Path;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class EffectsPanel
{
    const string AssetFilter="材质或贴图|*.cgmat;*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|材质|*.cgmat|贴图|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff";

    static FxImage ReadTexture(string path)
    {
        using var input=File.OpenRead(path);
        if(input.Length>64*1024*1024)throw new InvalidDataException("请选择不超过 64 MiB 的贴图。");
        var frame=BitmapFrame.Create(input,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
        if(frame.PixelWidth<=0 || frame.PixelHeight<=0 || (long)frame.PixelWidth*frame.PixelHeight>67108864)
            throw new InvalidDataException("贴图尺寸无效或超过 6400 万像素。");
        bool wide=frame.PixelWidth>=frame.PixelHeight;
        input.Position=0;
        var image=new BitmapImage();
        image.BeginInit();
        image.CacheOption=BitmapCacheOption.OnLoad;
        image.StreamSource=input;
        if(wide) image.DecodePixelWidth=Math.Min(512,frame.PixelWidth);
        else image.DecodePixelHeight=Math.Min(512,frame.PixelHeight);
        image.EndInit();
        var converted=new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);
        var pixels=new byte[converted.PixelWidth*converted.PixelHeight*4];
        converted.CopyPixels(pixels,converted.PixelWidth*4,0);
        return new FxImage {Width=converted.PixelWidth,Height=converted.PixelHeight,Bgra=pixels};
    }

    string AssetFile(string path)=>assetPath==null?FilePath.GetFullPath(path):
        FilePath.GetFullPath(path,FilePath.GetDirectoryName(assetPath)!);

    public void UseLibraryAsset(string path)
    {
        if(row<0||row>=graph.Layers.Count)throw new InvalidOperationException("请先选中一个发射器。");
        ImportOutput(graph.Layers[row].Draw,path);
    }
    void ImportOutput(FxOutput target,string path)
    {
        var copy=target.Copy();
        if(FilePath.GetExtension(path).Equals(".cgmat",StringComparison.OrdinalIgnoreCase))
            FxMaterialBinding.Bind(copy,path,assetPath);
        else
        {
            var texture=ReadTexture(path);
            FxMaterialBinding.Unbind(copy);
            copy.Texture=texture;
            copy.TexturePath=assetPath==null?FilePath.GetFullPath(path):FilePath.GetRelativePath(FilePath.GetDirectoryName(assetPath)!,path);
            FxSheet.ImportLayout(path,copy);
        }
        int index=graph.Layers.FindIndex(l=>l.Draw==target);
        if(index>=0)Revise(()=>{row=index;column=3;graph.Layers[index].Draw=copy;});
    }

    void EnableDrops(FrameworkElement surface,Func<FxOutput> selected)
    {
        surface.AllowDrop=true;
        static string? Asset(IDataObject data)
        {
            var path=data.GetData(DataFormats.FileDrop) is string[] files?files.FirstOrDefault():
                data.GetDataPresent("CuiGuang.Asset") ? ArtAssetDrag.Path : data.GetData(DataFormats.UnicodeText) as string;
            return path!=null && FilePath.GetExtension(path).ToLowerInvariant() is
                ".cgcurve" or ".cgmat" or ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tif" or ".tiff"?path:null;
        }
        surface.PreviewDragOver+=(_,e)=>{
            if(Asset(e.Data)==null)return;
            e.Effects=DragDropEffects.Copy;e.Handled=true;
        };
        surface.PreviewDrop+=(_,e)=>{
            if(Asset(e.Data) is not {} path)return;
            e.Handled=true;
            if(FilePath.GetExtension(path).Equals(".cgcurve",StringComparison.OrdinalIgnoreCase))Guard(()=>ImportCurve(path));
            else Guard(()=>ImportOutput(selected(),path));
        };
    }

    FrameworkElement OutputAssets(FxOutput d)
    {
        var block=new StackPanel();
        EnableDrops(block,()=>d);
        var choose=Act("导入材质或贴图…",()=>Guard(()=>{
            var dialog=new OpenFileDialog{Filter=AssetFilter};
            if(dialog.ShowDialog()==true)ImportOutput(d,dialog.FileName);
        }),true);
        choose.ToolTip="也可将 .cgmat 或图片拖到预览区。贴图会内嵌在资源中，最长边 512 像素。";
        Put(block,choose);
        bool material=d.MaterialPath.Length!=0;
        if(d.Texture is {} texture)
        {
            var path=material?d.MaterialPath:d.TexturePath;
            var body=new DockPanel();
            var image=BitmapSource.Create(texture.Width,texture.Height,96,96,PixelFormats.Bgra32,null,texture.Bgra,texture.Width*4);
            DockItem(body,new Image{Source=image,Width=42,Height=42,Margin=new Thickness(4)});
            var name=Label($"{(path==""?"内嵌贴图":FilePath.GetFileName(path))}\n{texture.Width} × {texture.Height}",White,11);
            name.ToolTip=path;DockItem(body,name);Put(block,body);
            var actions=new WrapPanel();
            if(path.Length>0)Put(actions,Act("刷新",()=>Guard(()=>ImportOutput(d,AssetFile(path)))));
            if(material)Put(actions,Act("解除绑定",()=>Revise(()=>FxMaterialBinding.Unbind(d))));
            Put(actions,Act("清除贴图",()=>Revise(()=>{
                FxMaterialBinding.Unbind(d);d.TexturePath="";d.Texture=null;d.Columns=d.Rows=1;d.Fps=0;
            })));
            Put(block,actions);
        }
        if(d.MaterialResponse is {} r)
        {
            var text=Label($"寿命淡出 {r.Fade:P0}   速度增亮 {r.SpeedGlow:0.##}\n随机色 {r.ColorVariation:P0}   脉冲 {r.PulseHz:0.##} Hz",Dim,11);
            text.ToolTip="在源材质中调整粒子响应后点击刷新。";Put(block,text);
        }
        return block;
    }
}
