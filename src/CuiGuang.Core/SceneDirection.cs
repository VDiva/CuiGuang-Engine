using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

public partial class Scene
{
    // Shared by snapshots until an edit replaces a record. Never keep live component
    // references in here: undo, queue snapshots and the render thread share data.
    public SceneDirection Direction { get; set; } = new();
}

public sealed record SceneDirection
{
    public ImmutableArray<ShotKey> Shots { get; init; } = [];
    public ImmutableArray<ShotJob> Jobs { get; init; } = [];
    public ImmutableArray<LevelVariant> Variants { get; init; } = [];
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal ImmutableDictionary<string,JsonElement>? VariantBlocks { get; init; }
    public ImmutableArray<ScatterRule> Scatter { get; init; } = [];
    [JsonIgnore] public bool Empty => Shots.IsEmpty && Jobs.IsEmpty && Variants.IsEmpty && Scatter.IsEmpty;

    public static Guid Bind(GameObject node) => node.CollaborationId==Guid.Empty ?
        node.CollaborationId=Guid.NewGuid() : node.CollaborationId;
    public static Guid Bind(Component part) => part.CollaborationId==Guid.Empty ?
        part.CollaborationId=Guid.NewGuid() : part.CollaborationId;
    public static GameObject? Resolve(Scene scene,Guid id)
    {
        if(id==Guid.Empty) return null;
        GameObject? found=null;
        foreach(var item in scene.Objects)
            if(item.CollaborationId==id)
            {
                if(found!=null) return null;
                found=item;
            }
        return found;
    }

    internal static SceneDirection Read(JsonElement json,JsonSerializerOptions options)
    {
        var d=json.Deserialize<SceneDirection>(options) ?? throw new InvalidDataException("布景数据为空。");
        if(d.Shots.IsDefault || d.Jobs.IsDefault || d.Scatter.IsDefault || d.Variants.IsDefault ||
           d.Shots.Length>4096 || d.Jobs.Length>128 || d.Variants.Length>128 || d.Scatter.Length>10000 ||
           d.Variants.Any(v=>v==null || string.IsNullOrWhiteSpace(v.Name) || v.Data.ValueKind!=JsonValueKind.Object) ||
           d.Scatter.Any(r=>r==null || r.Group==Guid.Empty || r.Instances.IsDefault || r.Sources.IsDefault ||
                             r.Exclude.IsDefault || r.Instances.Any(i=>i==null) || r.Sources.Any(s=>s==null)))
            throw new InvalidDataException("布景数据无效。");
        float last=-1;
        foreach(var key in d.Shots)
        {
            if(key==null || key.Camera==Guid.Empty || !(key.Seconds>last && key.Seconds>=0 && key.Seconds<=86400) ||
                !(key.Blend>=0 && key.Blend<=3600)) throw new InvalidDataException("镜头轨无效。");
            last=key.Seconds;
        }
        foreach(var j in d.Jobs) (j ?? throw new InvalidDataException("输出任务为空。")).Validate();
        return d;
    }
}

public sealed record LevelVariant(string Name,JsonElement Data);
public sealed record ScatterSource(Guid Id,int Weight);
public sealed record ScatterInstance(Guid Id,Guid Source,int Candidate,bool Locked);
public sealed record ScatterRule(Guid Group,Guid Center,Guid Path,int Line,ImmutableArray<ScatterSource> Sources,
    ImmutableArray<Guid> Exclude,int Count,int Seed,float Spacing,float Radius,float Variation,bool Ground,bool Rotate,
    ImmutableArray<ScatterInstance> Instances);

/// <summary>Inclusive frame range. Restart from zero when rendering subranges so simulation and temporal history match.</summary>
public sealed record ShotJob(int Start,int End,int Fps=30,int Width=1920,int Height=1080,
    int PhysicsWarmup=30,int HistoryWarmup=8,int Samples=1,int Retries=1)
{
    public void Validate()
    {
        if(Start<0 || End<Start || End>216000 || Fps is <1 or >120 || Width is <32 or >7680 ||
           Height is <32 or >4320 || Width*Height>16777216 || PhysicsWarmup is <0 or >3600 ||
           HistoryWarmup is <0 or >256 || Samples is <1 or >16 || Retries is <0 or >5)
            throw new InvalidDataException("输出区间、分辨率、预热、采样或重试参数无效。");
    }
}

public sealed record ShotKey(float Seconds,Guid Camera,float Blend,float FocalLength,float FStop,
    float FocusDistance,float Exposure,Guid FocusTarget,string TargetName,float FocusOffset,float SensorHeight,
    bool Cine=true);
public readonly record struct ShotSample(GameObject Camera,bool HardCut);

