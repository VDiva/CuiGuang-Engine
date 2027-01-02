using System.Numerics;

namespace CuiGuang.Core;

/// <summary>Opt a transparent mesh into the water mirror, for example a lamp halo or illuminated mist.</summary>
[DisallowMultipleComponent]
public sealed class WaterReflectionComponent : GameComponent
{
    float opacity = 1;
    /// <summary>Scale the reflected alpha without changing the mesh in the main view.</summary>
    public float Opacity
    {
        get => opacity;
        set => opacity = float.IsFinite(value) ? Math.Clamp(value, 0, 1) : throw new ArgumentOutOfRangeException(nameof(value));
    }
}

/// <summary>
/// Surface follower for lightweight props without a rigid body. The pivot rides the nearest
/// water level and the footprint averages the local slope. Use a rigid body for collisions.
/// </summary>
[DisallowMultipleComponent]
public sealed class WaterFloatComponent : GameComponent
{
    float offset, radius = .25f, drift = 1, tilt = 1, response = 8, anchorRadius, wake = .6f;
    static float Limit(float value,float lo,float hi) =>
        float.IsFinite(value) ? Math.Clamp(value,lo,hi) : throw new ArgumentOutOfRangeException(nameof(value));

    /// <summary>Pivot height relative to the surface, in metres.</summary>
    public float HeightOffset { get => offset; set => offset = Limit(value,-100,100); }
    /// <summary>Half width in metres of the sampling footprint.</summary>
    public float Radius { get => radius; set => radius = Limit(value,.01f,50); }
    /// <summary>Horizontal entrainment. Zero fixes the XZ position.</summary>
    public float Drift { get => drift; set => drift = Limit(value,0,2); }
    /// <summary>Fraction of the local slope applied to the initial orientation.</summary>
    public float Tilt { get => tilt; set => tilt = Limit(value,0,1); }
    /// <summary>Rate in s⁻¹ at which height and orientation follow the surface.</summary>
    public float Response { get => response; set => response = Limit(value,.1f,100); }
    /// <summary>Maximum excursion in metres from the initial XZ pivot. Zero for free drift.</summary>
    public float AnchorRadius { get => anchorRadius; set => anchorRadius = Limit(value,0,1000); }
    /// <summary>Strength of the contact wake relative to the surrounding current.</summary>
    public float Wake { get => wake; set => wake = Limit(value,0,2); }

    bool initialized;
    Vector3 anchor, previous;
    Quaternion rest;
    float elapsed;
    // Match against the water's stable ID even across alternating render snapshots.
    internal long WaterIdentity;
    internal Vector3 RelativeVelocity;
    internal WaterFloatComponent RenderCopy() => (WaterFloatComponent)MemberwiseClone();

    public override void ResetRuntimeState()
    {
        initialized = false;
        WaterIdentity = 0;
        RelativeVelocity = default;
        elapsed = 0;
    }

    public override void Start(GameObject owner) => ResetRuntimeState();
    internal void Advance(Scene scene,GameObject owner,float dt)
    {
        float now = PlaySession.Current is { } game && game.Scene == scene ? game.Elapsed : elapsed + dt;
        Step(scene,owner,now,dt);
    }

    /// <summary>Advance a prop outside the play loop using the same clock as the rendered water.</summary>
    public void Step(Scene scene,GameObject owner,float time,float dt)
    {
        if (!float.IsFinite(time)) throw new ArgumentOutOfRangeException(nameof(time));
        if (!float.IsFinite(dt) || dt<0) throw new ArgumentOutOfRangeException(nameof(dt));
        if (time<elapsed) ResetRuntimeState();
        elapsed = time;
        if (!Enabled || !owner.ActiveInHierarchy || owner.Get<RigidBodyComponent>() != null)
        {
            WaterIdentity = 0;
            return;
        }
        var pivot=owner.WorldPosition;
        var contact=pivot-Vector3.UnitY*offset;
        WaterFlow.Volume water=default;
        float distance=float.PositiveInfinity, levelAtPivot=0;
        Vector3 current=default;
        foreach(var surface in scene.Objects)
        {
            if (surface==owner || surface.Get<WaterFlowComponent>() is not { } flow ||
                !surface.ActiveInHierarchy ||
                !scene.WaterLayersInteract(owner.Layer,surface.Layer) ||
                !WaterFlow.Volume.TryCreate(surface,flow,time,out var volume) ||
                !volume.Evaluate(contact,out var level,out var along,out var orbital)) continue;
            float gap=MathF.Abs(contact.Y-level);
            if (gap>=distance) continue;
            var axis=Vector3.TransformNormal(along,surface.World);
            axis.Y=0;
            if (axis.LengthSquared()<=1e-12f) continue;
            current=Vector3.Normalize(axis)*flow.Speed+orbital;
            distance=gap;
            water=volume;
            levelAtPivot=level;
        }
        if (water.Owner==null || water.Flow==null)
        {
            WaterIdentity=0;
            return;
        }
        if (!initialized)
        {
            initialized=true;
            anchor=pivot;
            rest=owner.WorldRotation;
        }
        var position=pivot+new Vector3(current.X,0,current.Z)*(dt*drift);
        if (anchorRadius>0)
        {
            var delta=position-anchor;
            delta.Y=0;
            if (delta.LengthSquared()>anchorRadius*anchorRadius)
                position=anchor+Vector3.Normalize(delta)*anchorRadius;
        }
        // Keep the pivot on the last valid patch rather than dropping off the river.
        float y=levelAtPivot;
        if ((position.X!=pivot.X || position.Z!=pivot.Z) && !water.Surface(position,out y,out _,out _))
        {
            position=pivot;
            y=levelAtPivot;
        }
        float Height(Vector3 axis) =>
            water.Surface(position+axis*radius,out var h,out _,out _) ? h : y;
        var normal=Vector3.UnitY;
        if (tilt>0 && (water.Flow.FollowRiver || water.Flow.WaveHeight>0))
        {
            float l=Height(-Vector3.UnitX), r=Height(Vector3.UnitX);
            float back=Height(-Vector3.UnitZ), front=Height(Vector3.UnitZ);
            normal=Vector3.Normalize(new Vector3(l-r,2*radius,back-front));
            y=(4*y+l+r+back+front)*.125f;
        }
        bool landed=WaterIdentity!=water.Owner.RenderIdentity;
        float follow=landed ? 1 : 1-MathF.Exp(-response*dt);
        position.Y=pivot.Y+(y+offset-pivot.Y)*follow;
        var orientation=owner.WorldRotation;
        if (position!=pivot && !owner.TrySetWorldPosition(position)) { WaterIdentity=0; return; }
        var slope=Quaternion.Normalize(new Quaternion(normal.Z,0,-normal.X,1+normal.Y));
        var target=Quaternion.Slerp(Quaternion.Identity,slope,tilt)*rest;
        if (orientation!=target && follow>0) owner.WorldRotation=Quaternion.Slerp(orientation,target,follow);
        WaterIdentity=water.Owner.RenderIdentity;
        // Use the last accepted pose so a moving parent or a scripted push
        // also produces drag. First contact and paused updates are silent.
        RelativeVelocity=landed || dt<=0 ? default : (position-previous)/dt-current;
        previous=position;
    }
}
