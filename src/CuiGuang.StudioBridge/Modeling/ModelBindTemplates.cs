using System.Numerics;
using System.Windows.Controls;
namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelDocument
{
    public void FitTemplate(int type)
    {
        if(Vertices.Count==0 || Bones.Count!=0 && type!=3)throw new InvalidOperationException("请选择尚未绑定的网格。");
        var lo=Vertices.Aggregate(Vector3.Min);var extent=Vertices.Aggregate(Vector3.Max)-lo;
        if(extent.Y<1e-5f || extent.Z<1e-5f || extent.X<1e-5f)throw new InvalidOperationException("需要有体积的立体模型。");
        Vector3 At(float x,float y,float z)=>lo+extent*new Vector3(x,y,z);
        int Bone(string name,int parent,Vector3 a,Vector3 b)
        {
            int id=AddBone(parent,a,b);Bones[id]=Bones[id] with{Name=name};return id;
        }
        int Link(string name,int parent,Vector3 b)=>Bone(name,parent,Bones[parent].Tail,b);
        int Tail(int parent,float start,float end)
        {
            var a=At(.5f,.58f,start);
            for(int i=1;i<=6;i++)
            {
                var b=At(.5f,.58f-.04f*i,float.Lerp(start,end,i/6f));
                parent=Bone("Tail."+i,parent,a,b);a=b;
            }
            return parent;
        }
        if(type==3){bool empty=Bones.Count==0;Tail(empty?-1:0,empty?.98f:.35f,.02f);if(empty)AutoWeights();return;}
        if(type==2)
        {
            int root=Bone("Base",-1,At(.5f,0,.4f),At(.5f,.15f,.4f));
            var arm=Link("Shoulder",root,At(.5f,.65f,.15f));var elbow=Link("Elbow",arm,At(.5f,.92f,.60f));
            var wrist=Link("Wrist",elbow,At(.5f,.8f,.83f));
            Link("Clamp.L",wrist,At(.68f,.69f,.99f));Link("Clamp.R",wrist,At(.32f,.69f,.99f));
            AutoWeights();
            foreach(var part in Parts())
            {
                var ids=Corners(part.ToArray());
                var center=ids.Aggregate(Vector3.Zero,(sum,i)=>sum+Vertices[i])/ids.Count;
                var nearest=Enumerable.Range(0,Bones.Count).MinBy(i=>BoneDistanceSquared(center,Bones[i]));
                foreach(int id in ids)Weights[id]=ModelWeight.Rigid(nearest);
            }
            return;
        }
        int hips=Bone("Hips",-1,At(.5f,.56f,.3f),At(.5f,.6f,.45f));
        int chest=Link("Spine",hips,At(.5f,.68f,.7f));
        int neck=Link("Neck",chest,At(.5f,.89f,.84f));
        Link("Head",neck,At(.5f,.92f,.99f));Tail(hips,.3f,.02f);
        foreach(float sign in new[]{-1f,1f})
        {
            string side=sign>0?"Left":"Right";
            if(type==1)
            {
                var wing=Bone(side+"Wing",chest,At(.5f,.65f,.59f),At(.5f+.23f*sign,.8f,.52f));
                Link(side+"WingTip",wing,At(.5f+.5f*sign,.7f,.39f));
            }
            for(int j=0;j<(type==1?1:2);j++)
            {
                float z=type==1?.46f:j==0?.32f:.7f,x=.5f+sign*(type==1?.055f:.22f);
                string label=side+(j==0?"Hind":"Front");
                var upper=Bone(label+"Thigh",j==0?hips:chest,At(x,.58f,z),At(x,.32f,z+(j==0?.065f:-.04f)));
                var lower=Link(label+"Shin",upper,At(x,.07f,z-.03f));Link(label+"Foot",lower,At(x,.015f,z+.065f));
            }
        }
        RegionalSkin();
    }

    // Limit each vertex to bones near its closest segment in the hierarchy.
    // This keeps two touching limbs from pulling each other's vertices.
    public void RegionalSkin()
    {
        if(Bones.Count==0)throw new InvalidOperationException("请先绑定骨架。");
        var adjacent=new List<int>[Bones.Count];
        for(int j=0;j<Bones.Count;j++)adjacent[j]=[];
        for(int j=0;j<Bones.Count;j++)if(Bones[j].Parent is int p && p>=0){adjacent[j].Add(p);adjacent[p].Add(j);}
        float[] sums=new float[Bones.Count];int[] ids=Enumerable.Range(0,Bones.Count).ToArray();
        float epsilon=Math.Max(1e-14f,Vector3.DistanceSquared(Vertices.Aggregate(Vector3.Min),Vertices.Aggregate(Vector3.Max))*1e-6f);
        for(int i=0;i<Vertices.Count;i++)
        {
            int best=0;float min=float.PositiveInfinity;
            for(int j=0;j<Bones.Count;j++)
            {
                float d=BoneDistanceSquared(Vertices[i],Bones[j]);if(d<min){min=d;best=j;}
                sums[j]=0;
            }
            sums[best]=1;
            foreach(int j in adjacent[best])
            {
                if(Bones[j].Parent==best && Vector3.DistanceSquared(Bones[best].Tail,Bones[j].Head)>min*4+epsilon*50)continue;
                float w=(min+epsilon)/(BoneDistanceSquared(Vertices[i],Bones[j])+epsilon);
                if(w>.12f)sums[j]=w*w;
            }
            Weights[i]=ModelWeight.From(ids,sums);
        }
        RelaxWeights(new HashSet<int>());
    }
    public HashSet<int> SuspiciousWeights()
    {
        var result=new HashSet<int>();if(Bones.Count==0 || Vertices.Count==0)return result;
        float threshold=Vector3.DistanceSquared(Vertices.Aggregate(Vector3.Min),Vertices.Aggregate(Vector3.Max))*.035f;
        for(int i=0;i<Weights.Count;i++)
        {
            var w=Weights[i];float sum=0;
            for(int j=0;j<w.Count;j++)
            {
                float amount=w.Weight(j);sum+=amount;
                if(amount>.22f && BoneDistanceSquared(Vertices[i],Bones[w.Joint(j)])>threshold)result.Add(i);
            }
            if(Math.Abs(sum-1)>.001f)result.Add(i);
        }
        return result;
    }
}

