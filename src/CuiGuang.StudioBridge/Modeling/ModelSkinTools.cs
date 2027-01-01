using System.Numerics;
using System.Windows.Controls;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelDocument
{
    // A Y-up, front-facing biped fitted to the mesh bounds. Heights are in
    // fractions of the figure, independent of the artist's choice of units.
    public void FitHumanoid(bool aPose,bool fingers)
    {
        if(Bones.Count!=0 || Vertices.Count==0)throw new InvalidOperationException("人形模板需要尚未绑定的网格。");
        var lo=Vertices.Aggregate(Vector3.Min);var hi=Vertices.Aggregate(Vector3.Max);
        var mid=(lo+hi)/2;float h=hi.Y-lo.Y,w=(hi.X-lo.X)/2;
        if(h<.001f || w<h*.12f)throw new InvalidOperationException("请将模型直立摆成 T 或 A 姿势，Y 轴朝上。");
        Vector3 At(float x,float y,float z=0)=>new(mid.X+x*h,lo.Y+y*h,mid.Z+z*h);
        int Bone(string name,int parent,Vector3 head,Vector3 tail)
        {
            int index=AddBone(parent,head,tail); Bones[index]=Bones[index] with{Name=name};return index;
        }
        int Link(string name,int parent,Vector3 tip)=>Bone(name,parent,Bones[parent].Tail,tip);
        int hips=Bone("Hips",-1,At(0,.51f),At(0,.57f));
        int spine=Link("Spine",hips,At(0,.67f));
        int chest=Link("Chest",spine,At(0,.76f));
        int upper=Link("UpperChest",chest,At(0,.825f));
        int neck=Link("Neck",upper,At(0,.875f));
        Link("Head",neck,At(0,.985f));
        foreach(int s in new[]{1,-1})
        {
            string side=s>0?"Left":"Right";
            float leg=s*.054f;
            int thigh=Bone(side+"UpperLeg",hips,At(leg,.515f),At(leg,.285f,.016f));
            int calf=Link(side+"LowerLeg",thigh,At(leg,.055f,-.009f));
            int foot=Link(side+"Foot",calf,At(leg,.02f,.071f));
            Link(side+"Toes",foot,At(leg,.02f,.105f));
            Vector3 Arm(float t,float z=0)=>At(s*(.099f+(w/h-.099f)*t),.813f-(aPose?.227f:0)*t,z);
            int shoulder=Bone(side+"Shoulder",upper,At(s*.026f,.81f),Arm(0));
            int arm=Link(side+"UpperArm",shoulder,Arm(.39f,-.009f));
            int forearm=Link(side+"LowerArm",arm,Arm(.767f));
            int hand=Link(side+"Hand",forearm,Arm(fingers?.88f:1));
            if(!fingers)continue;
            string[] names=["Thumb","Index","Middle","Ring","Little"];
            for(int f=0;f<5;f++)
            {
                float z=(2-f)*.012f;
                int previous=hand;
                for(int j=0;j<3;j++)
                {
                    float t=f==0?.82f:.872f;
                    float len=f==0?.07f:f==4?.092f:.126f;
                    previous=Bone(side+names[f]+(j+1),previous,Arm(t+j*len/3,z*(1+j*.14f)),Arm(t+(j+1)*len/3,z*(1+(j+1)*.14f)));
                }
            }
        }
        AutoWeights();
    }
    ModelWeight RespectLocks(int i,ModelWeight replacement,IReadOnlySet<int> locked)
    {
        if(locked.Count==0)return replacement;
        var original=Weights[i];
        Span<int> ids=stackalloc int[8];Span<float> amounts=stackalloc float[8];
        int n=0;float left=1;
        for(int k=0;k<original.Count;k++)
        {
            if(!locked.Contains(original.Joint(k)))continue;
            ids[n]=original.Joint(k);amounts[n++]=original.Weight(k);left-=original.Weight(k);
        }
        if(n==8 || left<1e-6f)return original;
        int start=n;
        for(int k=0;k<replacement.Count;k++)
        {
            if(locked.Contains(replacement.Joint(k)))continue;
            int at=n;
            while(at>start && amounts[at-1]<replacement.Weight(k))
            {
                if(at<8){ids[at]=ids[at-1];amounts[at]=amounts[at-1];}
                at--;
            }
            if(at<8){ids[at]=replacement.Joint(k);amounts[at]=replacement.Weight(k);n=Math.Min(8,n+1);}
        }
        if(n==start)return original;
        float sum=0;for(int k=start;k<n;k++)sum+=amounts[k];
        for(int k=start;k<n;k++)amounts[k]*=left/sum;
        return ModelWeight.From(ids[..n],amounts[..n]);
    }
    public void RelaxWeights(IReadOnlySet<int> locked)
    {
        if(Bones.Count<2)throw new InvalidOperationException("至少需要两根骨骼。");
        var adjacent=new HashSet<int>?[Vertices.Count];
        for(int k=0;k<Indices.Count;k++)
        {
            var a=Indices[k];var b=Indices[k/3*3+(k%3+1)%3];
            (adjacent[a]??=[]).Add(b);(adjacent[b]??=[]).Add(a);
        }
        var result=new List<ModelWeight>(Weights);
        var sums=new float[Bones.Count];var ids=Enumerable.Range(0,Bones.Count).ToArray();
        for(int i=0;i<Weights.Count;i++)
        {
            if(adjacent[i] is not {Count:>0} neighbors)continue;
            Array.Clear(sums);
            void Accumulate(ModelWeight w,float amount)
            {
                for(int j=0;j<w.Count;j++)sums[w.Joint(j)]+=w.Weight(j)*amount;
            }
            Accumulate(Weights[i],1);
            foreach(int j in neighbors)Accumulate(Weights[j],1f/neighbors.Count);
            result[i]=RespectLocks(i,ModelWeight.From(ids,sums),locked);
        }
        Weights=result;
    }
    public void TransferClothing(int source,int target,IReadOnlySet<int> locked)
    {
        var body=Corners(PartFaces(source));var clothes=Corners(PartFaces(target));
        if(body.Overlaps(clothes))throw new InvalidOperationException("身体和衣物须为两个不同部件。");
        var tree=new VertexIndex(Vertices,body);
        foreach(int i in clothes)Weights[i]=RespectLocks(i,Weights[tree.Nearest(Vertices[i])],locked);
    }
    public void MirrorWeights(int side,IReadOnlySet<int> locked)
    {
        if(Bones.Count==0)throw new InvalidOperationException("请先绑定骨架。");
        var tree=new VertexIndex(Vertices,Enumerable.Range(0,Vertices.Count).Where(i=>Vertices[i].X*side>=0));
        var bones=new VertexIndex(Bones.Select(b=>b.Head).ToList(),Enumerable.Range(0,Bones.Count));
        int[] paired=Bones.Select((b,index)=>
        {
            string name=b.Name;
            foreach(var (a,c) in new[]{("Left","Right"),("左","右"),(".L",".R"),("_L","_R")})
            {
                string other=name.Contains(a)?name.Replace(a,c):name.Replace(c,a);
                if(other!=name && Bones.FindIndex(x=>x.Name==other) is int j && j>=0)return j;
            }
            if(Math.Abs(b.Head.X)<1e-6f)return index;
            return bones.Nearest(b.Head*new Vector3(-1,1,1));
        }).ToArray();
        Span<int> joints=stackalloc int[8];Span<float> weights=stackalloc float[8];
        for(int i=0;i<Vertices.Count;i++)
        {
            var p=Vertices[i];if(p.X*side>=0)continue;
            p.X=-p.X;var input=Weights[tree.Nearest(p)];
            for(int k=0;k<input.Count;k++){joints[k]=paired[input.Joint(k)];weights[k]=input.Weight(k);}
            Weights[i]=RespectLocks(i,ModelWeight.From(joints[..input.Count],weights[..input.Count]),locked);
        }
    }
}

