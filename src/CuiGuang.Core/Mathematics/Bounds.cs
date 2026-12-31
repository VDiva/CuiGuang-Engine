using System.Numerics;

namespace CuiGuang.Mathematics;

public struct Bounds : IEquatable<Bounds>
{
    public Vector3 center;
    public Vector3 extents;

    public Bounds(Vector3 center, Vector3 size)
    {
        this.center = center;
        extents = size * 0.5f;
    }

    public Vector3 size
    {
        readonly get => extents * 2f;
        set => extents = value * 0.5f;
    }

    public Vector3 min
    {
        readonly get => center - extents;
        set => SetMinMax(value, max);
    }

    public Vector3 max
    {
        readonly get => center + extents;
        set => SetMinMax(min, value);
    }

    public void SetMinMax(Vector3 min, Vector3 max)
    {
        extents = (max - min) * 0.5f;
        center = min + extents;
    }

    public void Encapsulate(Vector3 point) =>
        SetMinMax(Vector3.Min(min,point), Vector3.Max(max,point));

    public void Encapsulate(Bounds bounds)
    {
        Encapsulate(bounds.center - bounds.extents);
        Encapsulate(bounds.center + bounds.extents);
    }

    public readonly bool Contains(Vector3 point) =>
        point.X >= center.X - extents.X && point.X <= center.X + extents.X &&
        point.Y >= center.Y - extents.Y && point.Y <= center.Y + extents.Y &&
        point.Z >= center.Z - extents.Z && point.Z <= center.Z + extents.Z;

    public readonly bool Intersects(Bounds bounds) =>
        min.X <= bounds.max.X && max.X >= bounds.min.X &&
        min.Y <= bounds.max.Y && max.Y >= bounds.min.Y &&
        min.Z <= bounds.max.Z && max.Z >= bounds.min.Z;

    public readonly bool Equals(Bounds other) => center.Equals(other.center) && extents.Equals(other.extents);
    public readonly override bool Equals(object? obj) => obj is Bounds b && Equals(b);
    public readonly override int GetHashCode() => HashCode.Combine(center, extents);
    public static bool operator ==(Bounds a, Bounds b) => a.Equals(b);
    public static bool operator !=(Bounds a, Bounds b) => !a.Equals(b);
    public readonly override string ToString() => $"Center: {center}, Extents: {extents}";
}
