using System.IO;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using static CuiGuang.PlayKit.Physics.WorkshopWorld;

namespace CuiGuang.PlayKit.Physics;

internal sealed record ViewState(float Yaw=.28f, float Pitch=.57f, float Distance=34,
    bool Following=false, bool Paused=false);

internal sealed record MotionState(Vector3 Position, Quaternion Orientation, Vector3 Linear, Vector3 Angular)
{
    internal static MotionState Capture(Part part) =>
        new(part.Position,part.Rotation,part.Body.Velocity.Linear,part.Body.Velocity.Angular);

    internal void Validate()
    {
        if (!(Position.LengthSquared() <= 1e6f && Linear.LengthSquared() <= 1e6f &&
              Angular.LengthSquared() <= 1e8f && Math.Abs(Orientation.LengthSquared()-1)<.001f))
            throw new InvalidDataException("物理资源包含无效的刚体姿态或速度");
    }
    internal void Apply(Part part)
    {
        part.Body.Pose = new(Position,Quaternion.Normalize(Orientation));
        part.Body.Velocity.Linear=Linear;
        part.Body.Velocity.Angular=Angular;
        part.Body.UpdateBounds();
    }
}

internal sealed record LoosePart(Role Kind, Form Shape, Vector3 Size, uint Tint, MotionState Motion);

internal sealed record PhysicsAsset(int Version, ViewState View, bool Lever, bool ChestOpen, bool Wind,
    float Seconds, float PressHold, float Steering, int Fractured, MotionState[] Rig, LoosePart[] Items)
{
    static readonly JsonSerializerOptions Json=new()
    {
        IncludeFields=true, IgnoreReadOnlyProperties=true, WriteIndented=true,
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,
        Converters={new JsonStringEnumConverter()}
    };
    void Validate()
    {
        if(this is not {Version:1,View:{Pitch:>=.08f and <=1.53f,Distance:>=4 and <=58},
            Rig.Length:>0 and <=Budget, Items.Length:<=Budget, Seconds:>=0 and <=1e8f,
            PressHold:>=0 and <=.31f,Steering:>=-.54f and <=.54f,Fractured:>=0} ||
            !float.IsFinite(View.Yaw) || Rig.Any(m=>m==null) ||
            Items.Any(i=>i?.Motion==null))
            throw new InvalidDataException("不支持的物理资源版本或场景参数无效");
        foreach(var pose in Rig) pose.Validate();
        foreach(var prop in Items) prop.Motion.Validate();
    }

    public static PhysicsAsset Read(string path)
    {
        using var file=File.OpenRead(path);
        if(file.Length is 0 or > 2*1024*1024)
            throw new InvalidDataException("物理资源为空或超过 2 MiB");
        try
        {
            var asset=JsonSerializer.Deserialize<PhysicsAsset>(file,Json) ??
                throw new InvalidDataException("物理资源缺少场景数据");
            asset.Validate();
            return asset;
        }
        catch(JsonException ex)
        {
            throw new InvalidDataException("无法读取物理资源，请检查文件格式",ex);
        }
    }

    public void Write(string path,bool overwrite)
    {
        Validate();
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                JsonSerializer.Serialize(file,this,Json);
            File.Move(temp,path,overwrite);
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }
}

public sealed partial class WorkshopWorld
{
    // The v1 rig has fixed named slots and topology. Solver body handles are never persisted.
    IEnumerable<Part> RigParts()
    {
        yield return Door;
        yield return Lid;
        yield return Platform;
        foreach(var (part,_) in vehicle) yield return part;
        yield return chain[0].A;
        foreach(var link in chain) yield return link.B;
        foreach(var node in sheet) if(node.Draggable) yield return node;
    }

    static bool Loose(Part p) => p.Kind is Role.Crate or Role.Shard or Role.Brick;

    internal PhysicsAsset Capture(ViewState view) =>
        new(1,view,Lever,ChestOpen,Wind,seconds,pressHold,steering,Fractured,
            RigParts().Select(MotionState.Capture).ToArray(),
            Parts.Where(Loose).OrderBy(p=>p.Kind).ThenBy(p=>p.Shape)
                .ThenBy(p=>p.Position.X).ThenBy(p=>p.Position.Y).ThenBy(p=>p.Position.Z)
                .Select(p=>new LoosePart(p.Kind,p.Shape,p.Size,p.Tint,MotionState.Capture(p))).ToArray());

    internal static WorkshopWorld Restore(PhysicsAsset asset)
    {
        var result=new WorkshopWorld();
        try
        {
            result.LoadState(asset);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    void LoadState(PhysicsAsset asset)
    {
        var rig=RigParts().ToArray();
        if(asset.Rig.Length!=rig.Length || asset.Items.Length+Parts.Count(p=>!Loose(p))>Budget)
            throw new InvalidDataException("物理资源的刚体数量不匹配");
        foreach(var part in Parts.Where(Loose).ToArray()) Dismantle(part,false);
        for(int i=0;i<rig.Length;i++) asset.Rig[i].Apply(rig[i]);
        foreach(var item in asset.Items)
        {
            var pos=item.Motion.Position;
            var size=item.Size;
            if(!(size.X is >=.1f and <=3 && size.Y is >=.1f and <=3 && size.Z is >=.1f and <=3) ||
               item.Tint>0xffffff)
                throw new InvalidDataException("物理资源中的物体尺寸、位置或颜色无效");
            var part=(item.Kind,item.Shape) switch
            {
                (Role.Crate,Form.Box)=>Box(Role.Crate,pos,size,2,item.Tint),
                (Role.Shard,Form.Box)=>Box(Role.Shard,pos,size,.25f,item.Tint),
                (Role.Brick,Form.Sphere or Form.Capsule or Form.Crystal)=>Spawn(item.Shape,pos)!,
                _=>throw new InvalidDataException("不支持的可放置物体")
            };
            item.Motion.Apply(part);
        }
        Lever=asset.Lever;
        ChestOpen=asset.ChestOpen;
        Wind=asset.Wind;
        seconds=asset.Seconds;
        steering=asset.Steering;
        pressHold=asset.PressHold;
        Fractured=asset.Fractured;
    }
}

public sealed partial class PhysicsPanel
{
    public bool IsDirty { get; private set; }

    public static void CreateAsset(string path)
    {
        using var initial=new WorkshopWorld();
        for(int i=0;i<4;i++) initial.Step();
        initial.Capture(new ViewState()).Write(path,overwrite:false);
    }

    public PhysicsPanel(string path) : this()
    {
        document=true;
        var asset=PhysicsAsset.Read(path);
        world=WorkshopWorld.Restore(asset);
        (yaw,pitch,distance,following,paused)=asset.View;
        try { BuildView(); }
        catch { Release(); throw; }
    }

    public void SaveAsset(string path)
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed,this);
        // The host may save a newly constructed default panel before its first Loaded event.
        if(world==null) Reset();
        var state=world!.Capture(new ViewState(yaw,pitch,distance,following,paused));
        state.Write(path,overwrite:true);
        suppressDrive=true;
        IsDirty=false;
    }
}