/// <summary>Consecutive keys on a single camera interpolate lens settings. A change of camera starts a new shot.</summary>
public static class ShotTrack
{
    public static void Key(Scene scene,GameObject camera,float seconds,float blend=0)
    {
        if(!scene.Objects.Contains(camera) || !World.IsCamera(camera) || !(seconds>=0 && seconds<=86400) ||
           !(blend>=0 && blend<=3600)) throw new ArgumentException("请选中场景中的摄像机并设置有效的镜头时间。");
        var lens=camera.Get<CineCameraComponent>();
        var focus=lens?.FocusTarget ?? "";
        var matches=scene.Objects.Where(o=>focus.Length>0 && o.Name==focus).Take(2).ToArray();
        if(focus.Length>0 && matches.Length!=1) throw new InvalidDataException("对焦目标不存在或重名。");
        var fov=Math.Clamp(camera.Get<CameraComponent>()?.FieldOfView ?? FlyCamera.Fov/GameObject.Rad,1,179);
        var key=new ShotKey(seconds,SceneDirection.Bind(camera),blend,
            lens?.Focal ?? 12/MathF.Tan(.5f*fov*GameObject.Rad),lens?.Aperture ?? 2.8f,lens?.FocusDistance ?? 6,
            lens?.ExposureCompensation ?? 0,matches.Length==1 ? SceneDirection.Bind(matches[0]):Guid.Empty,
            focus,lens?.FocusOffset ?? 0,lens?.Gate ?? 24,lens!=null);
        var keys=scene.Direction.Shots.Where(k=>MathF.Abs(k.Seconds-seconds)>.00001f).Append(key).OrderBy(k=>k.Seconds).ToImmutableArray();
        if(keys.Length>4096) throw new InvalidOperationException("镜头关键帧数量超过 4096。");
        scene.Direction=scene.Direction with { Shots=keys };
    }

    public static ShotSample Evaluate(Scene scene,float seconds,float previousSeconds=-1)
    {
        var keys=scene.Direction.Shots;
        if(keys.IsEmpty) return new(World.FindMainCamera(scene) ?? throw new InvalidDataException("缺少主摄像机。"),false);
        int i=0;
        bool cut=seconds<previousSeconds;
        while(i+1<keys.Length && keys[i+1].Seconds<=seconds+.000001f)
        {
            i++;
            cut|=keys[i].Camera!=keys[i-1].Camera && keys[i].Blend==0 &&
                 (previousSeconds<0 ? Math.Abs(seconds-keys[i].Seconds)<.00001f : keys[i].Seconds>previousSeconds+.000001f);
        }
        GameObject Camera(ShotKey k) => SceneDirection.Resolve(scene,k.Camera) is {} camera && World.IsCamera(camera)
            ? camera : throw new InvalidDataException($"镜头 {k.Seconds:0.###} 秒的摄像机已丢失。");
        var a=keys[i];
        var source=Camera(a);
        var result=source.Clone();
        // A sample is a detached virtual camera. Stable identity keeps exposure,
        // focus and TAA history through continuous frames and blended transitions.
        result.RenderIdentity=World.FindMainCamera(scene)?.RenderIdentity ?? source.RenderIdentity;
        void Orient(Quaternion orientation)
        {
            if(result.Get<CameraComponent>()!=null) result.WorldRotation=orientation;
            else
            {
                var e=GameObject.ToEulerDegrees(orientation);
                result.Rotation=new(e.X,-e.Y,e.Z);
            }
        }
        result.WorldPosition=source.WorldPosition;
        Orient(World.ViewRotation(source));
        var b=a;
        float f=0;
        float length=i>0 && keys[i-1].Camera!=a.Camera ? a.Blend : 0;
        if(i+1<keys.Length)length=Math.Min(length,(keys[i+1].Seconds-a.Seconds)*(keys[i+1].Camera==a.Camera ? .5f : 1));
        bool crossing=length>0 && seconds<a.Seconds+length;
        if(crossing)
        {
            b=a; a=keys[i-1];
            var from=Camera(a);
            f=Math.Clamp((seconds-b.Seconds)/length,0,1);
            f=f*f*(3-2*f);
            Orient(Quaternion.Slerp(World.ViewRotation(from),World.ViewRotation(source),f));
            result.WorldPosition=Vector3.Lerp(from.WorldPosition,source.WorldPosition,f);
        }
        else if(i+1<keys.Length && keys[i+1].Camera==a.Camera)
        {
            b=keys[i+1];
            float start=a.Seconds+length;
            f=Math.Clamp((seconds-start)/(b.Seconds-start),0,1);
        }
        float Mix(float x,float y)=>x+(y-x)*f;
        float focal=Mix(a.FocalLength,b.FocalLength);
        float gate=Mix(a.SensorHeight,b.SensorHeight);
        if(a.Cine || b.Cine)
        {
            var cine=result.Get<CineCameraComponent>() ?? result.Add(new CineCameraComponent());
            cine.FocalLength=focal; cine.SensorHeight=gate; cine.FStop=Mix(a.FStop,b.FStop);
            cine.ExposureCompensation=Mix(a.Exposure,b.Exposure);
            var fly=new FlyCamera(); fly.Match(result);
            float Distance(ShotKey k)
            {
                if(k.FocusTarget==Guid.Empty) return k.FocusDistance+k.FocusOffset;
                var target=SceneDirection.Resolve(scene,k.FocusTarget) ?? throw new InvalidDataException($"对焦目标「{k.TargetName}」丢失。");
                float z=-Vector3.Transform(target.WorldPosition,fly.View).Z;
                return (z>.01f ? z : k.FocusDistance)+k.FocusOffset;
            }
            cine.FocusDistance=Mix(Distance(a),Distance(b));
            cine.FocusOffset=0; cine.FocusTarget="";
        }
        else if(result.Get<CameraComponent>() is {} cam) cam.FieldOfView=2*MathF.Atan(.5f*gate/focal)/GameObject.Rad;
        return new(result,cut);
    }
}
