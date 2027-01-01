using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using CuiGuang.Core.PhysicsEngine;
using CuiGuang.Runtime;

namespace CuiGuang.Core;

public enum RigMotion { Inherit, Disabled, Extract, Apply }
public sealed record FootPlant(string Bone, float FootHeight=.06f, float Probe=.4f, float Weight=1, int Layers=-1);
public sealed record BodyGoal(string Bone,string Target,int ChainLength=4,float Weight=1);
public sealed record SpringTail(float X, float Y, float Z);
public sealed record BoneSpring(string Bone,float Stiffness=65,float Damping=9,float Gravity=5,
    float MaxAngle=50,string ClothGroup="",float Radius=.01f)
{
    // Older scene springs swing a parent towards its child's head. A modeled tail can
    // also drive the named bone directly, including leaves with no child node.
    public SpringTail? LocalTail {get;init;}
}
public sealed record MotionReference(int State,string Asset,int Clip,float TranslationScale=1,float Weight=1);

/// <summary>Character-specific settings on a .cgstate file. All distances except translation scale are world units.</summary>
public sealed class RigDynamics
{
    public RigMotion Motion { get;set; }
    public string MotionBone { get;set; }="";
    public int Iterations { get;set; }=5;
    public List<BodyGoal> Goals {get;set;}=[];
    public List<FootPlant> Feet {get;set;}=[];
    public List<BoneSpring> Springs {get;set;}=[];
    public List<MotionReference> Library {get;set;}=[];
    /// <summary>Target bone to library bone. Names without an override match automatically.</summary>
    public Dictionary<string,string> BoneMap {get;set;}=[];
    internal RigDynamics Copy()=>new() { Motion=Motion,MotionBone=MotionBone,Iterations=Iterations,
        Goals=[..Goals],Feet=[..Feet],Springs=[..Springs],Library=[..Library],BoneMap=BoneMap.ToDictionary() };

    internal void Validate(AnimatorComponent? target)
    {
        bool ValidBone(string? bone)=>!string.IsNullOrWhiteSpace(bone) &&
            (target==null || target.Data.Length==0 || target.HasBone(bone));
        if (!Enum.IsDefined(Motion) || MotionBone==null || MotionBone.Length>0 && !ValidBone(MotionBone)
            || Iterations is <1 or >16 || Goals==null || Feet==null || Springs==null || Library==null || BoneMap==null)
            throw new InvalidDataException("请检查运动根骨骼、约束列表和迭代次数（1 至 16）。");
        if (Goals.Count>32 || Feet.Count>16 || Springs.Count>256 || Library.Count>512)
            throw new InvalidDataException("单个控制器最多 32 个全身目标、16 个脚掌、256 个弹簧和 512 个共享动作。");
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in Goals)
            if(g==null || !ValidBone(g.Bone) || !seen.Add(g.Bone) || string.IsNullOrWhiteSpace(g.Target) ||
                g.ChainLength is <1 or >32 || g.Weight is not (>=0 and <=1))
                throw new InvalidDataException("全身 IK 需要唯一末端骨骼、场景目标、1 至 32 级父链和 0 至 1 的权重。");
        seen.Clear();
        foreach(var p in Feet)
            if(p==null || !ValidBone(p.Bone) || !seen.Add(p.Bone) || p.FootHeight is not (>=0 and <=10) ||
                p.Probe is not (>0 and <=20) || p.Weight is not (>=0 and <=1) || target is {Data.Length:>0} && !target.CanPin(p.Bone))
                throw new InvalidDataException("贴地需要唯一脚骨、两级父骨骼、0 至 10 米鞋高和 0 至 20 米正值探测距离。");
        seen.Clear();
        foreach(var s in Springs)
            if(s==null || !ValidBone(s.Bone) || !seen.Add(s.Bone) || s.Stiffness is not (>=0 and <=1000) ||
                s.Damping is not (>=0 and <=100) || s.Gravity is not (>=-100 and <=100) ||
                s.MaxAngle is not (>=0 and <=180) || s.Radius is not (>=0 and <=1) || s.ClothGroup==null ||
                s.LocalTail is {} t && new Vector3(t.X,t.Y,t.Z).LengthSquared() is not (>1e-12f and <1e10f))
                throw new InvalidDataException("请检查弹簧骨骼、刚度、阻尼、重力、摆角和碰撞半径。");
        var states=new HashSet<int>();
        foreach(var r in Library)
            if(r==null || r.State<0 || !states.Add(r.State) || target is {Clips.Length:>0} && r.State>=target.Clips.Length ||
                r.Clip<0 || string.IsNullOrWhiteSpace(r.Asset) || r.TranslationScale is not (>=0 and <=100) ||
                r.Weight is not (>=0 and <=1))
                throw new InvalidDataException("每个状态只能绑定一个 GLB 片段，请检查资源地址、片段、位移缩放和权重。");
        foreach(var (to,from) in BoneMap)
            if (!ValidBone(to) || string.IsNullOrWhiteSpace(from)) throw new InvalidDataException("骨骼映射需要目标和来源名称。");
    }
}

