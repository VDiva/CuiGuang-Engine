using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core.Navigation;

namespace CuiGuang.Core;

/// <summary>Connects two walkable surfaces using endpoints in the owner's local space.</summary>
[ComponentDiscriminator("navLink")]
public sealed class NavLinkComponent : GameComponent
{
    public Vector3 StartOffset { get; set; }
    public Vector3 EndOffset { get; set; } = new(0, 3, 0);
    public NavLinkKind Kind { get; set; } = NavLinkKind.Lift;
    public float CostMultiplier { get; set; } = 1;
    public bool Bidirectional { get; set; } = true;

    internal OffMeshLink Resolve(GameObject owner) => new(
        Vector3.Transform(StartOffset, owner.World), Vector3.Transform(EndOffset, owner.World),
        Kind, float.IsFinite(CostMultiplier) ? Math.Max(.001f, CostMultiplier) : 1, Bidirectional);
}

// All automatically bound agents share one bake. A new session or a scene
// load/unload must invalidate it, even if a previous session used this Scene.
internal sealed class SceneNavigation
{
    static readonly ConditionalWeakTable<PlaySession, SceneNavigation> sessions = new();
    RuntimeNavMesh? mesh;
    int version;

    internal static RuntimeNavMesh For(PlaySession session)
    {
        var cache = sessions.GetValue(session, _ => new());
        if (cache.mesh == null || cache.version != session.Scene.StructureVersion)
        {
            cache.mesh = RuntimeNavMesh.BakeScene(session.Scene);
            cache.version = session.Scene.StructureVersion;
        }
        return cache.mesh;
    }
}
