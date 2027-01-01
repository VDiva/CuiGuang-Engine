using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

// Local command recipes are intentionally bounded. MCP clients can compose
// these operations, inspect a dry run and commit against a document version.
internal static class CreativeTools
{
    internal static int SuggestedRig(ModelDocument doc)
    {
        if(doc.Vertices.Count==0)throw new InvalidDataException("请先选择角色网格。");
        var span=doc.Vertices.Aggregate(Vector3.Max)-doc.Vertices.Aggregate(Vector3.Min);
        if(span.Z>span.Y*1.15f)return 0;
        if(span.X>span.Y*1.65f)return 1;
        return -1;
    }
    internal static string RigName(ModelDocument doc)=>SuggestedRig(doc) switch{0=>"四足",1=>"鸟类",_=>"人形"};
    internal static Core.StateMachineAsset Controller(ModelDocument doc)
    {
        string[] clips=doc.Clips.Where(c=>c.Keys.Count>0).Select(c=>c.Name.ToLowerInvariant()).ToArray();
        if(clips.Length==0)throw new InvalidOperationException("没有可导出的动作关键帧。");
        int Find(params string[] names)=>Array.FindIndex(clips,s=>names.Any(s.Contains));
        int idle=Math.Max(0,Find("idle","待机","站立","休息")),walk=Find("walk","行走","走路","移动"),run=Find("run","跑步","奔跑"),jump=Find("jump","跳");
        var state=new Core.StateMachineAsset{Clip=idle,MovingClip=walk>=0?walk:run,JumpClip=jump};
        for(int i=0;i<clips.Length;i++)state.Nodes.Add(new(i,40+i%4*210,60+i/4*130));
        void Pair(int a,int b,float speed)
        {
            if(a<0 || b<0 || a==b)return;
            state.Transitions.Add(new(a,b,"Speed",Core.AnimationCondition.Greater,speed));
            state.Transitions.Add(new(b,a,"Speed",Core.AnimationCondition.Less,speed));
        }
        Pair(idle,state.MovingClip,.1f);Pair(walk,run,2.5f);
        void Trigger(int id,string key)
        {
            if(id<0 || id==idle)return;
            state.Transitions.Add(new(idle,id,key,Core.AnimationCondition.Trigger));
            state.Transitions.Add(new(id,idle,key+"End",Core.AnimationCondition.Trigger));
        }
        Trigger(jump,"Jump");Trigger(Find("attack","攻击","挥砍"),"Attack");Trigger(Find("hit","受击"),"Hit");
        return state;
    }
    internal static ModelDocument Silhouette(ModelTexture image)
    {
        var data=Core.ImageDecoder.Decode(image.Data,out int w,out int h,512,true)??throw new InvalidDataException("无法读取参考图。");
        bool transparent=data[3]<64;
        var rows=new List<(int Y,int Left,int Right)>();
        for(int y=0;y<h;y++)
        {
            int first=w,last=-1;
            for(int x=0;x<w;x++)
            {
                int k=4*(x+y*w);
                int delta=Math.Abs(data[k]-data[0])+Math.Abs(data[k+1]-data[1])+Math.Abs(data[k+2]-data[2]);
                if(data[k+3]<96 || (!transparent && delta<96))continue;
                first=Math.Min(first,x);last=x;
            }
            if(last>first)rows.Add((y,first,last));
        }
        if(rows.Count<4)throw new InvalidDataException("轮廓太小，请使用透明或纯色背景正视图。");
        var m=new ModelDocument();const int sides=16;
        int rings=Math.Min(48,rows.Count);
        for(int i=0;i<rings;i++)
        {
            var (y,l,r)=rows[i*(rows.Count-1)/(rings-1)];
            for(int j=0;j<sides;j++)
            {
                float phi=MathF.Tau*j/sides;
                m.Vertices.Add(new((r+l-w+MathF.Cos(phi)*(r-l))/h,1-2f*y/h,.52f*MathF.Sin(phi)*(r-l)/h));
                m.UV.Add(new((float)j/sides,(float)i/(rings-1)));m.Weights.Add(ModelWeight.Rigid(0));
                if(i==0)continue;
                int a=(i-1)*sides+j,b=(i-1)*sides+(j+1)%sides;
                m.Quads.Add(new(m.FaceCount,m.FaceCount+1,a,b,b+sides,a+sides));
                m.Indices.AddRange([a,b,b+sides,a,b+sides,a+sides]);m.FaceMaterials.AddRange([0,0]);
            }
        }
        new HalfEdges(m).Close([],false);m.Validate();return m;
    }
    internal static ModelDocument Recipe(ModelDocument original,string text)
    {
        if(text.Length>1024)throw new InvalidDataException("命令过长。");
        var steps=text.Split(['，',',','；',';','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(steps.Length is <1 or >12)throw new InvalidDataException("每次请输入 1 至 12 步操作。");
        var doc=original.Clone();
        for(int i=0;i<steps.Length;i++)
        {
            string s=steps[i];
            float Number(string key,float defaultValue)
            {
                var m=Regex.Match(s,key+@"\s*[=为]?\s*(-?\d+(?:\.\d+)?)",RegexOptions.CultureInvariant);
                return m.Success?float.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture):defaultValue;
            }
            var template=GeoNode.Types.Skip(2).FirstOrDefault(k=>k!="碰撞体" && s.Contains(k));
            if(template!=null)
            {
                if(i!=0 || original.Bones.Count>0)throw new InvalidOperationException("生成需放在第一步，并在未绑定的网格上使用。");
                float length=Number("长",0);
                if(length<0 || length>500)throw new InvalidDataException("长度需在 0 到 500 之间。");
                int count=(int)Number("数量",Number("段",length>0?Math.Clamp(MathF.Ceiling(length/2),1,128):8));
                doc=GeoNode.Generate(GeoNode.Preset(template,count,Number("宽",4),Number("高",2),Number("弯",0),length));
            }
            else if(s.Contains("修复") || s.Contains("清理"))
            {
                var seen=new HashSet<(int,int,int,int)>();
                var remove=new List<int>();
                for(int f=0;f<doc.FaceCount;f++)
                {
                    int a=doc.Indices[3*f],b=doc.Indices[3*f+1],c=doc.Indices[3*f+2];
                    if(b<a && b<c)(a,b,c)=(b,c,a);else if(c<a && c<b)(a,b,c)=(c,a,b);
                    if(Vector3.Cross(doc.Vertices[b]-doc.Vertices[a],doc.Vertices[c]-doc.Vertices[a]).LengthSquared()<1e-20f ||
                        !seen.Add((a,b,c,doc.FaceMaterials[f])))remove.Add(f);
                }
                if(remove.Count>=doc.FaceCount)throw new InvalidOperationException("清理后没有可用的面。");
                if(remove.Count>0)doc.DeleteFaces([..remove]);
            }
            else if(s.Contains("绑定") || s.Contains("骨架"))
            {
                int kind=s.Contains("四足")?0:s.Contains("鸟类")?1:s.Contains("人形")?-1:SuggestedRig(doc);
                if(kind<0)doc.FitHumanoid(true,false);else doc.FitTemplate(kind);
            }
            else if(s.Contains("展开"))doc=ModelMeshExchange.Run(doc,[new("smart",.015f)]);
            else if(s.Contains("减面"))doc=ModelMeshExchange.Run(doc,[new("decimate",Number("保留",50)/100)]);
            else if(s.Contains("细分"))doc=ModelMeshExchange.Run(doc,[new("catmull",1)]);
            else if(s.Contains("扭转"))doc.DeformCage("twist",Number("扭转",45),2);
            else if(s.Contains("倒角"))doc=ModelMeshExchange.Run(doc,[new("bevel",Number("倒角",.05f))]);
            else if(s.Contains("镜像"))doc=ModelMeshExchange.Run(doc,[new("mirror",s.Contains('Z')?2:s.Contains('Y')?1:0)]);
            else if(s.Contains("填洞"))new HalfEdges(doc).Close([],false);
            else if(s.Contains("四边面"))doc.PairQuads();
            else throw new InvalidDataException($"未识别“{s}”。没有修改模型。");
            doc.Validate();
        }
        return doc;
    }
    internal static ModelMaterial MatchTextures(ModelMaterial original,IEnumerable<string> filenames)
    {
        var m=original;bool changed=false;
        foreach(string file in filenames)
        {
            string s=Path.GetFileNameWithoutExtension(file).ToLowerInvariant().Replace("_","").Replace("-","");
            bool Matches(params string[] keys)=>keys.Any(s.EndsWith);
            if(Matches("albedo","basecolor","diffuse","底色","颜色"))m=m with{Albedo=ModelTexture.Load(file),BaseColor=Vector4.One};
            else if(Matches("normal","normalgl","法线"))m=m with{Normal=ModelTexture.Load(file)};
            else if(Matches("orm","metallicroughness","金属粗糙"))
            {
                var map=ModelTexture.Load(file);m=m with{MetallicRoughness=map,Metallic=1,Roughness=1,Occlusion=Matches("orm")?map:m.Occlusion};
            }
            else if(Matches("ao","occlusion","遮蔽"))m=m with{Occlusion=ModelTexture.Load(file)};
            else continue;
            changed=true;
        }
        if(!changed)throw new InvalidDataException("未发现 Albedo、Normal、ORM 或 AO 文件名后缀。");
        return m with{Paint=null};
    }
}
internal sealed partial class ModelStudio
{
    string commandRecipe="生成道路 长16 宽4 弯3";
    void CommitRecipe(ModelDocument next)
    {
        if(expressions!=null)throw new InvalidOperationException("请先处理已有表情层。");
        var stackGraph=model.Graph;
        Edit(()=>{view.ClearTools();ClearSurfaceTools();model=next;activeSlot=0;view.Bone=model.Bones.Count>0?0:-1;
            if(next.Graph.Length>0 && !next.Graph.SequenceEqual(stackGraph)){stackSteps.Clear();smooth=false;}},"已应用命令，可一次撤销。");
        view.Fit();
    }
    void AssistantPanel()
    {
        Section(inspector,"本地创作助手   /   MCP");
        inspector.Children.Add(Note("可按逗号分步。生成会替换静态网格。支持节点预设、镜像、扭转、细分、减面、修复、填洞、四边面、展开与绑定。"));
        var field=Field(commandRecipe);field.TextWrapping=System.Windows.TextWrapping.Wrap;field.AcceptsReturn=true;field.MinHeight=56;
        inspector.Children.Add(field);
        var report=Note("先预览检查结果，再应用。");
        
        ModelDocument? preview=null;long generation=-1;
        var apply=Wrap("应用预览",()=>
        {
            if(preview==null || generation!=version)throw new InvalidOperationException("模型已改变，请重新预览。");
            CommitRecipe(preview);
        },true);apply.IsEnabled=false;
        field.TextChanged+=(_,_)=>{commandRecipe=field.Text;apply.IsEnabled=false;};
        void Show(ModelDocument doc)
        {
            preview=doc;generation=version;
            report.Text=$"三角形  {model.FaceCount:N0} → {doc.FaceCount:N0}   ·   骨骼  {doc.Bones.Count}\n"+doc.Diagnostics();
            apply.IsEnabled=true;
        }
        Duo(inspector,Wrap("命令预览",()=>Show(CreativeTools.Recipe(model,commandRecipe))),apply);
        inspector.Children.Add(report);
        inspector.Children.Add(Wrap("示例 ▾",()=>Pop(("桥梁",()=>field.Text="生成桥梁 长24 宽5 弯2"),("清理并展开",()=>field.Text="修复，四边面，展开"),
            ("阶梯",()=>field.Text="生成楼梯 数量12 高3"),("减面一半",()=>field.Text="减面 保留50%"))));
        Section(inspector,"辅助处理");
        Duo(inspector,Wrap("诊断网格",()=>report.Text=model.Diagnostics()),Wrap("修复预览",()=>{field.Text="修复";Show(CreativeTools.Recipe(model,field.Text));}));
        if(model.Bones.Count==0 && model.Vertices.Count>0 && model.Graph.Length==0)
        {
            string fit=CreativeTools.RigName(model)+"绑定";
            inspector.Children.Add(Wrap("按外形建议  ·  "+fit,()=>{field.Text=fit;Show(CreativeTools.Recipe(model,fit));}));
        }
        inspector.Children.Add(Wrap("从参考图轮廓起形…",()=>
        {
            if(model.Bones.Count>0)throw new InvalidOperationException("请选择未绑定的模型。");
            var dlg=new OpenFileDialog{InitialDirectory=assets,Filter="正面剪影|*.png;*.jpg;*.jpeg"};
            if(dlg.ShowDialog(this)!=true)return;
            field.Text="参考图轮廓 · "+Path.GetFileName(dlg.FileName);Show(CreativeTools.Silhouette(ModelTexture.Load(dlg.FileName)));
        }));
        inspector.Children.Add(Note("建议使用纯色或透明背景，按正面轮廓估算厚度。适合瓶罐、树干等单连通物体。"));
        inspector.Children.Add(Wrap("识别贴图并匹配当前材质…",()=>
        {
            if(CurrentMaterial.Paint!=null)throw new InvalidOperationException("请先合并绘制层或新建材质。");
            var dlg=new OpenFileDialog{InitialDirectory=assets,Multiselect=true,Filter="Albedo / Normal / ORM / AO|*.png;*.jpg;*.jpeg"};
            if(dlg.ShowDialog(this)==true)ChangeMaterial(CreativeTools.MatchTextures(CurrentMaterial,dlg.FileNames));
        }));
        if(model.Clips.Any(c=>c.Keys.Count>0))
        {
            var state=CreativeTools.Controller(model);
            inspector.Children.Add(Note($"按动作名匹配  ·  {state.Nodes.Count} 状态  /  {state.Transitions.Count} 条过渡。移动参数 Speed，跳跃和攻击使用触发器。"));
            inspector.Children.Add(Wrap("生成动画状态机…",()=>
            {
                var dlg=new SaveFileDialog{InitialDirectory=assets,Filter="动画状态机|*.cgstate",FileName=stem+".cgstate"};
                if(dlg.ShowDialog(this)==true)state.Save(dlg.FileName);
            }));
        }
    }
}