internal sealed partial class ModelStudio
{
    void TemplatePanel()
    {
        Section(actions,"骨架模板  ·  +Z 朝前");
        void Make(int type)=>Edit(()=>{RequireUnlocked();model.FitTemplate(type);view.RigVisible=true;view.Bone=0;},"请根据体型校准关节。已有骨架追加尾巴后需手动分配权重。");
        if(model.Bones.Count==0)
        {
            Duo(actions,Wrap("四足",()=>Make(0)),Wrap("鸟类",()=>Make(1)));
            Duo(actions,Wrap("机械臂",()=>Make(2)),Wrap("尾巴",()=>Make(3)));
        }
        else actions.Children.Add(Wrap("追加尾巴骨链",()=>Make(3)));
    }
    void WeightDiagnostics()
    {
        actions.Children.Add(Wrap("按邻接骨链自动蒙皮",()=>{RequireUnlocked();Edit(model.RegionalSkin,"已限制跨肢体影响，并平滑相邻顶点。");}));
        actions.Children.Add(Wrap("定位异常权重",()=>
        {
            var ids=model.SuspiciousWeights();
            if(ids.Count>0)
            {
                SetStage(Stage.Mesh);ChooseSelection(points:true);
                view.Points.UnionWith(ids);view.Vertex=ids.First();Refresh();FocusSelection();
            }
            Tell($"检测到 {ids.Count} 个影响距离过远或权重和异常的点，请结合姿态检查。");
        }));
    }
}