public sealed partial class AnimatorComponent
{
    sealed record MotionBinding(AnimationRig Rig,int Clip,int[] Mapping,float Weight,float Scale);
    Dictionary<int,MotionBinding>? borrowed;
    Matrix4x4[]? originalPose;
    Dictionary<int,SpringParticle>? particles;
    sealed class SpringParticle(Vector3 point)
    {
        public Vector3 Position=point, Velocity;
    }

    void ClearDynamics()
    {
        borrowed=null;
        originalPose=null;
        particles?.Clear();
        cloth?.Clear();
    }

    void BindMotionLibrary()
    {
        if (PreviewOnly || Tracks?.Dynamics is not {} config) return;
        foreach (var m in config.Library)
        {
            try
            {
                var data=Resources.Load<byte[]>(m.Asset) ?? throw new InvalidDataException("未找到共享动作 "+m.Asset);
                UseSharedMotion(m.State,data,m.Clip,config.BoneMap,m.TranslationScale,m.Weight);
            }
            catch(Exception e) { Debug.Log($"动作库 {m.Asset} · {e.GetBaseException().Message}，使用原始动画。"); }
        }
    }

    /// <summary>Bind a shared GLB clip to a running state. Translation applies only to the configured motion root.</summary>
    public int UseSharedMotion(int state,byte[] glb,int clip,IReadOnlyDictionary<string,string>? boneMap=null,
        float translationScale=1,float weight=1)
    {
        if (root==null || (uint)state>=root.Clips.Length) throw new InvalidOperationException("请先启动带有目标动画的角色。");
        if (weight is not (>=0 and <=1) || translationScale is not (>=0 and <=100)) throw new ArgumentOutOfRangeException(nameof(weight));
        ArgumentNullException.ThrowIfNull(glb);
        var source=SourceFor(glb).Rig.Value;
        if ((uint)clip>=source.Clips.Length) throw new ArgumentOutOfRangeException(nameof(clip));
        int[] map=new int[root.Parents.Length];
        Array.Fill(map,-1);
        int count=0;
        foreach(var (name,node) in root.NodesByName)
        {
            string from=boneMap?.GetValueOrDefault(name) ?? name;
            if(!source.NodesByName.TryGetValue(from,out int index)) continue;
            map[node]=index;
            count++;
        }
        if (count==0) throw new InvalidDataException("动作库中没有匹配的命名骨骼。");
        (borrowed??=[])[state]=new(source,clip,map,weight,translationScale);
        hasPrevRootMotion=false;
        cachedState=-1;
        return count;
    }

    public void RemoveSharedMotion(int state)
    {
        if (borrowed?.Remove(state)!=true) return;
        if (borrowed.Count==0) borrowed=null;
        hasPrevRootMotion=false;
        cachedState=-1;
    }

