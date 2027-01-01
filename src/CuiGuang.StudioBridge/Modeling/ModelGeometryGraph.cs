using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

// Inputs always precede outputs. Each branch samples its own copy of the
// path, so changing one generator cannot shift its siblings.
internal sealed record GeoNode(string Kind,int From,int Count,float Width,float Height,float Bend=0,float Offset=0,bool Enabled=true,int Seed=7,float Length=0)
{
    internal static readonly string[] Types=["曲线","偏移","道路","标线","护栏","路灯","桥梁","楼房","围墙","楼梯","树木","岩石","管道","碰撞体"];
    internal static GeoNode[] Preset(string name,int count=8,float width=4,float height=2,float bend=0,float length=0)
    {
        var input=new GeoNode("曲线",-1,count,width,height,bend,Length:length>0?length:count*2);
        GeoNode Branch(string kind)=>input with{Kind=kind,From=0};
        if(name is "道路" or "桥梁")return [input,Branch(name),Branch("标线"),Branch("护栏"),Branch("路灯"),Branch("碰撞体")];
        return [input,Branch(name)];
    }
    internal static void Check(GeoNode[] nodes)
    {
        if(nodes.Length>64)throw new InvalidDataException("最多 64 个几何节点。");
        for(int i=0;i<nodes.Length;i++)
        {
            var n=nodes[i];
            if(!Types.Contains(n.Kind) || n.Count is <1 or >128 || n.Width is <.05f or >100 || n.Height is <.05f or >100 ||
                n.Length is <0 or >500 || !float.IsFinite(n.Width+n.Height+n.Bend+n.Offset+n.Length) || Math.Abs(n.Bend)>500 || Math.Abs(n.Offset)>500 ||
                (n.Kind=="曲线"?n.From!=-1:n.From<0 || n.From>=i || nodes[n.From].Kind is not ("曲线" or "偏移")))
                throw new InvalidDataException($"节点 {i+1} 的路径、尺寸或数量无效。数量 1 至 128，尺寸 0.05 至 100。");
        }
    }

