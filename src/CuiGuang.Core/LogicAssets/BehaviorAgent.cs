using System.Numerics;
using CuiGuang.Gameplay;

namespace CuiGuang.Core;

public sealed partial class PlaySession
{
    internal readonly record struct Noise(Vector3 Position, float Radius, float At, GameObject? Source);
    readonly Queue<Noise> noises = new();
    /// <summary>Emit a gameplay cue independently of output volume. The nearest audible recent cue wins.</summary>
    public void ReportNoise(Vector3 position, float radius, GameObject? source = null)
    {
        if (!float.IsFinite(position.LengthSquared()) || !(radius > 0 && float.IsFinite(radius)))
            throw new ArgumentException("需要有效的声源位置和正数半径。");
        if (noises.Count >= 128) noises.Dequeue();
        noises.Enqueue(new(position,radius,Elapsed,source));
    }

    internal bool Hear(GameObject listener,string filter,float range,float maxAge,out Noise heard)
    {
        heard=default;
        float nearest=range;
        foreach (var sound in noises)
        {
            if (Elapsed-sound.At > maxAge || sound.Source==listener || filter.Length!=0 && sound.Source?.Name!=filter) continue;
            if (sound.Source!=null && !Scene.Objects.Contains(sound.Source)) continue;
            float d=Vector3.Distance(listener.WorldPosition,sound.Position);
            if (d<=sound.Radius && d<=nearest) { nearest=d; heard=sound; }
        }
        return heard.Radius>0;
    }
}

public sealed partial class BehaviorAsset
{
    /// <summary>Reactive example. Keep the last known position private to the guard, even when the target moves.</summary>
    public static BehaviorAsset Guard(string target="玩家",string patrol="巡逻点1,巡逻点2") => new()
    {
        Interval=.1f,
        Root=new() { Op=BehaviorOp.Selector, Children=[
            new() { Op=BehaviorOp.Sequence, Children=[
                new() { Op=BehaviorOp.See, Target=target, Value=12 },
                new() { Op=BehaviorOp.Selector, Children=[
                    new() { Op=BehaviorOp.Sequence, Children=[
                        new() { Op=BehaviorOp.InRange, Target=target, Value=1.6f },
                        new() { Op=BehaviorOp.Stop },
                        new() { Op=BehaviorOp.Set, Key="Attack",Value=1 }
                    ] },
                    new() { Op=BehaviorOp.Sequence, Children=[
                        new() { Op=BehaviorOp.Set, Key="Attack", Value=0 },
                        new() { Op=BehaviorOp.Chase, Value=4 }
                    ] }
                ] }
            ] },
            new() { Op=BehaviorOp.Sequence, Children=[
                new() { Op=BehaviorOp.Set, Key="Attack",Value=0 },
                new() { Op=BehaviorOp.Hear, Value=9 },
                new() { Op=BehaviorOp.Investigate, Value=3 }
            ] },
            new() { Op=BehaviorOp.Investigate, Value=3 },
            new() { Op=BehaviorOp.ReturnHome, Value=2 },
            new() { Op=BehaviorOp.Patrol, Target=patrol, Value=1.5f }
        ] }
    };
}