    // Apply source local rotation deltas relative to the bind pose, preserving target limb lengths.
    void SampleMotionLibrary(int state,float phase,Matrix4x4[] pose)
    {
        if (root==null || borrowed==null || !borrowed.TryGetValue(state,out var binding) || binding.Weight<=0) return;
        var source=binding.Rig;
        var clip=source.Clips[binding.Clip];
        var copy=originalPose??=new Matrix4x4[pose.Length];
        Array.Copy(pose,copy,pose.Length);
        for (int i=0;i<pose.Length;i++)
        {
            int parent=root.Parents[i], from=binding.Mapping[i];
            if(parent<0 && from<0) continue;
            var local=copy[i];
            if (parent>=0)
            {
                if(!Matrix4x4.Invert(copy[parent],out var invParent)) continue;
                local*=invParent;
            }
            if (from>=0 && Matrix4x4.Decompose(root.BindLocal[i],out var scale,out var bind,out var point)
                && Matrix4x4.Decompose(source.BindLocal[from],out _,out var srcBind,out var srcPoint)
                && Matrix4x4.Decompose(clip.Tracks[from].Sample(phase*clip.Duration),out _,out var motion,out var position))
            {
                var rotation=Quaternion.Normalize(bind*Quaternion.Inverse(srcBind)*motion);
                if (i==rootMotionNode) point+=(position-srcPoint)*binding.Scale;
                local=BlendMatrix(local, Matrix4x4.CreateScale(scale)*Matrix4x4.CreateFromQuaternion(rotation)*
                    Matrix4x4.CreateTranslation(point),binding.Weight);
            }
            pose[i]=parent<0 ? local : local*pose[parent];
        }
    }

    void ApplyDynamics(GameObject owner,RigDynamics rig,float dt)
    {
        if (root==null || (rig.Goals.Count==0 && rig.Feet.Count==0 && rig.Springs.Count==0) ||
            !Matrix4x4.Invert(owner.World,out var inverse)) return;
        var game=PreviewOnly ? null : PlaySession.Current;
        if(game!=null)
        {
            if(rig.Goals.Count!=0) SolveBody(game,rig,inverse);
            PlantFeet(owner,game,CollectionsMarshal.AsSpan(rig.Feet),inverse);
        }
        if (rig.Springs.Count>0 && dt>0) SimulateChains(owner,game,rig,dt,inverse);
    }

    static Matrix4x4 Around(Vector3 pivot,Quaternion rotation)=>Matrix4x4.CreateTranslation(-pivot)*
        Matrix4x4.CreateFromQuaternion(rotation)*Matrix4x4.CreateTranslation(pivot);

    void SolveBody(PlaySession game,RigDynamics rig,Matrix4x4 inverse)
    {
        // Revisit all effectors after each pass. Limbs sharing a parent converge together.
        Span<(int Node,int Depth,Vector3 Target)> goals=stackalloc (int,int,Vector3)[32];
        int n=0;
        foreach (var g in rig.Goals)
        {
            if (n==goals.Length) break;
            if (g.Weight<=0 || !root!.NodesByName.TryGetValue(g.Bone,out int node) ||
                game.Find(g.Target) is not { ActiveInHierarchy:true } marker) continue;
            goals[n++]=(node,Math.Clamp(g.ChainLength,1,32),Vector3.Lerp(frameNodeWorld[node].Translation,
                Vector3.Transform(marker.WorldPosition,inverse),g.Weight));
        }
        for (int i=0;i<Math.Clamp(rig.Iterations,1,16);i++)
        {
            bool moved=false;
            foreach(var (tip,depth,target) in goals[..n])
            {
                int joint=tip;
                for(int j=0;j<depth;j++)
                {
                    joint=root!.Parents[joint];
                    if(joint<0) break;
                    var point=frameNodeWorld[tip].Translation;
                    if(Vector3.DistanceSquared(point,target)<1e-8f) break;
                    var old=frameNodeWorld[joint];
                    var pivot=old.Translation;
                    if((point-pivot).LengthSquared()<1e-9f || (target-pivot).LengthSquared()<1e-9f) continue;
                    var turn=FromToRotation(point-pivot,target-pivot);
                    PropagateBoneDelta(joint,old,old*Around(pivot,turn));
                    moved=true;
                }
            }
            if(!moved) break;
        }
    }