    internal static ModelDocument Generate(GeoNode[] nodes,bool collider=false)
    {
        Check(nodes);
        var result=new ModelDocument{Graph=nodes};
        var paths=new Dictionary<int,Func<float,Vector3>>();
        var slots=new Dictionary<string,int>();
        int Slot(string name,string hex)
        {
            if(slots.TryGetValue(name,out int id))return id;
            id=slots.Count;slots[name]=id;
            var m=new ModelMaterial(name,ModelMaterial.ParseColor(hex),Emission:name=="灯罩"?2:0);
            if(id==0)result.Materials[0]=m;else result.Materials.Add(m);
            return id;
        }
        void Box(Vector3 center,Vector3 size,float yaw,int slot)
        {
            int v=result.Vertices.Count;int face=result.AddPrimitive("cube",center);
            var q=Quaternion.CreateFromAxisAngle(Vector3.UnitY,yaw);
            for(int j=v;j<result.Vertices.Count;j++)result.Vertices[j]=center+Vector3.Transform((result.Vertices[j]-center)*size*.5f,q);
            for(int f=face;f<result.FaceCount;f++)result.FaceMaterials[f]=slot;
        }
        for(int i=0;i<nodes.Length;i++)
        {
            var n=nodes[i];if(!n.Enabled)continue;
            if(n.Kind=="曲线")
            {
                paths[i]=t=>new(n.Offset+4*t*(1-t)*n.Bend,0,(t-.5f)*(n.Length>0?n.Length:n.Count*2));
                continue;
            }
            if(!paths.TryGetValue(n.From,out var path))continue;
            Vector3 Axis(float t)=>Vector3.Normalize(path(t+.001f)-path(t-.001f));
            Vector3 Right(float t)=>Vector3.Cross(Vector3.UnitY,Axis(t));
            Vector3 At(float t)=>path(t)+Right(t)*n.Offset;
            if(n.Kind=="偏移"){paths[i]=t=>At(t)+Vector3.UnitY*n.Height;continue;}
            if(collider!=(n.Kind=="碰撞体"))continue;
            var rng=new Random(n.Seed);
            float w=n.Width,h=n.Height;
            if(n.Kind=="管道")
            {
                result.AddTube(Enumerable.Range(0,n.Count+1).Select(k=>At((float)k/n.Count)+Vector3.UnitY*h).ToArray(),w*.08f,12,slot:Slot("管道","#899CAA"));
                continue;
            }
            for(int j=0;j<n.Count;j++)
            {
                float t=(j+.5f)/n.Count;
                var a=At((float)j/n.Count);var b=At((j+1f)/n.Count);
                var dir=b-a;float depth=dir.Length();if(depth<.0001f)throw new InvalidDataException("曲线路径重叠，请减小偏移。");
                float angle=MathF.Atan2(dir.X,dir.Z);var r=Right(t);var mid=(a+b)*.5f;
                Vector3 P(float x,float y)=>mid+r*x+Vector3.UnitY*y;
                void Block(float x,float y,float sx,float sy,float sz,string mat,string color)=>Box(P(x,y),new(sx,sy,sz),angle,Slot(mat,color));
                switch(n.Kind)
                {
                    case "道路":case "桥梁":case "碰撞体":
                        // Use the same endpoint frames between consecutive slabs.
                        int start=result.Vertices.Count;
                        Block(0,-.1f,w,.2f,depth,"路面","#495461");
                        for(int v=start;v<result.Vertices.Count;v++)
                        {
                            var local=result.Vertices[v]-mid;
                            bool end=Vector3.Dot(local,dir)>0;
                            var edge=Right((j+(end?1f:0))/n.Count);
                            result.Vertices[v]=(end?b:a)+edge*MathF.CopySign(w*.5f,Vector3.Dot(local,r))+Vector3.UnitY*local.Y;
                        }
                        if(n.Kind=="桥梁" && j%3==0)Block(0,-h*.5f-.2f,w*.55f,h,.45f,"桥墩","#9A9FA1");
                        break;
                    case "标线":
                        Block(0,.009f,.09f,.018f,depth*.58f,"标线","#F4D883");break;
                    case "护栏":
                        foreach(int side in new[]{-1,1})
                        {
                            float x=side*(w*.5f-.05f);
                            var left=a+Right((float)j/n.Count)*x;
                            var right=b+Right((j+1f)/n.Count)*x;
                            int slot=Slot("护栏","#AAB7C1");
                            var post=new Vector3(.085f,.8f,.085f);
                            Box(left+Vector3.UnitY*.4f,post,angle,slot);
                            if(j==n.Count-1)Box(right+Vector3.UnitY*.4f,post,angle,slot);
                            var rail=right-left;
                            Box((left+right)*.5f+Vector3.UnitY*.77f,new(.1f,.14f,rail.Length()+.015f),MathF.Atan2(rail.X,rail.Z),slot);
                        }
                        break;
                    case "路灯":
                        if(j%3!=0)break;
                        float pole=(j%2==0?1:-1)*Math.Max(0,w*.5f-.2f);
                        Block(pole,.055f,.17f,.11f,.17f,"灯杆","#465565");
                        Block(pole,h*.5f,.09f,h,.09f,"灯杆","#465565");
                        Block(pole*.88f,h,Math.Max(.4f,w*.16f),.1f,.2f,"灯罩","#FFE3A5");break;
                    case "楼房":
                        float top=h*(1+rng.NextSingle()*.6f);
                        Block(0,top/2,w,top,depth*.9f,"墙体","#B7ADA1");
                        for(float y=.6f;y<top-.15f;y+=1.2f)
                            foreach(int side in new[]{-1,1})Block(side*w*.5f,y,.03f,.52f,depth*.54f,"窗玻璃","#517A90");
                        Block(0,top+.06f,w+.16f,.12f,depth*.96f,"屋顶","#53606A");break;
                    case "围墙":
                        Block(0,h*.5f,w*.1f,h,depth,"砖墙","#B28670");
                        Block(0,h,w*.13f,.1f,depth,"顶盖","#767574");break;
                    case "楼梯":
                        float level=h*(j+1)/n.Count;
                        Block(0,level*.5f,w,level,depth,"石阶","#9FADB3");break;
                    case "树木":
                        var pos=P((rng.NextSingle()-.5f)*w,0);float size=h*(.7f+rng.NextSingle()*.45f);
                        result.AddRoundCylinder(pos+Vector3.UnitY*size*.32f,size*.055f,size*.64f,sides:8,slot:Slot("树干","#77563E"));
                        result.AddRoundCylinder(pos+Vector3.UnitY*size*.76f,size*.28f,size*.65f,size*.13f,8,2,Slot("树冠","#497E5C"));break;
                    case "岩石":
                        float scale=.25f+rng.NextSingle()*.45f;
                        int begin=result.Vertices.Count;
                        result.AddRoundedBox(P(0,h*scale*.36f),new(w*scale,h*scale,depth*.8f),Math.Min(Math.Min(w,h)*scale,depth*.8f)*.32f,2,Slot("岩石","#85847D"));
                        for(int k=begin;k<result.Vertices.Count;k++)result.Vertices[k]=mid+(result.Vertices[k]-mid)*(.94f+.12f*rng.NextSingle());
                        break;
                }
            }
        }
        if(result.FaceCount==0)throw new InvalidOperationException(collider?"请添加并启用碰撞体节点。":"请启用路径及至少一个生成器。");
        result.Validate();return result;
    }
}
internal sealed partial class ModelDocument
{
    public GeoNode[] Graph {get;set;}=[];
}
internal sealed partial class ModelStudio
{
    int geoIndex;
    void GeometryPanel()
    {
        Section(inspector,"几何节点   /   路径 → 生成器");
        var graph=model.Graph;
        void Set(GeoNode[] nodes,int index)
        {
            GeoNode.Check(nodes);
            Edit(()=>{model.Graph=nodes;geoIndex=index;},"节点已更新。生成前保留原网格。");
        }
        inspector.Children.Add(Wrap("载入预设 ▾",()=>Pop(GeoNode.Types.Where(k=>k is not ("曲线" or "偏移" or "碰撞体"))
            .Select(k=>(k,(Action)(()=>Set(GeoNode.Preset(k),1)))).ToArray())));
        if(graph.Length==0){inspector.Children.Add(Note("选一个预设开始。路径可以连接多种生成器，节点参数随工程保存。"));return;}
        geoIndex=Math.Clamp(geoIndex,0,graph.Length-1);
        var n=graph[geoIndex];
        for(int i=0;i<graph.Length;i++)
        {
            int index=i;var node=graph[i];
            string from=node.From<0?"起点":$"#{node.From+1}  →";
            inspector.Children.Add(Wrap($"{from}   #{i+1} {node.Kind}   {(node.Enabled?"●":"○")}",()=>{geoIndex=index;RefreshPanel();},geoIndex==index));
        }
        Duo(inspector,Wrap("＋ 接入 ▾",()=>Pop(GeoNode.Types.Select(k=>(k,(Action)(()=>
        {
            int source=k=="曲线"?-1:n.Kind is "曲线" or "偏移"?geoIndex:n.From;
            Set([..graph,n with{From=source,Kind=k,Enabled=true}],graph.Length);
        }))).ToArray())),Wrap("删除",()=>
        {
            if(graph.Any(x=>x.From==geoIndex))throw new InvalidOperationException("请先重新连接下游节点。");
            Set(graph.Where((_,i)=>i!=geoIndex).Select(x=>x.From>geoIndex?x with{From=x.From-1}:x).ToArray(),geoIndex-1);
        }));
        Section(inspector,$"#{geoIndex+1}    {n.Kind}");
        string key=$"geo.{version}.{geoIndex}.";
        var fromId=n.From<0?null:Integer(inspector,"输入节点",n.From+1,key+"from");
        var count=n.Kind=="曲线"?null:Integer(inspector,"采样段数",n.Count,key+"count");
        var length=n.Kind=="曲线"?Numeric(inspector,"全长",n.Length>0?n.Length:n.Count*2,key+"length"):null;
        var offset=Numeric(inspector,"横向偏移",n.Offset,key+"x");
        var bend=n.Kind=="曲线"?Numeric(inspector,"弯曲量",n.Bend,key+"bend"):null;
        var width=n.Kind=="曲线"?null:Numeric(inspector,"宽度",n.Width,key+"w");
        var height=n.Kind=="曲线"?null:Numeric(inspector,"高度",n.Height,key+"h");
        var seed=n.Kind is "树木" or "楼房" or "岩石"?Integer(inspector,"种子",n.Seed,key+"seed"):null;
        GeoNode[] Draft()=>graph.Select((x,i)=>i!=geoIndex?x:x with{Count=count?.Invoke()??x.Count,Length=length?.Invoke()??x.Length,Width=width?.Invoke()??x.Width,Height=height?.Invoke()??x.Height,
            From=fromId==null?-1:fromId()-1,Bend=bend?.Invoke()??x.Bend,Offset=offset(),Seed=seed?.Invoke()??x.Seed}).ToArray();
        Duo(inspector,Wrap(n.Enabled?"停用":"启用",()=>Set(graph.Select((x,i)=>i==geoIndex?x with{Enabled=!x.Enabled}:x).ToArray(),geoIndex)),
            Wrap("更新参数",()=>Set(Draft(),geoIndex)));
        inspector.Children.Add(Wrap("生成并替换网格",()=>UseGeneration(GeoNode.Generate(Draft())),true));
        inspector.Children.Add(Wrap("单独导出碰撞网格…",()=>
        {
            var mesh=GeoNode.Generate(Draft(),true);
            var dlg=new SaveFileDialog{InitialDirectory=assets,FileName=stem+"_Collider.glb",Filter="GLB|*.glb"};
            if(dlg.ShowDialog(this)==true)WriteChecked(mesh,dlg.FileName,File.GetLastWriteTimeUtc(dlg.FileName));
        }));
        inspector.Children.Add(Note("生成会替换当前静态网格与材质，可撤销。碰撞网格独立导出，不参与可见模型渲染。"));
    }
    void UseGeneration(ModelDocument next)
    {
        if(model.Bones.Count!=0 || expressions!=null)throw new InvalidOperationException("请在空白或静态模型上生成，避免覆盖角色绑定或表情。");
        Edit(()=>{view.ClearTools();ClearSurfaceTools();model=next;activeSlot=0;smooth=false;stackSteps.Clear();},"已生成可编辑网格。Ctrl+Z 可还原。");view.Fit();
    }
}