/// <summary>Per-instance sensing, memory, navigation and the last evaluated branch. Never serialized into the template.</summary>
public sealed class BehaviorAgent
{
    public readonly record struct Visit(int Id,BehaviorOp Operation,NodeResult Result);
    readonly List<Visit> trace=[];
    readonly Dictionary<BehaviorStep,(string[] Names,int Next)> routes=[];
    readonly GameObject owner;
    readonly BehaviorAsset config;
    readonly Dictionary<string,float> board;
    readonly Vector3 home;
    NavAgentComponent? fallback;
    NavAgentComponent? agent;
    GameObject? destinationObject;
    Vector3? goal;
    float speed;
    bool alerted;
    float seenAt=float.NegativeInfinity;
    public bool ControlsMotion { get; }
    public IReadOnlyList<Visit> Trace => trace;
    public IReadOnlyList<Vector3> Path => goal.HasValue && agent!=null ? agent.RemainingPath : [];
    public Vector3? Destination => goal;
    public Vector3? LastKnownPosition {get; private set;}
    public string LastTarget {get; private set;}="";
    public string Reason {get; private set;}="";
    public float Sight {get; private set;}
    public float Reach {get; private set;}
    public float Hearing {get; private set;}
    public float ViewAngle => config.ViewAngle;
    public Vector3 Forward
    {
        get
        {
            var forward=Vector3.TransformNormal(-Vector3.UnitZ,owner.World);
            forward.Y=0;
            return forward.LengthSquared()>1e-8f ? Vector3.Normalize(forward) : -Vector3.UnitZ;
        }
    }
    internal BehaviorAgent(GameObject actor,BehaviorAsset asset,Dictionary<string,float> values)
    {
        (owner,config,board,home)=(actor,asset,values,actor.WorldPosition);
        bool moves=false;
        void Index(BehaviorStep n)
        {
            if (n.Op is BehaviorOp.Chase or BehaviorOp.Investigate or BehaviorOp.Patrol or BehaviorOp.ReturnHome or BehaviorOp.Stop) moves=true;
            if (n.Op==BehaviorOp.InRange) Reach=Math.Max(Reach,n.Value);
            if (n.Op==BehaviorOp.Hear) Hearing=Math.Max(Hearing,n.Value);
            if (n.Op==BehaviorOp.See) Sight=Math.Max(Sight,n.Value);
            if (n.Op==BehaviorOp.Patrol)
                routes[n]=(n.Target.Split([',','，'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries),0);
            foreach (var child in n.Children) Index(child);
        }
        asset.Validate();
        Index(asset.Root);
        ControlsMotion=moves;
    }

    internal void BeginTick()
    {
        trace.Clear();
        goal=null;
        Reason="";
        if (Hearing>0) board["Heard"]=0;
        if (Sight>0) board["Visible"]=0;
    }
    internal void Record(int id,BehaviorOp op,NodeResult result) => trace.Add(new(id,op,result));

    void Remember(Vector3 position,string name,float at)
    {
        LastKnownPosition=position;
        LastTarget=name;
        seenAt=at;
        alerted=true;
        board["LastX"]=position.X; board["LastY"]=position.Y; board["LastZ"]=position.Z;
    }

    static NodeResult Test(bool yes) => yes ? NodeResult.Success : NodeResult.Failure;

    internal NodeResult Evaluate(BehaviorStep step)
    {
        if (PlaySession.Current is not {} session) return NodeResult.Failure;
        var pos=owner.WorldPosition;
        var target=step.Target.Length>0 && step.Op is BehaviorOp.See or BehaviorOp.Chase or BehaviorOp.InRange
            ? session.Find(step.Target) : null;
        if (target?.ActiveInHierarchy!=true || target==owner) target=null;
        var delta=target==null ? default : target.WorldPosition-pos;
        switch (step.Op)
        {
            case BehaviorOp.See:
                if (target==null) { Reason="目标不存在或已禁用"; return NodeResult.Failure; }
                float distance=delta.Length();
                board["Distance"]=distance;
                if (distance>step.Value) { Reason="目标超出视距"; return NodeResult.Failure; }
                var flat=new Vector3(delta.X,0,delta.Z);
                if (flat.LengthSquared()>1e-8f && Vector3.Dot(Vector3.Normalize(flat),Forward)<MathF.Cos(ViewAngle*MathF.PI/360))
                { Reason="目标在视野外"; return NodeResult.Failure; }
                if (Physics.RaycastIgnoring(session.Scene,pos+Vector3.UnitY*config.EyeHeight,delta,out var hit,
                    distance,config.ObstacleLayers,false,owner) && !Physics.InIgnoredHierarchy(hit.Object,target))
                { Reason="视线被遮挡  ·  "+hit.Object?.Name; return NodeResult.Failure; }
                Remember(target.WorldPosition,target.Name,session.Elapsed);
                board["Visible"]=1;
                Reason="视野命中  ·  "+target.Name;
                return NodeResult.Success;
            case BehaviorOp.Hear:
                if (!session.Hear(owner,step.Target,step.Value,Math.Max(config.Interval,.1f)+.0001f,out var sound)
                    || sound.At<seenAt) return NodeResult.Failure;
                Remember(sound.Position,sound.Source?.Name ?? "声源",sound.At);
                board["Heard"]=1;
                Reason="听到声音  ·  "+LastTarget;
                return NodeResult.Success;
            case BehaviorOp.InRange:
                bool inside=target!=null && delta.LengthSquared()<=step.Value*step.Value;
                if (inside) Reason="进入攻击范围  ·  "+target!.Name;
                return Test(inside);
            case BehaviorOp.Chase:
                target??=step.Target.Length==0 ? session.Find(LastTarget) : null;
                if (target==null || !target.ActiveInHierarchy) return NodeResult.Failure;
                alerted=true;
                return Navigate(target.WorldPosition,target,step.Value);
            case BehaviorOp.ReturnHome:
                if (!alerted) return NodeResult.Failure;
                if (Navigate(home,null,step.Value)==NodeResult.Running) return NodeResult.Running;
                alerted=false; LastKnownPosition=null; LastTarget="";
                return NodeResult.Success;
            case BehaviorOp.Patrol:
                var (names,index)=routes[step];
                for (int i=0;i<names.Length;i++,index=(index+1)%names.Length)
                {
                    if (session.Find(names[index]) is not {ActiveInHierarchy:true} point) continue;
                    bool reached=Navigate(point.WorldPosition,point,step.Value)==NodeResult.Success;
                    routes[step]=(names,reached ? (index+1)%names.Length : index);
                    board["Waypoint"]=index;
                    return NodeResult.Running;
                }
                Reason="缺少可用巡逻点";
                return NodeResult.Failure;
            case BehaviorOp.Investigate:
                if (LastKnownPosition is not {} known || session.Elapsed-seenAt>config.MemorySeconds) return NodeResult.Failure;
                return Navigate(known,null,step.Value);
            case BehaviorOp.Stop:
                goal=null;
                return NodeResult.Success;
            default: return NodeResult.Failure;
        }
    }

    NodeResult Navigate(Vector3 destination,GameObject? target,float unitsPerSecond)
    {
        agent=owner.Get<NavAgentComponent>() ?? (fallback??=new() { StopDistance=.18f });
        var diff=destination-owner.WorldPosition;
        if (agent.NavMesh is not {NodeCount:>0}) diff.Y=0;
        if (diff.Length()<=Math.Max(0,agent.StopDistance)+.001f) { goal=null; return NodeResult.Success; }
        (goal,destinationObject,speed)=(destination,target,unitsPerSecond);
        return NodeResult.Running;
    }
    internal void Move(float dt)
    {
        if (goal is not {} point || agent==null || PlaySession.Current is not {} game || dt<=0) return;
        var start=owner.WorldPosition;
        agent.AdvanceTo(game,owner,destinationObject,point,dt,speed);
        var travel=owner.WorldPosition-start;
        if (travel.X*travel.X+travel.Z*travel.Z<1e-8f) return;
        if (owner.Parent!=null && Matrix4x4.Invert(owner.Parent.World,out var inv)) travel=Vector3.TransformNormal(travel,inv);
        var angles=owner.Rotation;
        angles.Y=MathF.Atan2(-travel.X,-travel.Z)*180/MathF.PI;
        owner.Rotation=angles;
    }
}