    void PlantFeet(GameObject owner,PlaySession game,ReadOnlySpan<FootPlant> feet,Matrix4x4 inverse,
        float? modelScale=null,List<FootPlant>? overrides=null)
    {
        if (feet.IsEmpty) return;
        int Tip(FootPlant plant)
        {
            if (overrides!=null)
                foreach (var custom in overrides)
                    if (StringComparer.OrdinalIgnoreCase.Equals(custom.Bone,plant.Bone)) return -1;
            if (plant.Weight<=0 || !root!.NodesByName.TryGetValue(plant.Bone,out int tip)) return -1;
            int mid=root.Parents[tip];
            return mid<0 || root.Parents[mid]<0 ? -1 : tip;
        }
        if (feet.Length==1)
        {
            int tip=Tip(feet[0]);
            if (tip>=0) Plant(owner,game,feet[0],tip,inverse,modelScale);
            return;
        }

        // Controllers allow sixteen feet. Keep order for overlapping IK chains.
        Span<int> tips=feet.Length<=16 ? stackalloc int[feet.Length] : new int[feet.Length];
        var requests=ArrayPool<RaycastRequest>.Shared.Rent(feet.Length);
        var hits=ArrayPool<PhysicsHit>.Shared.Rent(feet.Length);
        try
        {
            int count=0;
            for (int i=0;i<feet.Length;i++)
            {
                var plant=feet[i];
                int tip=tips[i]=Tip(plant);
                if (tip<0) continue;
                float probe=plant.Probe*(modelScale??1), height=plant.FootHeight*(modelScale??1);
                if (!(probe>0)) { tips[i]=-1; continue; }
                var point=Vector3.Transform(frameNodeWorld[tip].Translation,owner.World);
                requests[count++]=new(point+Vector3.UnitY*probe,-Vector3.UnitY,probe*2+height,plant.Layers,false,owner);
            }
            Physics.RaycastBatch(game.Scene,requests.AsSpan(0,count),hits);
            int index=0;
            for (int i=0;i<feet.Length;i++)
            {
                if (tips[i]<0) continue;
                Plant(owner,game,feet[i],tips[i],inverse,modelScale,requests[index].Origin,hits[index]);
                index++;
            }
        }
        finally
        {
            ArrayPool<RaycastRequest>.Shared.Return(requests,clearArray:true);
            ArrayPool<PhysicsHit>.Shared.Return(hits,clearArray:true);
        }
    }

    void Plant(GameObject owner,PlaySession game,FootPlant plant,int tip,Matrix4x4 inverse,float? modelScale,
        Vector3? plannedOrigin=null,PhysicsHit hit=default)
    {
        int mid=root!.Parents[tip];
        int hip=root.Parents[mid];
        var a=frameNodeWorld[hip];
        var b=frameNodeWorld[mid];
        var c=frameNodeWorld[tip];
        var point=Vector3.Transform(c.Translation,owner.World);
        float probe=plant.Probe*(modelScale??1), height=plant.FootHeight*(modelScale??1);
        if (!(probe>0)) return;
        var origin=point+Vector3.UnitY*probe;
        // An earlier solver may have moved this tip. Probe its updated position.
        if (plannedOrigin!=origin)
            Physics.RaycastIgnoring(game.Scene,origin,-Vector3.UnitY,out hit,probe*2+height,plant.Layers,false,owner);
        if (hit.Object==null || hit.Normal.Y<.35f) return;
        var contact=hit.Point+Vector3.UnitY*height;
        float weight=plant.Weight;
        if (modelScale.HasValue)
        {
            // Fade out as the foot lifts, so a step or jump is not pinned.
            float t=Math.Clamp(((point.Y-contact.Y)/probe-.15f)/.85f,0,1);
            weight*=1-t*t*(3-2*t);
            if (weight<=1e-4f) return;
        }
        var target=Vector3.Transform(contact,inverse);
        var normal=Vector3.TransformNormal(hit.Normal,inverse);
        var align=FromToRotation(Vector3.TransformNormal(Vector3.UnitY,inverse),normal);
        Quaternion? angle=Matrix4x4.Decompose(c,out _,out var rot,out _) ? align*rot : null;
        var pole=b.Translation+(b.Translation-(a.Translation+c.Translation)*.5f)*2;
        SolveTwoBoneIk(ref a,ref b,ref c,target,pole,angle,weight);
        PropagateBoneDelta(hip,frameNodeWorld[hip],a,mid);
        PropagateBoneDelta(mid,frameNodeWorld[mid],b,tip);
        PropagateBoneDelta(tip,frameNodeWorld[tip],c);
    }

