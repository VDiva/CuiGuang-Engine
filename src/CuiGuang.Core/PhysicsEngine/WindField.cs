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
                if (component is WindZoneComponent { Enabled: true } zone && Axis(obj, out var axis))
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
        if (gain == 0) return default;
        float phase = time * zone.Speed - 1.7f * Vector3.Dot(position,axis);
        float gust = MathF.Sin(phase)+.32f*MathF.Sin(phase*2.3f+position.X+position.Z);
        var wind=gain*zone.Strength*(1+zone.Turbulence*gust)*axis;
        return float.IsFinite(wind.LengthSquared()) ? wind : default;
    }
}
