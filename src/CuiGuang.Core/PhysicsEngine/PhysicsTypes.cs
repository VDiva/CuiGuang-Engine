using System.Numerics;

namespace CuiGuang.Core.PhysicsEngine;

/// <summary>Supported 3D collision shape primitives and mesh/hull shapes.</summary>
public enum PhysicsShapeKind
{
    Box,
    Sphere,
    Capsule,
    Cylinder,
    ConvexHull,
    StaticMesh
}

/// <summary>Physical surface material controlling Coulomb friction, bounce, and contact compliance.</summary>
public readonly record struct PhysicsMaterial(
    float Friction = 0.6f,
    float Restitution = 0.0f,
    float SpringFrequency = 32f,
    float SpringDamping = 1.0f)
{
    public PhysicsMaterial() : this(Friction: 0.6f) { }
    public static readonly PhysicsMaterial Default = new();
    public static readonly PhysicsMaterial Ice = new(Friction: 0.05f, Restitution: 0.05f);
    public static readonly PhysicsMaterial Rubber = new(Friction: 1.15f, Restitution: 0.8f);
    public static readonly PhysicsMaterial Metal = new(Friction: 0.35f, Restitution: 0.2f);
}

/// <summary>Opaque handle identifying a body or static registered in a <see cref="BepuWorld"/>.</summary>
public readonly record struct PhysicsBodyHandle(int Id)
{
    public bool IsValid => Id > 0;
    public static readonly PhysicsBodyHandle Invalid = new(0);
}

/// <summary>Opaque handle identifying a physics joint/constraint in a <see cref="BepuWorld"/>.</summary>
public readonly record struct PhysicsJointHandle(int Id)
{
    public bool IsValid => Id > 0;
    public static readonly PhysicsJointHandle Invalid = new(0);
}

/// <summary>Descriptor used to register a rigid body, kinematic body, trigger, or static collider.</summary>
public sealed class PhysicsBodyDesc
{
    public Vector3 Position { get; set; }
    public Quaternion Rotation { get; set; } = Quaternion.Identity;
    public PhysicsShapeKind Shape { get; set; } = PhysicsShapeKind.Box;
    /// <summary>Full box dimensions (width, height, depth). Also used to infer radius/length if unset.</summary>
    public Vector3 Size { get; set; } = Vector3.One;
    /// <summary>Radius for Sphere, Capsule, or Cylinder shapes. Defaults to half Size.X if &lt;= 0.</summary>
    public float Radius { get; set; }
    /// <summary>Interior cylinder length for Capsule/Cylinder. Defaults from Size.Y if &lt;= 0.</summary>
    public float Length { get; set; }
    /// <summary>Mass in kilograms. Ignored when IsStatic or IsKinematic is true.</summary>
    public float Mass { get; set; } = 1f;
    public bool IsStatic { get; set; }
    public bool IsKinematic { get; set; }
    /// <summary>Disable angular response to collisions for upright character motors.</summary>
    public bool LockRotation { get; set; }
    public bool IsTrigger { get; set; }
    public bool ContinuousDetection { get; set; }
    public bool UseGravity { get; set; } = true;
    public float LinearDamping { get; set; } = 0.04f;
    public float AngularDamping { get; set; } = 0.08f;
    public bool AllowSleep { get; set; } = true;
    public float SleepThreshold { get; set; } = 0.01f;
    public PhysicsMaterial Material { get; set; } = PhysicsMaterial.Default;
    /// <summary>Zero-based collision layer index (0..31).</summary>
    public int Layer { get; set; }
    public Vector3 LinearVelocity { get; set; }
    public Vector3 AngularVelocity { get; set; }
    public object? UserData { get; set; }
    public GameObject? Owner { get; set; }
    public ColliderComponent? Collider { get; set; }
    /// <summary>Point cloud for ConvexHull or packed triangle triplets (3 vertices per triangle) for StaticMesh.</summary>
    public Vector3[]? MeshVertices { get; set; }
    /// <summary>Optional index buffer for StaticMesh; if null, MeshVertices are consumed in triplets.</summary>
    public int[]? MeshIndices { get; set; }
    // Scene compound children have local poses and share this body's material and mass.
    internal PhysicsBodyDesc[]? Parts { get; set; }
}

internal enum SceneCastKind { Ray, Sphere, Box }

internal interface ISceneQuery
{
    int LayerMask { get; }
    bool HitTriggers { get; }
    GameObject? Ignore { get; }
}

