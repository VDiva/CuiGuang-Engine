using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    bool libraryOpen,keepDye,finishOpen;
    int surfaceGroup;

    // The integration check renders this atlas with the actual engine and UVs
    // from the sample project. Opening the library does not bake twenty maps.
    static readonly Lazy<BitmapSource> swatches=new(()=>
    {
        using var file=typeof(ModelStudio).Assembly.GetManifestResourceStream("Modeling.SurfaceSamples.png")
            ??throw new InvalidDataException("缺少材质库预览。");
        var bitmap=BitmapFrame.Create(file,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
        bitmap.Freeze();
        return bitmap;
    });

    void SurfaceLibraryPanel()
    {
        var all=ModelSurfaceLibrary.All;
        string[] groups=["全部材质",..all.Select(p=>p.Group).Distinct()];
        var group=new ComboBox { ItemsSource=groups,SelectedIndex=surfaceGroup,Margin=new(2,6,2,4),Height=28 };
        group.SelectionChanged+=(_,_)=>{
            if(group.SelectedIndex<0)return;
            surfaceGroup=group.SelectedIndex;
            RefreshPanel();leftScroll.ScrollToTop();
        };
        actions.Children.Add(group);
        Duo(actions,Wrap("面",()=>ChooseSelection(),!view.PartMode),
            Wrap("部件",()=>ChooseSelection(parts:true),view.PartMode));
        var keep=new CheckBox { Content="保留原色",IsChecked=keepDye,Foreground=B(Soft),Margin=new(5,7,0,5) };
        keep.Click+=(_,_)=>keepDye=keep.IsChecked==true;
        actions.Children.Add(keep);
        actions.Children.Add(Note("单击替换当前槽。拖到模型上可为面或部件新建材质。"));
        if(CurrentMaterial.Engine?.Graphs.Count>0 || CurrentMaterial.Source!=null)
            actions.Children.Add(Note("替换会移除本地材质图和源关联，可撤销。"));
        var grid=new UniformGrid { Columns=2 };
        var atlas=swatches.Value;
        int size=atlas.PixelWidth/ModelSurfaceLibrary.Columns;
        for(int i=0;i<all.Length;i++)
        {
            var preset=all[i];
            if(surfaceGroup>0 && preset.Group!=groups[surfaceGroup])continue;
            var icon=new CroppedBitmap(atlas,new Int32Rect(i%ModelSurfaceLibrary.Columns*size,
                i/ModelSurfaceLibrary.Columns*size,size,size));
            var image=new Image { Source=icon,Height=55,Width=55 };
            RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
            var title=Text(preset.Name,Fg,12);
            title.HorizontalAlignment=HorizontalAlignment.Center;
            var button=Wrap("",()=>_=SetPreset(preset));
            button.Height=84;
            button.Padding=new(1);
            button.Content=new StackPanel { Children={image,title} };
            button.ToolTip=$"{preset.Name} · {preset.Group}　单击替换材质，拖放新建槽";
            Point? start=null;
            button.PreviewMouseLeftButtonDown+=(_,e)=>start=e.GetPosition(button);
            button.PreviewMouseMove+=(_,e)=>
            {
                if(e.LeftButton!=MouseButtonState.Pressed || start is not {} p || (e.GetPosition(button)-p).Length<6)return;
                start=null;button.ReleaseMouseCapture();
                DragDrop.DoDragDrop(button,new DataObject("CuiGuang.SurfacePreset",preset.Id.ToString()),DragDropEffects.Copy);
            };
            grid.Children.Add(button);
        }
        actions.Children.Add(grid);
    }

    Task SetPreset(ModelSurfaceLibrary.Preset preset)
    {
        var target=CurrentMaterial;
        bool retain=keepDye;
        return BlockUi("正在生成 "+preset.Name+"…",async ()=>
        {
            var material=await Task.Run(()=>ModelSurfaceLibrary.Apply(preset,target,retain));
            ChangeMaterial(material);
            Tell($"已为「{target.Name}」应用{preset.Name}。Ctrl+Z 可撤销。");
        });
    }

    void SurfaceControls(ModelMaterial m)
    {
        // Keep the graph and paint compositor authoritative for their own
        // inputs. A scalar multiplier over a baked layer would be lost on repaint.
        if(m.Paint==null && m.Engine?.Graphs.Count is not >0)
        {
            var dye=Wrap("",()=>PickMaterialColor("#"+ModelMaterial.Hex(m.BaseColor)[3..],
                value=>m with { BaseColor=ModelMaterial.ParseColor(value) with { W=m.BaseColor.W } }));
            dye.Content=Row(Chip(m.BaseColor,15),Text("底色  #"+ModelMaterial.Hex(m.BaseColor)[3..],Fg,12).Margin(8,0));
            dye.ToolTip="修改底色";
            inspector.Children.Add(dye);
            MaterialSlider("金属度",m.Metallic,x=>m with { Metallic=x });
            MaterialSlider("粗糙度",m.Roughness,x=>m with { Roughness=x });
            MaterialSlider("自发光",m.Emission,x=>m with { Emission=x },16);
        }
        else inspector.Children.Add(Note(m.Paint!=null?"请在绘制图层里编辑颜色、金属度和粗糙度。":"请在材质编辑器中调整材质图输入。"));
        if(m.Normal!=null) MaterialSlider("法线强度",m.NormalScale,m.WithNormalScale,3);
        var details=new StackPanel();
        var tools=new Expander { Header="表面效果与平铺",IsExpanded=finishOpen,
            Foreground=B(Soft),Content=details,Margin=new(4,5,4,4) };
        tools.Expanded+=(_,_)=>{finishOpen=true;tools.BringIntoView();};
        tools.Collapsed+=(_,_)=>finishOpen=false;
        inspector.Children.Add(tools);
        if(m.Textures().Any())
        {
            var uv=m.Engine?.Slots[0].Tiling??Vector2.One;
            MaterialSlider("横向平铺",uv.X,x=>m.WithTiling(uv with { X=x }),16,.05f,details);
            MaterialSlider("纵向平铺",uv.Y,y=>m.WithTiling(uv with { Y=y }),16,.05f,details);
            details.Children.Add(Wrap("恢复 1 × 1",()=>ChangeMaterial(m.WithTiling(Vector2.One))));
        }
        var f=m.Finish;
        void FinishSlider(string label,float value,Func<float,Core.MaterialFinish> change,float min=0,float max=1)=>
            MaterialSlider(label,value,x=>m.WithFinish(change(x)),max,min,details);
        FinishSlider("清漆",f.ClearCoat,x=>f with { ClearCoat=x });
        FinishSlider("漆面粗糙",f.CoatRoughness,x=>f with { CoatRoughness=x },.06f);
        FinishSlider("各向异性",f.Anisotropy,x=>f with { Anisotropy=x },-.95f,.95f);
        details.Children.Add(Note("漆面粗糙度和各向异性随清漆生效。"));
        FinishSlider("布面光泽",f.Sheen,x=>f with { Sheen=x });
        FinishSlider("次表面散射",f.Subsurface,x=>f with { Subsurface=x });
        FinishSlider("湿润",f.Wetness,x=>f with { Wetness=x });
        FinishSlider("积雪",f.Snow,x=>f with { Snow=x });
    }
}
