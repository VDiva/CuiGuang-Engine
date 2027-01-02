using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

/// <summary>One world-aligned, GPU-simulated air domain centred on its owner. Size is in metres.</summary>
public sealed class AirFlowComponent : VisualComponent
{
    public Vector3 Size { get; set; } = new(12,8,10);
    public float Dissipation { get; set; } = .55f;
    public float Vorticity { get; set; } = .85f;
    public float Drive { get; set; } = 8;
    public float FabricFeedback { get; set; } = .65f;
    public int PressureIterations { get; set; } = 6;
    public bool Collide { get; set; } = true;
    internal AirExchange Exchange = new();
    internal Vector3 Extent => float.IsFinite(Size.LengthSquared())
        ? Vector3.Clamp(Vector3.Abs(Size),new(2),new(250)) : new(12,8,10);
    [JsonIgnore] public bool HasVelocity => Exchange.Ready;
    /// <summary>Last completed GPU field. Returns false outside the domain or before the first readback.</summary>
    public bool TryGetVelocity(Vector3 position,out Vector3 velocity) => Exchange.TrySample(position,out velocity);
    public override void ResetRuntimeState() => Exchange=new();
    // Render snapshots transport the exchange, ordinary clones get a fresh one.
    internal override VisualComponent RenderCopy() => (AirFlowComponent)MemberwiseClone();
}

/// <summary>Only completed grids cross the simulation/render thread boundary. No GPU handles here.</summary>
internal sealed class AirExchange
{
    internal const int Side=24, Count=Side*Side*Side;
    readonly object gate=new();
    Vector4[]? field, impulses;
    Vector3 minimum, inverseCell;
    bool pending;
    internal bool Ready { get { lock(gate) return this.field!=null; } }

    internal void Reset()
    {
        lock(gate) {field=null;pending=false;}
    }

    // Return the retired buffer to the renderer for reuse on the next transfer.
    internal Vector4[] Publish(Vector4[] next,Vector3 origin,Vector3 extent)
    {
        lock(gate)
        {
            var previous=field;
            field=next;
            minimum=origin;
            inverseCell=new Vector3(Side)/extent;
            return previous??new Vector4[Count];
        }
    }
    static int Index(int x,int y,int z) => (z*Side+y)*Side+x;
    static bool Inside(Vector3 p) => p.X>=0 && p.Y>=0 && p.Z>=0 && p.X<Side && p.Y<Side && p.Z<Side;
    static Vector3 Mix(Vector4 a,Vector4 b,float t) => Vector3.Lerp(new(a.X,a.Y,a.Z),new(b.X,b.Y,b.Z),t);
    internal bool TrySample(Vector3 position,out Vector3 value)
    {
        value=default;
        lock(gate)
        {
            var p=(position-minimum)*inverseCell;
            if (field==null || !Inside(p)) return false;
            if (field[Index((int)p.X,(int)p.Y,(int)p.Z)].W<0) return true;
            p=Vector3.Clamp(p-new Vector3(.5f),Vector3.Zero,new(Side-1));
            int x=Math.Min((int)p.X,Side-2),y=Math.Min((int)p.Y,Side-2),z=Math.Min((int)p.Z,Side-2);
            var w=p-new Vector3(x,y,z);
            int i=Index(x,y,z),j=i+Side*Side;
            var a=Vector3.Lerp(Mix(field[i],field[i+1],w.X),Mix(field[i+Side],field[i+Side+1],w.X),w.Y);
            var b=Vector3.Lerp(Mix(field[j],field[j+1],w.X),Mix(field[j+Side],field[j+Side+1],w.X),w.Y);
            value=Vector3.Lerp(a,b,w.Z);
            if (!float.IsFinite(value.LengthSquared())) value=default;
            return true;
        }
    }

    // The exchange accumulates impulses across substeps and dropped display
    // frames. Deposit to neighbouring voxels to avoid a jumping wake.
    internal void React(Vector3 position,Vector3 delta,float area)
    {
        lock(gate)
        {
            var p=(position-minimum)*inverseCell;
            if (field==null || !Inside(p) || !(area>0) || !float.IsFinite(delta.LengthSquared())) return;
            impulses??=new Vector4[Count];
            if (!pending) {Array.Clear(impulses);pending=true;}
            p=Vector3.Clamp(p-new Vector3(.5f),Vector3.Zero,new(Side-1));
            int x=Math.Min((int)p.X,Side-2),y=Math.Min((int)p.Y,Side-2),z=Math.Min((int)p.Z,Side-2);
            var t=p-new Vector3(x,y,z);
            // Light fabric areal mass / air mass per cell (kg/m² and kg/m³).
            var impulse=new Vector4(delta,1)*(.16f/1.2f*area*inverseCell.X*inverseCell.Y*inverseCell.Z);
            for(int dz=0;dz<=1;dz++)
            for(int dy=0;dy<=1;dy++)
            {
                var line=impulse*((dz==0?1-t.Z:t.Z)*(dy==0?1-t.Y:t.Y));
                int i=Index(x,y+dy,z+dz);
                impulses[i]+=line*(1-t.X);
                impulses[i+1]+=line*t.X;
            }
        }
    }
    internal bool Drain(Vector4[] destination)
    {
        lock(gate)
        {
            if (!pending) return false;
            impulses!.CopyTo(destination,0);
            pending=false;
            return true;
        }
    }
}
