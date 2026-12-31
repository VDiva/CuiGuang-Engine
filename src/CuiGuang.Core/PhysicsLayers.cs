using System.Text.Json.Serialization;

namespace CuiGuang.Core;

/// <summary>Object layers keep their numeric identity when a project changes their display names.</summary>
public sealed record PhysicsLayers
{
    public const int Count = 32;
    public const int MaxNameLength = 32;
    public SortedDictionary<int, string> Names { get; init; } = [];

    // Each unchecked matrix cell is stored once. Omitted pairs collide, including same-layer pairs.
    public readonly record struct Pair([property: JsonRequired] int First, [property: JsonRequired] int Second);
    public Pair[] DisabledCollisions { get; init; } = [];

    public string GetName(int index)
    {
        if ((uint)index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
        return Names.TryGetValue(index, out var name) ? name : index == 0 ? "Default" : "";
    }

    public string GetLabel(int index) =>
        GetName(index) is { Length: > 0 } name ? $"{index} · {name}" : index.ToString();

    internal void Validate()
    {
        if (Names == null || DisabledCollisions == null) throw new InvalidDataException("层名称和碰撞矩阵不能为空。");
        foreach (var (index, name) in Names)
            if ((uint)index >= Count || string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength ||
                name.Any(char.IsControl) || name != name.Trim())
                throw new InvalidDataException($"请检查第 {index} 层。层编号为 0–31，名称限 {MaxNameLength} 个单行字符。");

        var seen = new HashSet<Pair>();
        foreach (var (first, second) in DisabledCollisions)
        {
            if ((uint)first >= Count || (uint)second >= Count)
                throw new InvalidDataException("碰撞矩阵中的层编号应为 0–31。");
            if (!seen.Add(new(Math.Min(first, second), Math.Max(first, second))))
                throw new InvalidDataException($"碰撞矩阵中的层组合 {first} 和 {second} 重复。");
        }
    }

    // ProjectSettings uses value equality to omit default settings from exported games.
    public bool Equals(PhysicsLayers? other) => other != null &&
        Names.SequenceEqual(other.Names) && DisabledCollisions.SequenceEqual(other.DisabledCollisions);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var name in Names) hash.Add(name);
        foreach (var pair in DisabledCollisions) hash.Add(pair);
        return hash.ToHashCode();
    }
}
