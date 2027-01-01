using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows.Controls;
using Microsoft.Win32;
using SharpGLTF.Schema2;
using SharpGLTF.Memory;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

// A set of expressions is authored against one immutable neutral mesh.
// Only positions may differ. Splitting/welding/reordering topology is rejected.
internal sealed partial class ModelExpressions(ModelDocument basis)
{
    readonly Vector3[] neutral=basis.Vertices.ToArray();
    readonly int[] indices=basis.Indices.ToArray();
    readonly List<(string Name,Vector3[] Offsets,float Duration)> shapes=[];
    public int Count=>shapes.Count;
    public IEnumerable<string> Names=>shapes.Select(x=>x.Name);
    public void Verify(ModelDocument doc)
    {
        if(doc.Vertices.Count!=neutral.Length || !CollectionsMarshal.AsSpan(doc.Indices).SequenceEqual(indices))
            throw new InvalidOperationException("网格拓扑已改变。撤销拓扑操作，或重新记录表情基准。");
    }
    public void Store(ModelDocument doc,string name,float duration)
    {
        Verify(doc);
        if(string.IsNullOrWhiteSpace(name) || name.Length>80 || Names.Contains(name,StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("请输入唯一的形态键名称。");
        if(shapes.Count>=64 || (long)(shapes.Count+1)*neutral.Length>6_000_000)
            throw new InvalidOperationException("当前目标数量或顶点数据过大，请分批导出。");
        if(!float.IsFinite(duration) || duration is <.05f or >30)throw new InvalidOperationException("时长应在 0.05 至 30 秒之间。");
        var diff=doc.Vertices.Select((p,i)=>p-neutral[i]).ToArray();
        if(diff.All(p=>p==Vector3.Zero))throw new InvalidOperationException("请先拖动顶点或使用雕刻笔刷制作表情。");
        shapes.Add((name,diff,duration));
    }
    public void Show(ModelDocument doc,int index,float intensity=1)
    {
        Verify(doc);
        for(int i=0;i<neutral.Length;i++)doc.Vertices[i]=neutral[i]+(index<0?Vector3.Zero:shapes[index].Offsets[i]*intensity);
    }
    public byte[] Export(ModelDocument source)
    {
        if(shapes.Count==0)throw new InvalidOperationException("请先记录至少一个表情。");
        var doc=source.Clone();Show(doc,-1);doc.Validate();
        var glb=ModelFiles.BuildGlb(doc);
        var node=glb.LogicalNodes.Single(n=>n.Mesh!=null);
        var mesh=node.Mesh;
        var extras=mesh.Extras as JsonObject??new JsonObject();
        extras["targetNames"]=new JsonArray(Names.Select(n=>(JsonNode?)JsonValue.Create(n)).ToArray());
        mesh.Extras=extras;
        var groups=Enumerable.Range(0,doc.FaceCount).GroupBy(f=>doc.FaceMaterials[f]).OrderBy(g=>g.Key).ToArray();
        for(int p=0;p<groups.Length;p++)
        {
            var prim=mesh.Primitives[p];
            var ids=groups.Length==1?Enumerable.Range(0,neutral.Length).ToArray():
                groups[p].SelectMany(f=>new[]{indices[f*3],indices[f*3+1],indices[f*3+2]}).Distinct().ToArray();
            for(int i=0;i<shapes.Count;i++)
            {
                var delta=ids.Select(id=>shapes[i].Offsets[id]).ToArray();
                var data=glb.CreateAccessor();
                data.SetVertexData(glb.UseBufferView(new ArraySegment<byte>(MemoryMarshal.AsBytes(delta.AsSpan()).ToArray())),
                    0,ids.Length,new AttributeFormat(DimensionType.VEC3,EncodingType.FLOAT));
                prim.SetMorphTargetAccessors(i,new Dictionary<string,Accessor>{{"POSITION",data}});
            }
        }
        mesh.SetMorphWeights(new float[shapes.Count]);
        WriteExpressionTracks(doc, glb, node);
        for(int i=0;i<shapes.Count;i++)
        {
            var (name,_,duration)=shapes[i];
            var values=new float[shapes.Count];values[i]=1;
            var keys=new Dictionary<float,float[]>{[0]=new float[shapes.Count],[duration*.5f]=values,[duration]=new float[shapes.Count]};
            var clip=glb.CreateAnimation("表情 · "+name);
            clip.CreateMorphChannel(node,keys,shapes.Count,true);
        }
        var bytes=glb.WriteGLB().ToArray();
        if(bytes.Length>128L<<20)throw new InvalidOperationException("表情模型超过 128 MiB，请减少形态键。");
        ModelRoot.ParseGLB(new ArraySegment<byte>(bytes));return bytes;
    }
}

internal sealed partial class ModelStudio
{
    ModelExpressions? expressions;
    bool expressionDraft;
    string shapeName="眨眼";
    void ExpressionPanel()
    {
        Section(inspector,"表情与口型  ·  BlendShape");
        inspector.Children.Add(Note("记录中性表情，移动顶点或雕刻眼睑、嘴唇，再添加为形态键。制作期间保持顶点数和面顺序不变。"));
        inspector.Children.Add(Wrap(expressions==null?"记录中性表情":"重新记录基准并清空形态键",()=>
        {
            if(model.FaceCount==0)throw new InvalidOperationException("请先添加模型。");
            if(expressionDraft && !DiscardExpressions())return;
            Edit(()=>{ expressions=new(model);expressionDraft=false; },"已记录中性表情。");
        }));
        if(expressions is not {} set)return;
        var name=Field(shapeName);
        name.TextChanged+=(_,_)=>shapeName=name.Text;
        inspector.Children.Add(name);
        Duo(inspector,Wrap("眨眼",()=>{name.Text="眨眼";inputs["shape.time"]="0.24";RefreshPanel();}),
            Wrap("口型 A",()=>{name.Text="口型 A";inputs["shape.time"]="0.4";RefreshPanel();}));
        var seconds=Numeric(inspector,"时长 (秒)",.24f,"shape.time");
        inspector.Children.Add(Wrap("添加形态键并恢复中性",()=>
        {
            Edit(()=>{set.Store(model,name.Text.Trim(),seconds());expressionDraft=true;set.Show(model,-1);},"已记录形态键。请通过表情页另存含表情 GLB。");
        }));
        if(set.Count==0)return;
        Section(inspector,$"形态键   ·   {set.Count}");
        var list=new ListBox{MaxHeight=155,Margin=new(2),ItemsSource=set.Names.ToList(),SelectedIndex=set.Count-1};
        inspector.Children.Add(list);
        var value=Numeric(inspector,"强度",1,"shape.value");
        Duo(inspector,Wrap("恢复中性",()=>Edit(()=>set.Show(model,-1),"已恢复中性姿态。")),
            Wrap("应用形态",()=>Edit(()=>set.Show(model,list.SelectedIndex,Math.Clamp(value(),-1,1)),"已应用表情强度。")));
        inspector.Children.Add(Wrap("另存含表情的 GLB…",()=>
        {
            var dialog=new SaveFileDialog{InitialDirectory=assets,FileName=stem+"_表情.glb",Filter="GLB|*.glb",OverwritePrompt=false};
            if(dialog.ShowDialog(this)!=true)return;
            _=BlockUi("正在生成形态键和表情动作…",async ()=>
            {
                var bytes=await Task.Run(()=>set.Export(model));
                using(var output=new FileStream(dialog.FileName,FileMode.CreateNew,FileAccess.Write))
                    await output.WriteAsync(bytes);
                expressionDraft=false;
                Tell("已保存形态键及独立表情动作。双击新 GLB 可切换预览。");
            });
        },true));
        inspector.Children.Add(Note("表情另存会保留原骨骼动作，并为每个形态键生成一次往返动作。保存工程可继续编辑所有表情。"));
    }
    bool DiscardExpressions()=>!checking && System.Windows.MessageBox.Show(this,"尚有未导出的形态键，确定放弃这些表情？",
        "表情草稿",System.Windows.MessageBoxButton.YesNo,System.Windows.MessageBoxImage.Warning,
        System.Windows.MessageBoxResult.No)==System.Windows.MessageBoxResult.Yes;
}
