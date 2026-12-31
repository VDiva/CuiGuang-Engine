namespace CuiGuang.Core;

/// <summary>Mutable frame storage with one owner at a time. Meshes and texture pixels are immutable.</summary>
public sealed class RenderSnapshot
{
    public Scene Scene { get; } = new();
    readonly Dictionary<GameObject,GameObject> copies = [];
    public void Capture(Scene source)
    {
        Scene.Objects.Clear();
        Scene.Shadows = source.Shadows;
        Scene.SunIntensity = source.SunIntensity;
        if (copies.Count > source.Objects.Count * 2 + 32) copies.Clear();
        foreach (var o in source.Objects)
        {
            if (!copies.TryGetValue(o,out var copy))
                copies[o] = copy = new GameObject(o.Name);
            copy.Source = o.Source;
            copy.Position = o.Position; copy.Scale = o.Scale; copy.Rotation = o.Rotation;
            copy.Enabled = o.Enabled; copy.Tint = o.Tint;
            copy.Metallic = o.Metallic; copy.Roughness = o.Roughness;
            copy.MaterialSlots.Clear();
            foreach (var (index,slot) in o.MaterialSlots) copy.MaterialSlots[index] = slot.Clone();
            copy.Meshes.Clear(); copy.Meshes.AddRange(o.Meshes);
            copy.Components.Clear();
            foreach (var component in o.Components)
                if (component is EnvironmentComponent or LocalLightComponent or LodGroupComponent or AnimatorComponent)
                    copy.Components.Add(component.Clone());
            Scene.Objects.Add(copy);
        }
        for (int i=0; i<source.Objects.Count; i++)
            Scene.Objects[i].Parent = source.Objects[i].Parent is { } parent ? copies[parent] : null;
    }
}
