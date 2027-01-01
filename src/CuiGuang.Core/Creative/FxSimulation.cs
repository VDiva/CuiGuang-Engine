using System.Numerics;

namespace CuiGuang.PlayKit.Effects;

public enum FxQuality { Low, Medium, High, Ultra }
public enum FxField { None, Swirl, Rolling, Grid }
public enum FxCollision { None, Bounce, Stick, Kill, Slide }
public enum FxInteraction { None, Attract, Repel, Flock, Fluid }

public sealed partial class FxEmitter
{
    internal FxEmitter Snapshot() => (FxEmitter)MemberwiseClone();
    public string Anchor { get; set; } = "";
    public string Bone { get; set; } = "";
    public float PathSeconds { get; set; } = 2;
    public bool PathLoop { get; set; }
    public float[]? PathPoints { get; set; }
    internal static readonly float[] DefaultPath = [-2,0,0, -1,2,0, 1,0,0, 2,1,0];

    // Catmull-Rom passes through each authored control point and can close
    // smoothly without requiring the artist to duplicate either endpoint.
    public Vector3 AlongPath(float birth)
    {
        float[] points = PathPoints ?? DefaultPath;
        int count = points.Length/3;
        if (count < 2) return default;
        float t = Math.Max(0,birth/PathSeconds);
        t = PathLoop ? (t-MathF.Floor(t))*count : Math.Min(t,1)*(count-1);
        int segment = (int)t;
        t -= segment;
        Vector3 Point(int n)
        {
            int k = 3*(PathLoop ? (n+count)%count : Math.Clamp(n,0,count-1));
            return new(points[k], points[k+1], points[k+2]);
        }
        var a=Point(segment-1); var b=Point(segment); var c=Point(segment+1); var d=Point(segment+2);
        return b+.5f*t*((c-a)+t*((2*a-5*b+4*c-d)+t*(3*(b-c)+d-a)));
    }
}

public sealed partial class FxMotion
{
    // Imported grids and target clouds are replaced as a whole when edited.
    internal FxMotion Snapshot() => (FxMotion)MemberwiseClone();
    public FxField Field { get; set; }
    public float WindInfluence { get; set; }
    public float CurrentInfluence { get; set; }
    public float FieldStrength { get; set; } = 1;
    public float FieldScale { get; set; } = 2;
    public int[]? FieldGrid { get; set; }
    public float[]? FieldData { get; set; }
    public float[]? Targets { get; set; }
    public float TargetScale { get; set; } = 1;
    public float GatherTime { get; set; } = .75f;
    public string TargetName { get; set; } = "";
    public FxCollision Collision { get; set; }
    public int MaxContacts { get; set; } = 4;
    public float Bounce { get; set; } = .55f;
    public float Friction { get; set; } = .1f;
    public int CollisionMask { get; set; } = -1;
    public FxInteraction Interaction { get; set; }
    public float NeighbourRadius { get; set; } = .35f;
    public float InteractionStrength { get; set; } = 1;
    public float Viscosity { get; set; } = .25f;

    public Vector3 FieldAt(Vector3 local)
    {
        Vector3 p = local/FieldScale;
        if (Field == FxField.Swirl) return new Vector3(-p.Z,.25f,p.X) / Math.Max(1,p.Length());
        if (Field == FxField.Rolling)
            return new Vector3(MathF.Sin(p.Y)+MathF.Cos(p.Z), MathF.Sin(p.Z)+MathF.Cos(p.X),
                MathF.Sin(p.X)+MathF.Cos(p.Y))*.5f;
        if (Field != FxField.Grid || FieldGrid is not { Length:3 } size || FieldData == null) return default;
        var values = FieldData;
        var q = Vector3.Clamp((p+Vector3.One)*.5f,Vector3.Zero,Vector3.One) *
            new Vector3(size[0]-1,size[1]-1,size[2]-1);
        int x=(int)q.X,y=(int)q.Y,z=(int)q.Z;
        Vector3 Sample(int i,int j,int k)
        {
            int n = 3*(Math.Min(i,size[0]-1)+size[0]*(Math.Min(j,size[1]-1)+size[1]*Math.Min(k,size[2]-1)));
            return new(values[n],values[n+1],values[n+2]);
        }
        Vector3 Slice(int k) => Vector3.Lerp(
            Vector3.Lerp(Sample(x,y,k),Sample(x+1,y,k),q.X-x),
            Vector3.Lerp(Sample(x,y+1,k),Sample(x+1,y+1,k),q.X-x),q.Y-y);
        return Vector3.Lerp(Slice(z),Slice(z+1),q.Z-z);
    }