// Constrained value-type calls let all request types share one batch traversal
// without boxing, converting the input arrays or adding fields to scene rays.
internal interface ISceneCast : ISceneQuery
{
    Vector3 Origin { get; }
    Vector3 Direction { get; }
    float MaxDistance { get; }
    float Radius { get; }
    Vector3 HalfExtents { get; }
    Quaternion Orientation { get; }
    static abstract SceneCastKind Kind { get; }
}

/// <summary>One scene ray. Ignore excludes the object itself and all of its descendants.</summary>
public readonly record struct RaycastRequest(
    Vector3 Origin, Vector3 Direction, float MaxDistance = float.PositiveInfinity,
    int LayerMask = -1, bool HitTriggers = true, GameObject? Ignore = null) : ISceneCast
{
    float ISceneCast.Radius => 0;
    Vector3 ISceneCast.HalfExtents => default;
    Quaternion ISceneCast.Orientation => default;
    static SceneCastKind ISceneCast.Kind => SceneCastKind.Ray;
}

/// <summary>One scene sphere sweep. Ignore excludes the object itself and all of its descendants.</summary>
public readonly record struct SphereCastRequest(
    Vector3 Origin, float Radius, Vector3 Direction, float MaxDistance = float.PositiveInfinity,
    int LayerMask = -1, bool HitTriggers = true, GameObject? Ignore = null) : ISceneCast
{
    Vector3 ISceneCast.HalfExtents => default;
    Quaternion ISceneCast.Orientation => default;
    static SceneCastKind ISceneCast.Kind => SceneCastKind.Sphere;
}

/// <summary>One oriented box sweep. Ignore excludes the object itself and all of its descendants.</summary>
public readonly record struct BoxCastRequest(
    Vector3 Center, Vector3 HalfExtents, Quaternion Orientation, Vector3 Direction,
    float MaxDistance = float.PositiveInfinity, int LayerMask = -1, bool HitTriggers = true,
    GameObject? Ignore = null) : ISceneCast
{
    Vector3 ISceneCast.Origin => Center;
    float ISceneCast.Radius => 0;
    static SceneCastKind ISceneCast.Kind => SceneCastKind.Box;
}

internal interface ISceneOverlap : ISceneQuery
{
    Vector3 Center { get; }
    Vector3 HalfExtents { get; }
    Quaternion Orientation { get; }
    float Radius { get; }
    static abstract bool IsSphere { get; }
}

/// <summary>One oriented overlap box. Ignore excludes the object and its descendants.</summary>
public readonly record struct OverlapBoxRequest(
    Vector3 Center, Vector3 HalfExtents, Quaternion Orientation,
    int LayerMask = -1, bool HitTriggers = true, GameObject? Ignore = null) : ISceneOverlap
{
    float ISceneOverlap.Radius => 0;
    static bool ISceneOverlap.IsSphere => false;
}

/// <summary>One overlap sphere. Ignore excludes the object and its descendants.</summary>
public readonly record struct OverlapSphereRequest(
    Vector3 Center, float Radius, int LayerMask = -1, bool HitTriggers = true,
    GameObject? Ignore = null) : ISceneOverlap
{
    Vector3 ISceneOverlap.HalfExtents => default;
    Quaternion ISceneOverlap.Orientation => default;
    static bool ISceneOverlap.IsSphere => true;
}

/// <summary>Read hits[Start..(Start + Count)]. TotalCount includes matches that did not fit.</summary>
public readonly record struct OverlapRange(int Start, int Count, int TotalCount)
{
    public bool Truncated => Count < TotalCount;
}

/// <summary>Result returned by Raycast, SphereCast, BoxCast, and Overlap queries.</summary>
public readonly record struct PhysicsHit(
    GameObject? Object,
    ColliderComponent? Collider,
    object? UserData,
    Vector3 Point,
    Vector3 Normal,
    float Distance,
    PhysicsBodyHandle Body);

/// <summary>Contact or trigger event recorded during a <see cref="BepuWorld.Step"/> call.</summary>
public readonly record struct PhysicsContactEvent(
    PhysicsBodyHandle BodyA,
    PhysicsBodyHandle BodyB,
    GameObject? ObjectA,
    GameObject? ObjectB,
    object? UserDataA,
    object? UserDataB,
    Vector3 Point,
    Vector3 Normal,
    float Depth,
    bool IsTrigger);