    void SimulateChains(GameObject owner,PlaySession? game,RigDynamics rig,float dt,Matrix4x4 inverse)
    {
        // Integrate in world coordinates to preserve inertia when the actor turns or moves.
        dt=Math.Min(.1f,dt);
        int steps=Math.Clamp((int)Math.Ceiling(120*dt),1,12);
        float h=dt/steps;
        var copy=originalPose??=new Matrix4x4[frameNodeWorld.Length];
        Array.Copy(frameNodeWorld,copy,copy.Length);
        particles??=[];
        (cloth??=new(StringComparer.Ordinal)).Clear();
        foreach(var s in rig.Springs)
        {
            if(!root!.NodesByName.TryGetValue(s.Bone,out int tip)) continue;
            int parent=s.LocalTail==null?root.Parents[tip]:tip;
            if(parent<0) continue;
            var old=frameNodeWorld[parent];
            var pivot=Vector3.Transform(old.Translation,owner.World);
            var localTip=s.LocalTail is {} tail ? new Vector3(tail.X,tail.Y,tail.Z) : Vector3.Zero;
            var endpoint=Vector3.Transform(localTip,frameNodeWorld[tip]);
            var animated=Vector3.Transform(localTip,copy[tip]);
            var goal=Vector3.Transform(endpoint,owner.World);
            var rest=goal-pivot;
            float length=rest.Length();
            if(length<1e-5f) continue;
            if(!particles.TryGetValue(tip,out var p)) particles[tip]=p=new(goal);
            if(Vector3.Distance(p.Position,goal)>Math.Max(2,length*4)) { p.Position=goal; p.Velocity=default; }
            for(int step=0;step<steps;step++)
            {
                var before=p.Position;
                var force=(goal-p.Position)*s.Stiffness-Vector3.UnitY*s.Gravity;
                p.Velocity=(p.Velocity+force*h)*MathF.Exp(-s.Damping*h);
                p.Position+=p.Velocity*h;
                // Pair adjacent authored strands into a fabric row, using its animated bind separation.
                if(s.ClothGroup.Length>0 && cloth.TryGetValue(s.ClothGroup,out var neighbor))
                {
                    var side=p.Position-neighbor.Position;
                    float gap=side.Length();
                    if(gap>1e-6f)
                    {
                        float spacing=Vector3.TransformNormal(animated-neighbor.Bind,owner.World).Length();
                        p.Position-=side*((gap-spacing)/gap*.5f);
                    }
                }
                var dir=p.Position-pivot;
                if(dir.LengthSquared()<1e-10f) dir=rest;
                float angle=MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(dir),rest/length),-1,1));
                float max=s.MaxAngle*MathF.PI/180;
                p.Position=pivot+(angle>max ? Vector3.Transform(rest,Quaternion.Slerp(Quaternion.Identity,
                    FromToRotation(rest,dir),max/angle)) : Vector3.Normalize(dir)*length);
                p.Velocity=(p.Position-before)/h;
            }
            if(game!=null && s.Radius>0 && Physics.SphereCast(game.Scene,pivot,s.Radius,p.Position-pivot,
                out var hit,length,-1,false,owner) && hit.Distance>0)
            {
                // Intersect the length sphere with the contact plane. Simply normalizing
                // the original hit vector would put the tip back inside the obstacle.
                var normal=hit.Normal;
                float along=Math.Clamp(Vector3.Dot(hit.Point-pivot,normal)+s.Radius+.001f,-length,length);
                var tangent=p.Position-pivot;
                float projection=Vector3.Dot(tangent,normal);
                if (projection<along)
                {
                    tangent-=normal*projection;
                    if (tangent.LengthSquared()<1e-9f)
                        tangent=Vector3.Cross(normal,MathF.Abs(normal.Y)<.9f ? Vector3.UnitY : Vector3.UnitZ);
                    p.Position=pivot+normal*along+Vector3.Normalize(tangent)*MathF.Sqrt(Math.Max(0,length*length-along*along));
                }
                p.Velocity-=hit.Normal*Math.Min(0,Vector3.Dot(p.Velocity,hit.Normal));
            }
            if(s.ClothGroup.Length>0) cloth[s.ClothGroup]=(p.Position,animated);
            var target=Vector3.Transform(p.Position,inverse);
            var turn=FromToRotation(endpoint-old.Translation,target-old.Translation);
            PropagateBoneDelta(parent,old,old*Around(old.Translation,turn));
        }
    }
    Dictionary<string,(Vector3 Position,Vector3 Bind)>? cloth;
}
