using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

/// <summary>最近一次异步读回的世界流速、密度、泡沫及障碍掩码。</summary>
public readonly record struct FluidSample(Vector3 Velocity, float Density, float Foam, bool Solid);

public sealed partial class FluidFieldComponent
{
    [JsonIgnore] public bool HasSamples => Enabled && Readback && Exchange.Ready;
    public bool TrySample(Vector3 worldPosition, out FluidSample sample)
    {
        sample = default;
        return Enabled && Readback && Exchange.Sample(worldPosition, out sample);
    }
}

// Only swap the buffer after decoding an entire frame. Geometry travels with the pixels
// so a moving window never interprets old values in the current frame's coordinates.
internal sealed class FluidExchange
{
    readonly object gate = new();
    Vector4[]? cells;
    Vector3 center;
    int side;
    float size, thickness;
    bool vertical;
    internal bool Ready { get { lock (gate) return cells != null; } }
    internal void Reset() { lock (gate) cells = null; }

    internal Vector4[] Publish(Vector4[] values, int resolution, Vector3 origin, float width, float depth, bool xy)
    {
        lock (gate)
        {
            var spare = cells;
            cells = values;
            side = resolution;
            center = origin;
            size = width;
            thickness = depth;
            vertical = xy;
            return spare?.Length == values.Length ? spare : new Vector4[values.Length];
        }
    }

    internal bool Sample(Vector3 world, out FluidSample sample)
    {
        lock (gate)
        {
            sample = default;
            var p = world - center;
            if (cells == null || !float.IsFinite(p.LengthSquared()) ||
                MathF.Abs(vertical ? p.Z : p.Y) > thickness * .5f) return false;
            float u = p.X / size + .5f, v = (vertical ? p.Y : p.Z) / size + .5f;
            if (u < 0 || u > 1 || v < 0 || v > 1) return false;
            float x = Math.Clamp(u * side - .5f, 0, side - 1);
            float y = Math.Clamp(v * side - .5f, 0, side - 1);
            int x0 = (int)x, x1 = Math.Min(x0 + 1, side - 1);
            int y0 = (int)y * side, y1 = Math.Min(y0 + side, (side - 1) * side);
            int nearest = (int)(y + .5f) * side + (int)(x + .5f);
            if (cells[nearest].W < 0)
            {
                sample = new(default, 0, 0, true);
                return true;
            }
            Vector4 Cell(int index) => cells[index].W < 0 ? cells[nearest] : cells[index];
            var a = Vector4.Lerp(Cell(y0 + x0), Cell(y0 + x1), x - x0);
            var b = Vector4.Lerp(Cell(y1 + x0), Cell(y1 + x1), x - x0);
            var value = Vector4.Lerp(a, b, y - (int)y);
            var velocity = vertical ? new Vector3(value.X, value.Y, 0) : new Vector3(value.X, 0, value.Y);
            sample = new(velocity, value.Z, value.W, false);
            return true;
        }
    }
}
