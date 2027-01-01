using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;
internal sealed record BrushPreset(string Name,int Channel,string Paint,float Size,float Opacity,float Value,float Metal,float Rough,float Relief,ModelTexture? Stamp);
internal sealed record UvSet(string Name,Vector2[] Coordinates);
internal sealed partial class ModelDocument
{
    public List<UvSet> UvSets {get;set;}=[];
    public List<BrushPreset> Brushes {get;set;}=[];
    internal void SwitchUV(int i)
    {
        var stored=UvSets[i];
        if(stored.Coordinates.Length!=Vertices.Count)throw new InvalidOperationException("拓扑已改变，请重新生成该 UV。");
        UvSets[i]=stored with{Coordinates=[..UV]};UV=[..stored.Coordinates];
    }
    internal void AssignTile(int[] selection,int tile)
    {
        if(tile is <1001 or >1999 || selection.Length==0)throw new InvalidOperationException("请先选择 UV 岛，瓦片范围为 1001 到 1999。");
        var origin=selection.Aggregate(Vector2.Zero,(p,i)=>p+UV[i])/selection.Length;
        var delta=new Vector2((tile-1001)%10-MathF.Floor(origin.X),(tile-1001)/10-MathF.Floor(origin.Y));
        foreach(int i in selection)UV[i]+=delta;
    }
    internal ModelTexture SurfaceMask(int slot,int kind)
    {
        const int size=512;
        var chart=RasterUv(size,slot);
        var bytes=new byte[size*size*4];
        var normals=Enumerable.Range(0,FaceCount).Select(FaceNormal).ToArray();
        var average=new Vector3[Vertices.Count];
        for(int i=0;i<Indices.Count;i++)average[Indices[i]]+=normals[i/3];
        float lo=Vertices.Min(p=>p.Y),span=Math.Max(.00001f,Vertices.Max(p=>p.Y)-lo);
        var random=new Random(190);
        for(int j=0;j<chart.Faces.Length;j++)
        {
            int f=chart.Faces[j];if(f<0)continue;
            var bary=chart.Params[j];var n=normals[f];float y=0,wear=0;
            for(int k=0;k<3;k++)
            {
                int id=Indices[f*3+k];float weight=k==0?1-bary.X-bary.Y:bary[k-1];
                y+=weight*(Vertices[id].Y-lo)/span;
                var sum=average[id];
                if(sum.LengthSquared()>.00001f)wear+=weight*(1-Vector3.Dot(n,Vector3.Normalize(sum)));
            }
            float grain=random.NextSingle();
            float value=kind switch{0=>Math.Max(0,n.Y)*(.6f+grain*.4f),1=>(1-y)*(.45f+grain*.55f),_=>(wear*2.8f+.1f)*grain};
            int p=4*j;bytes[p]=bytes[p+1]=bytes[p+2]=SurfacePaint.Unit(value);bytes[p+3]=255;
        }
        return ModelTexture.Encode(new(new[]{"朝上积尘","底部锈迹","棱角磨损"}[kind],size,size,bytes))!;
    }
}
internal sealed partial class ModelStudio
{
    int paintResolution=512;
    bool paintTiles;
    float brushMetal=.48f,brushRough=.35f,brushRelief=.5f;
    ModelTexture? paintStamp;
    string stampText="印记";
    SurfacePaint NewPaint(ModelMaterial m)=>SurfacePaint.Start(m) with{Resolution=paintResolution,Tiles=paintTiles};
    static ModelTexture TextBrush(string text)
    {
        if(string.IsNullOrWhiteSpace(text) || text.Length>32)throw new InvalidDataException("请输入 1 至 32 个文字。");
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen())
        {
            var label=new FormattedText(text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface("Microsoft YaHei"),
                Math.Min(360,460d/text.Length),System.Windows.Media.Brushes.White,1);
            dc.DrawText(label,new((512-label.Width)/2,(512-label.Height)/2));
        }
        var target=new RenderTargetBitmap(512,512,96,96,PixelFormats.Pbgra32);
        target.Render(visual);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(target));
        using var stream=new MemoryStream();encoder.Save(stream);
        return new(text,stream.ToArray());
    }
    void BrushPanel(SurfacePaint paint,ModelMaterial m)
    {
        if(paintChannel==5)
        {
            Range(actions,"金属",brushMetal,0,1,v=>brushMetal=(float)v);
            Range(actions,"粗糙",brushRough,0,1,v=>brushRough=(float)v);
        }
        if(paintChannel is 4 or 5)Range(actions,"浮雕",brushRelief,-2,2,v=>brushRelief=(float)v);
        Section(actions,"贴花与笔刷");
        var text=Field(stampText);text.TextChanged+=(_,_)=>stampText=text.Text;actions.Children.Add(text);
        Duo(actions,Wrap("文字章",()=>{paintStamp=TextBrush(stampText);paintChannel=0;RefreshPanel();}),
            Wrap("图片章…",()=>
            {
                var dlg=new OpenFileDialog{InitialDirectory=assets,Filter="贴花|*.png;*.jpeg;*.jpg"};
                if(dlg.ShowDialog(this)!=true)return;
                paintStamp=ModelTexture.Load(dlg.FileName);paintChannel=0;paintHex="#FFFFFF";RefreshPanel();
            }));
        if(paintStamp!=null)actions.Children.Add(Wrap("关闭  ·  "+paintStamp.Name,()=>{paintStamp=null;RefreshPanel();},true));
        void Load(BrushPreset b)
        {
            paintChannel=b.Channel;paintHex=b.Paint;paintSize=b.Size;paintAlpha=b.Opacity;paintValue=b.Value;
            brushMetal=b.Metal;brushRough=b.Rough;brushRelief=b.Relief;paintStamp=b.Stamp;RefreshPanel();
        }
        Duo(actions,Wrap("保存笔刷",()=>
        {
            if(model.Brushes.Count>=32)throw new InvalidOperationException("当前工程笔刷库已满。");
            Edit(()=>model.Brushes.Add(new(stampText,paintChannel,paintHex,paintSize,paintAlpha,paintValue,brushMetal,brushRough,brushRelief,paintStamp)),"已存入工程笔刷库。");
        }),Wrap("笔刷库 ▾",()=>
        {
            if(model.Brushes.Count==0){Tell("尚未保存笔刷。");return;}
            Pop(model.Brushes.Select(b=>(b.Name,(Action)(()=>Load(b)))).ToArray());
        }));
        Section(inspector,"绘制设置");
        var sizes=new[]{512,1024,2048,4096,8192};
        var combo=new ComboBox{ItemsSource=new[]{"512","1K","2K","4K","8K"},SelectedIndex=Array.IndexOf(sizes,paint.Resolution),Margin=new(2)};
        void Update(int size,bool tiles)
        {
            if(m.Paint==null){paintResolution=size;paintTiles=tiles;RefreshPanel();return;}
            SubmitPaint(paint with{Resolution=size,Tiles=tiles},m);
        }
        combo.SelectionChanged+=(_,_)=>Guard(()=>Update(sizes[combo.SelectedIndex],paint.Tiles));
        inspector.Children.Add(Docked(Text("合成分辨率",Soft).Margin(4,0),null,combo));
        if(paint.Resolution>=4096)inspector.Children.Add(Note("高分辨率合成会占用较多内存。建议定稿时升至 4K / 8K。"));
        if(view.BrushError!=null)inspector.Children.Add(Note("实时画笔不可用，松开提交。"+view.BrushError));
        inspector.Children.Add(Wrap("UDIM 分块绘制",()=>Update(paint.Resolution,!paint.Tiles),paint.Tiles));
        if(paint.Tiles)
        {
            inspector.Children.Add(Note("视口使用 1001，分块文件单独导出。先在 UV 页分配瓦片编号。"));
            inspector.Children.Add(Wrap("导出已绘制瓦片…",()=>
            {
                var dlg=new OpenFolderDialog{InitialDirectory=assets};
                if(dlg.ShowDialog(this)!=true)return;
                var tiles=paint.Layers.SelectMany(l=>l.Dabs).Select(d=>SurfacePaint.Tile(d.UV)).Distinct().ToArray();
                if(tiles.Length==0)throw new InvalidOperationException("尚无笔触。");
                var folder=Path.Combine(dlg.FolderName,"UDIM-"+Guid.NewGuid().ToString("N")[..8]);
                _=BlockUi("正在分块合成…",async ()=>
                {
                    await Task.Run(()=>
                    {
                        Directory.CreateDirectory(folder);
                        foreach(int id in tiles)
                        {
                            var output=paint.Render(m,id);
                            void Write(ModelTexture? tex,string name)
                            {
                                if(tex!=null)File.WriteAllBytes(Path.Combine(folder,$"{name}.{id}.png"),tex.Data);
                            }
                            Write(output.Albedo,"BaseColor");Write(output.Normal,"Normal");Write(output.MetallicRoughness,"MetallicRoughness");
                        }
                    });
                    Tell($"已导出 {tiles.Length} 个瓦片至 {folder}");
                });
            }));
        }
    }
    void MaskPanel(SurfaceLayer layer,Action<SurfaceLayer> update)
    {
        void Mask(int k)=>update(layer with{Mask=model.SurfaceMask(activeSlot,k)});
        inspector.Children.Add(Wrap((layer.Mask?.Name??"智能遮罩")+" ▾",()=>Pop(("朝上积尘",()=>Mask(0)),("底部锈迹",()=>Mask(1)),
            ("棱角磨损",()=>Mask(2)),("取消智能遮罩",()=>update(layer with{Mask=null})))));
    }
    void UvSetPanel()
    {
        Section(inspector,"UV 通道与 UDIM");
        inspector.Children.Add(Wrap("保存当前坐标副本",()=>Edit(()=>
        {
            if(model.UvSets.Count>=7)throw new InvalidOperationException("至多 8 套 UV。");
            model.UvSets.Add(new("UV "+(model.UvSets.Count+2),[..model.UV]));
        },"已保存 UV 通道。")));
        for(int i=0;i<model.UvSets.Count;i++)
        {
            int k=i;
            Duo(inspector,Wrap("交换 "+model.UvSets[k].Name,()=>Edit(()=>model.SwitchUV(k),"已切换活动 UV。")),
                Wrap("移除",()=>Edit(()=>model.UvSets.RemoveAt(k),"已移除 UV 副本。")));
        }
        var tile=Integer(inspector,"瓦片号",1001,"uv.tile");
        inspector.Children.Add(Wrap("移动选区至瓦片",()=>Edit(()=>model.AssignTile(SelectedVertices(),tile()),"已设置 UDIM 瓦片。")));
        inspector.Children.Add(Note("工程保存全部通道，普通导出使用当前通道。拓扑变化后需要重建失效的副本。"));
    }
}