internal sealed partial class ModelStudio
{
    readonly HashSet<int> lockedBones=[];
    bool fingers=true;
    void HumanoidTools()
    {
        if(model.Bones.Count!=0)return;
        Section(actions,"人形自动绑骨");
        actions.Children.Add(Wrap("含双手指骨",()=>{fingers=!fingers;RefreshPanel();},fingers));
        void Fit(bool a)=>Edit(()=>
        {
            model.FitHumanoid(a,fingers);view.Bone=0;view.RigVisible=true;
        },"已按身形生成骨链和自动权重，请核对肩、肘、膝和手指关节。");
        Duo(actions,Wrap("T 姿势",()=>Fit(false)),Wrap("A 姿势",()=>Fit(true)));
        actions.Children.Add(Note("适合直立人形，Y 向上，面向 +Z。按模型整体尺寸估算关节，可手工微调。"));
    }
    void SkinTools()
    {
        if(view.Bone>=0)
        {
            bool locked=lockedBones.Contains(view.Bone);
            actions.Children.Add(Wrap(locked?"解锁当前骨权重":"锁定当前骨权重",()=>
            {
                if(!lockedBones.Add(view.Bone))lockedBones.Remove(view.Bone);
                if(NativeProject)TouchProject();
                RefreshPanel();
            },locked));
        }
        actions.Children.Add(Wrap("平滑权重",()=>Edit(()=>model.RelaxWeights(lockedBones),"已平滑相邻顶点权重。")));
        Section(actions,"权重镜像  ·  X 轴");
        void Mirror(int side)=>Edit(()=>model.MirrorWeights(side,lockedBones),"已镜像骨骼权重。");
        Duo(actions,Wrap("+X → −X",()=>Mirror(1)),Wrap("−X → +X",()=>Mirror(-1)));
        if(lockedBones.Count>0)actions.Children.Add(Note($"锁定 {lockedBones.Count} 根骨骼。重新绑定前需解锁。"));
    }
    void RequireUnlocked()
    {
        if(lockedBones.Count>0)throw new InvalidOperationException("请先解锁权重再重新绑定。");
    }
}
