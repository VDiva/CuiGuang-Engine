using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

/// <summary>Particle constraints on a non-skinned mesh. All distances and accelerations use world units.</summary>
public abstract class FabricComponent : GameComponent
{
    public int MeshIndex { get; set; }
    /// <summary>Comma-separated companion mesh slots, for example a fringe stitched to a curtain.</summary>
    public string FollowMeshes { get; set; } = "";
    public float Gravity { get; set; } = 9.81f;
    public float Damping { get; set; } = 2;
    public float WindInfluence { get; set; } = 1;
    public float WaterInfluence { get; set; }
    public float StretchStiffness { get; set; } = .98f;
    public float BendStiffness { get; set; } = .18f;
    public int Iterations { get; set; } = 6;
    public bool Collision { get; set; } = true;
    /// <summary>Sweep control points against oriented boxes between substeps to catch thin panels.</summary>
    public bool SweepBoxes { get; set; }
    public bool SelfCollision { get; set; }
    public float Thickness { get; set; } = .025f;
    /// <summary>Optional low-resolution cage, expressed in the owner's local coordinates.</summary>
    public Vector3[] ControlPoints { get; set; } = [];
    /// <summary>Per control point, zero is free, one is fixed. Empty selects the automatic pins.</summary>
    public float[] PinWeights { get; set; } = [];

    internal FabricBody? Body;
    [JsonIgnore] public int ParticleCount => Body?.Points.Length ?? 0;
    [JsonIgnore] public string? SimulationError { get; internal set; }
    public Vector3 GetWorldPoint(int index) => Body is { } body && (uint)index < body.Points.Length
        ? body.Points[index] : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>Rebind the rest geometry on the next update, for example after editing the control points in place.</summary>
    public override void ResetRuntimeState()
    {
        Body = null;
        SimulationError = null;
    }

    public override Component Clone()
    {
        var copy = (FabricComponent)base.Clone();
        copy.ControlPoints = [.. ControlPoints ?? []];
        copy.PinWeights = [.. PinWeights ?? []];
        return copy;
    }
}

[ComponentDiscriminator("cloth")]
public sealed partial class ClothComponent : FabricComponent
{
    /// <summary>Set both dimensions to at least two to derive a planar cage when no control points are supplied.</summary>
    public int Columns { get; set; }
    public int Rows { get; set; }
    public bool PinTop { get; set; } = true;
    public float ShearStiffness { get; set; } = .72f;
    /// <summary>Blend from isotropic drag to two-sided surface pressure. Zero keeps legacy wind.</summary>
    public float AerodynamicResponse { get; set; }
    /// <summary>Fraction of relative tangential velocity contributing to skin drag.</summary>
    public float TangentialDrag { get; set; } = .1f;
    /// <summary>Recovery of the signed rest fold across adjacent triangles, per 120 Hz step.</summary>
    public float DihedralStiffness { get; set; }

    /// <summary>Row-major control points, top row first. With no grid, weld and constrain the mesh triangles directly.</summary>
    public void SetGrid(int columns, int rows, Vector3[] localPoints)
    {
        ArgumentNullException.ThrowIfNull(localPoints);
        if (columns < 2 || rows < 2 || (long)columns*rows != localPoints.Length || localPoints.Length > FabricTopology.MaxPoints)
            throw new ArgumentException("Invalid fabric grid dimensions.",nameof(localPoints));
        if(Columns!=columns || Rows!=rows) Weights=null;
        Columns = columns;
        Rows = rows;
        ControlPoints = [..localPoints];
        ResetRuntimeState();
    }
}

[ComponentDiscriminator("strand")]
public sealed class StrandComponent : FabricComponent
{
    public bool PinStart { get; set; } = true;
    public bool PinEnd { get; set; }
    public string StartAnchor { get; set; } = "";
    public string EndAnchor { get; set; } = "";
    public Vector3 StartOffset { get; set; }
    public Vector3 EndOffset { get; set; }
    public int Segments { get; set; } = 16;

    /// <summary>Centerline of a rope or tassel. Named anchors override endpoint pins and use anchor-local offsets.</summary>
    public void SetPath(Vector3[] localPoints)
    {
        ArgumentNullException.ThrowIfNull(localPoints);
        if (localPoints.Length is < 2 or > FabricTopology.MaxPoints)
            throw new ArgumentException("Invalid strand point count.",nameof(localPoints));
        ControlPoints = [..localPoints];
        ResetRuntimeState();
    }
}

public partial class Scene
{
    internal FabricSimulation? Fabrics;
}

/// <summary>Scene.Update runs this after all transforms. Tools that do not run the scene may step it explicitly.</summary>
public sealed class FabricSimulation
{
    internal FabricSimulation() { }
    public static void Step(Scene scene,float dt)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (!float.IsFinite(dt) || dt < 0) throw new ArgumentOutOfRangeException(nameof(dt));
        (scene.Fabrics ??= new()).Advance(scene,dt);
    }

    internal readonly List<(Vector3 Center,Vector3 Axis,WindZoneComponent Zone)> Winds = [];
    internal readonly List<FabricCollider> Obstacles = [];
    internal readonly List<WaterFlow.Volume> Water = [];
    internal AirFlowComponent? Air;
    readonly List<(GameObject Owner, FabricComponent Fabric)> live = [];
    readonly HashSet<(GameObject Owner, int Slot)> claimed = [];
    Dictionary<FabricComponent,FabricBody> active = [], previous = [];
    double time;

    void Advance(Scene scene,float dt)
    {
        Winds.Clear();
        Air=null;
        Obstacles.Clear();
        Water.Clear();
        live.Clear();
        claimed.Clear();
        // Bound catch-up after a debugger pause. Driven end points still reach their current poses.
        dt = Math.Min(dt,.1f);
        time += dt;
        float now = (float)time;
        foreach (var owner in scene.Objects)
        {
            if (!owner.ActiveInHierarchy) continue;
            foreach (var c in owner.Components)
            {
                if (!c.Enabled) continue;
                switch (c)
                {
                    case FabricComponent f: live.Add((owner,f)); break;
                    case AirFlowComponent flow: Air??=flow; break;
                    case WindZoneComponent {AirOnly:false} zone when WindField.Axis(owner,out var axis):
                        Winds.Add((owner.WorldPosition,axis,zone));
                        break;
                    case ColliderComponent {Trigger:false} col when FabricCollider.TryCreate(owner,col,out var collider):
                        Obstacles.Add(collider);
                        break;
                    case WaterFlowComponent water when WaterFlow.Volume.TryCreate(owner,water,now,out var volume):
                        Water.Add(volume);
                        break;
                }
            }
        }
        (previous,active) = (active,previous);
        foreach (var (owner,component) in live)
        {
            if (active.ContainsKey(component)) continue;
            if (previous.Remove(component,out var body) && (component.Body != body || !body.Matches(owner)))
            {
                body.Restore();
                body = null;
            }
            component.SimulationError = null;
            if (body == null)
            {
                try { body = new FabricBody(owner,component); }
                catch (InvalidDataException ex)
                {
                    component.SimulationError = ex.Message;
                    continue;
                }
            }
            if (!body.Claim(claimed))
            {
                component.SimulationError = "A mesh slot is already driven by another fabric.";
                body.Restore();
                continue;
            }
            component.Body = body;
            active.Add(component,body);
            body.Step(scene,this,dt,now);
        }
        foreach (var body in previous.Values) body.Restore();
        previous.Clear();
        if (live.Count == 0) scene.Fabrics = null;
    }
}