    internal Vector3 Warp(Vector3 position, float seconds, float age, int id)
    {
        if (Field != FxField.None)
        {
            // Fixed midpoint integration. A seek and a continuous preview at
            // the same age must agree even when the display frame rate varies.
            int steps=Math.Clamp((int)(seconds*8)+1,1,16);
            float h = FieldStrength*seconds/steps;
            for(int i=0;i<steps;i++) position += FieldAt(position+FieldAt(position)*(.5f*h))*h;
        }
        if (Targets is { Length:>=3 } points)
        {
            int n=(int)((uint)id*2654435761u % (uint)(points.Length/3))*3;
            var target = new Vector3(points[n],points[n+1],points[n+2])*TargetScale;
            float f=Math.Clamp(age/Math.Max(.01f,GatherTime),0,1);
            position=Vector3.Lerp(position,target,f*f*(3-2*f));
        }
        return position;
    }
}

public sealed partial class FxOutput
{
    public float BeamX { get; set; }
    public float BeamY { get; set; } = 2;
    public float BeamZ { get; set; }
    public string BeamTarget { get; set; } = "";
    public float TailWidth { get; set; } = 1;
    public float Tiling { get; set; } = 1;
    public float Flow { get; set; }
    public float Density { get; set; } = 1.5f;
    public float Spin { get; set; } = .365f;
    public float LightRange { get; set; } = 2;
    public float LightPower { get; set; }
    public float ProjectDistance { get; set; }
    public float CullDistance { get; set; }
    public bool SortBackToFront { get; set; }
    public FxQuality MinQuality { get; set; }
    public float[]? MeshFaces { get; set; }
}

public sealed partial class FxGraph
{
    static void ValidateSimulation(FxEmitter emitter,FxMotion motion,FxOutput output)
    {
        static bool In(float n,float lo,float hi)=>n>=lo && n<=hi;
        static bool Points(float[]? p,int min,int max,int stride=3)=>p==null ||
            p.Length>=min && p.Length<=max && p.Length%stride==0 && p.All(x=>Math.Abs(x)<=10000);
        if (emitter.Anchor is not {Length:<=256} || emitter.Bone is not {Length:<=256} ||
            !In(emitter.PathSeconds,.01f,120) || !Points(emitter.PathPoints,6,384))
            throw new InvalidDataException("骨骼绑定或发射路径无效。");
        if (!Enum.IsDefined(motion.Field) || !In(motion.FieldScale,.01f,1000) ||
            !In(motion.WindInfluence,0,2) || !In(motion.CurrentInfluence,0,2) ||
            !In(motion.FieldStrength,-50,50) || motion.TargetName is not {Length:<=256} ||
            !Points(motion.Targets,3,3*16384) || !In(motion.TargetScale,.01f,100) || !In(motion.GatherTime,.01f,1))
            throw new InvalidDataException("向量场或吸附目标无效。");
        if (motion.Field==FxField.Grid || motion.FieldData!=null || motion.FieldGrid!=null)
        {
            if (motion.FieldGrid is not {Length:3} dims || !dims.All(n=>n is >=1 and <=64) ||
                motion.FieldData==null || motion.FieldData.Length != dims[0]*dims[1]*dims[2]*3 ||
                !motion.FieldData.All(n=>Math.Abs(n)<=100))
                throw new InvalidDataException("向量场网格数据无效。");
        }
        if (!Enum.IsDefined(motion.Collision) || !Enum.IsDefined(motion.Interaction) || motion.MaxContacts is <1 or >8 ||
            !In(motion.Bounce,0,1) || !In(motion.Friction,0,1) || !In(motion.NeighbourRadius,.01f,10) ||
            !In(motion.InteractionStrength,0,10) || !In(motion.Viscosity,0,1))
            throw new InvalidDataException("粒子碰撞或相互作用参数无效。");
        if (output.BeamTarget is not { Length:<=256 } || !In(output.BeamX,-500,500) ||
            !In(output.BeamY,-500,500) || !In(output.BeamZ,-500,500) || !In(output.TailWidth,0,3) ||
            !In(output.Tiling,.1f,64) || !In(output.Flow,-30,30) || !In(output.Spin,-30,30) ||
            !In(output.Density,.01f,15) || !In(output.LightRange,.01f,100) || !In(output.LightPower,0,100) ||
            !In(output.ProjectDistance,0,100) || !In(output.CullDistance,0,10000) || !Enum.IsDefined(output.MinQuality) ||
            !Points(output.MeshFaces,9,2048*9,9)) throw new InvalidDataException("粒子绘制或质量参数无效。");
    }
}
