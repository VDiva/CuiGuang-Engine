using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelDocument
{
    public Vector2 PickUv(int face,Vector3 point)
    {
        int a=Indices[3*face],b=Indices[3*face+1],c=Indices[3*face+2];
        var u=Vertices[b]-Vertices[a];var v=Vertices[c]-Vertices[a];var p=point-Vertices[a];
        var n=Vector3.Cross(u,v);float d=n.LengthSquared();
        if(d<1e-18f)throw new InvalidOperationException("退化面无法绘制。");
        return UV[a]+(UV[b]-UV[a])*(Vector3.Dot(Vector3.Cross(p,v),n)/d)
            +(UV[c]-UV[a])*(Vector3.Dot(Vector3.Cross(u,p),n)/d);
    }
}
internal sealed partial class ModelStudio
{
    bool painting;
    int paintLayer,paintChannel;
    float paintAlpha=.8f,paintSize=16,paintValue=.7f;
    string paintHex="#E67743";
    readonly List<PaintDab> pendingDabs=[];
    void PaintHit(Point point)
    {
        if(paintStamp!=null && pendingDabs.Count>0)return;
        if(view.Pick(point) is not {} hit || model.FaceMaterials[hit.Face]!=activeSlot)return;
        var uv=view.MaterialUV(CurrentMaterial,model.PickUv(hit.Face,hit.Position),hit.Position);
        if(!Vector2IsFinite(uv))return;
        var c=ModelMaterial.ParseColor(paintHex);var rgb=Color.FromScRgb(1,c.X,c.Y,c.Z);
        if((CurrentMaterial.Paint?.Tiles??paintTiles) && (uv.X<0 || uv.X>=10 || uv.Y<0 || uv.Y>=100))throw new InvalidDataException("UDIM 坐标越界。");
        var dab=new PaintDab(uv,paintSize/SurfacePaint.Size,paintAlpha,paintChannel,
            new Vector3(rgb.R,rgb.G,rgb.B)/255,Keyboard.Modifiers.HasFlag(ModifierKeys.Control)?0:paintValue,brushMetal,brushRough,brushRelief,paintStamp);
        if(pendingDabs.Count>0)
        {
            var prev=pendingDabs[^1];
            float d=Vector2.Distance(prev.UV,uv);
            if(d<dab.Radius*.1f)return;
            if(d<.15f)
            {
                int n=Math.Min(40,(int)(d/(dab.Radius*.4f)));
                for(int i=1;i<n;i++)pendingDabs.Add(dab with{UV=Vector2.Lerp(prev.UV,uv,(float)i/n)});
            }
        }
        pendingDabs.Add(dab);moved=true;
        view.PreviewStroke(activeSlot,CurrentMaterial,pendingDabs,paintLayer);
        if(pendingDabs.Count>=12000)throw new InvalidOperationException("单笔过长，请分段绘制。");
        static bool Vector2IsFinite(Vector2 uv)=>float.IsFinite(uv.LengthSquared());
    }
    void SubmitPaint(SurfacePaint paint,ModelMaterial original)
    {
        if(paint.Resolution<=1024){ChangeMaterial(paint.Render(original));return;}
        _=BlockUi($"正在合成 {paint.Resolution}² 贴图…",async ()=>
        {
            try
            {
                var next=await Task.Run(()=>paint.Render(original));
                ChangeMaterial(next);
            }
            finally {view.RefreshMaterials();}
        });
    }
    void CommitPaint()
    {
        var m=CurrentMaterial;var paint=m.Paint??NewPaint(m).Add();
        paintLayer=Math.Min(paint.Layers.Length-1,paintLayer);
        var layer=paint.Layers[paintLayer];
        if(!layer.Visible)throw new InvalidOperationException("请先显示当前图层。");
        if(layer.Dabs.Length+pendingDabs.Count>60000)throw new InvalidOperationException("笔触过多，请合并或新建图层。");
        var all=layer.Dabs.Concat(pendingDabs).OrderByDescending(d=>d.Channel==3).ToArray();
        SubmitPaint(paint.Change(paintLayer,layer with{Dabs=all}),m);
        pendingDabs.Clear();
    }
    void PaintPanel()
    {
        Section(actions,"材质绘制");
        var m=CurrentMaterial;
        var paint=m.Paint??NewPaint(m);
        void Apply(SurfacePaint p)=>SubmitPaint(p,m);
        var channels=new ComboBox{ItemsSource=new[]{"基础色","金属度","粗糙度","图层遮罩","法线","多通道 · PBR"},SelectedIndex=paintChannel,Margin=new(2)};
        channels.SelectionChanged+=(_,_)=>{paintChannel=channels.SelectedIndex;RefreshPanel();};
        actions.Children.Add(channels);
        if(paintChannel is 0 or 5)
        {
            var field=Field(paintHex);field.TextChanged+=(_,_)=>paintHex=field.Text;
            actions.Children.Add(field);
            var swatches=new System.Windows.Controls.Primitives.UniformGrid{Columns=5};
            foreach(string hex in new[]{"#E67743","#73AEDB","#ECC469","#F0F1ED","#222430"})
            {
                var b=Wrap("",()=>field.Text=hex);b.Background=B(hex);swatches.Children.Add(b);
            }
            actions.Children.Add(swatches);
        }
        else if(paintChannel!=4) Range(actions,paintChannel==3?"遮挡强度":"通道值",paintValue,0,1,x=>paintValue=(float)x);
        Range(actions,"半径 · 512 基准",paintSize,1,80,x=>paintSize=(float)x);
        Range(actions,"不透明度",paintAlpha,.01,1,x=>paintAlpha=(float)x);
        actions.Children.Add(Note("拖动实时预览，松开合成完整图层。遮罩保护此层下方的颜色，Ctrl 可擦除遮罩。"));
        BrushPanel(paint,m);
        Section(inspector,$"绘制图层  ·  {paint.Resolution} × {paint.Resolution}");
        paintLayer=Math.Clamp(paintLayer,0,Math.Max(0,paint.Layers.Length-1));
        Duo(inspector,Wrap("＋ 新建图层",()=>{paintLayer=paint.Layers.Length;Apply(paint.Add());}),
            Wrap("合并图层",()=>ChangeMaterial(m with{Paint=null})));
        if(paint.Layers.Length!=0)
        {
            var layer=paint.Layers[paintLayer];
            var list=new ListBox{MaxHeight=112,ItemsSource=paint.Layers.Select(l=>(l.Visible?"◉   ":"○   ")+l.Name+"   "+l.Dabs.Length+" 点").ToArray(),SelectedIndex=paintLayer};
            list.SelectionChanged+=(_,_)=>{if(list.SelectedIndex>=0){paintLayer=list.SelectedIndex;RefreshPanel();}};
            inspector.Children.Add(list);
            void Update(SurfaceLayer next)=>Apply(paint.Change(paintLayer,next));
            MaskPanel(layer,Update);
            Duo(inspector,Wrap(layer.Visible?"隐藏":"显示",()=>Update(layer with{Visible=!layer.Visible})),
                Wrap("删除层",()=>Apply(paint with{Layers=paint.Layers.Where((_,i)=>i!=paintLayer).ToArray()})));
            var modes=new ComboBox{Margin=new(2),ItemsSource=new[]{"正常","正片叠底","叠加亮度"},SelectedIndex=layer.Blend};
            modes.SelectionChanged+=(_,_)=>Guard(()=>Update(layer with{Blend=modes.SelectedIndex}));
            inspector.Children.Add(modes);
            var amount=Field(layer.Opacity.ToString("0.00"));
            inspector.Children.Add(Docked(null,Wrap("应用透明度",()=>
            {
                if(!float.TryParse(amount.Text,out float n)||!(n>=0&&n<=1))throw new InvalidDataException("透明度范围 0 至 1。");
                Update(layer with{Opacity=n});
            }),amount));
            inspector.Children.Add(Wrap("清除本层遮罩",()=>Update(layer with{Dabs=layer.Dabs.Where(d=>d.Channel!=3).ToArray()})));
        }
        else inspector.Children.Add(Note("第一笔将自动新建图层。UV 重叠处会同步着色。保存工程保留分层，导出时使用合成贴图。"));
        BakePanel();
    }
}
