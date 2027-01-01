using System.Numerics;
using CuiGuang.PlayKit.Effects;

namespace CuiGuang.Core;

public sealed partial class SceneParticles
{
    // Editor-only, absolute time in the clip. A child inherits the parent particle's
    // original anchor even if its birth is delayed until the parent dies or hits a plane.
    internal Func<float,Matrix4x4>? PreviewPath {get;set;}
    internal bool HasMotionHistory=>PreviewPath!=null;
    internal Matrix4x4 ResolveBirthWorld(FxParticle particle,Matrix4x4 current)=>
        PreviewPath?.Invoke(particle.AnchorTime)??current;
}
