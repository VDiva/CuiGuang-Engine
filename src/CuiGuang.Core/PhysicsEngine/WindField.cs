using System.Numerics;

namespace CuiGuang.Core;

/// <summary>World-space wind shared by foliage, fabric, cords and particle emitters.</summary>
public static class WindField
{
    public static Vector3 Sample(Scene scene, Vector3 position, float time)
    {
        Vector3 result = default;
        foreach (var obj in scene.Objects)
        {
            if (!obj.ActiveInHierarchy) continue;
            foreach (var component in obj.Components)
                if (component is AirFlowComponent {Enabled:true} flow && flow.TryGetVelocity(position,out var air))
                    return air;
                else if (component is WindZoneComponent { Enabled: true, AirOnly:false } zone && Axis(obj, out var axis))
                    result += Evaluate(position,time,obj.WorldPosition,axis,zone);
        }
        return result;
    }

    internal static bool Axis(GameObject owner, out Vector3 direction)
    {
        direction=Vector3.TransformNormal(Vector3.UnitX,owner.World);
        if (!(direction.LengthSquared()>1e-10f)) return false;
        direction=Vector3.Normalize(direction);
        return true;
    }

    /// <summary>Sample a single prepared zone with a unit world-space axis.</summary>
    public static Vector3 Evaluate(Vector3 position,float time,Vector3 center,Vector3 axis,WindZoneComponent zone)
    {
        float gain = zone.Radius <= 0 ? 1 : Math.Max(0,1-Vector3.Distance(position,center)/zone.Radius);
        gain*=Math.Clamp(zone.Opening,0,1);
        if (gain == 0) return default;
        float phase = time * zone.Speed - 1.7f * Vector3.Dot(position,axis);
        float gust = MathF.Sin(phase)+.32f*MathF.Sin(phase*2.3f+position.X+position.Z);
        var wind=gain*zone.Strength*(1+zone.Turbulence*gust)*axis;
        if (zone.Crosswind>0 && float.IsFinite(zone.Crosswind))
        {
            // Two travelling waves in the cross-section of the stream. Drape
            // panels in the same opening share gusts without moving in lockstep.
            var right=Vector3.Normalize(Vector3.Cross(Math.Abs(axis.Y)<.97f ? Vector3.UnitY : Vector3.UnitX,axis));
            var up=Vector3.Cross(axis,right);
            var p=position-center;
            float side=MathF.Sin(phase*.69f+1.29f*Vector3.Dot(p,up));
            float lift=MathF.Sin(phase*1.13f-1.73f*Vector3.Dot(p,right)+1.2f);
            wind+=gain*zone.Strength*Math.Min(2,zone.Crosswind)*(right*side+.62f*up*lift);
        }
        return float.IsFinite(wind.LengthSquared()) ? wind : default;
    }
}
