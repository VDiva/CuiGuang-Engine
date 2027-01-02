using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

// One color edit is a single property operation, even when the inspector also
// exposes the individual floating-point channels. No WPF state on the render thread.
internal static class InspectorColors
{
    static string Hex(Vector4 value, bool alpha)
    {
        static int Channel(float v) => (int)MathF.Round(Math.Clamp(v, 0, 1) * 255);
        var rgb = $"{Channel(value.X):X2}{Channel(value.Y):X2}{Channel(value.Z):X2}";
        return alpha ? $"#{Channel(value.W):X2}{rgb}" : $"#{rgb}";
    }

    static Vector4 Read(string text, bool alpha)
    {
        var hex = text.Trim();
        if (hex.StartsWith('#')) hex = hex[1..];
        if (!(hex.Length is 3 or 6 || alpha && hex.Length is 4 or 8) || !hex.All(char.IsAsciiHexDigit))
            throw new InvalidDataException(alpha ? UiTextInspector.ColorHint : "请输入 #RRGGBB 格式的颜色。");
        return UiRichText.SceneColor(hex);
    }

    public static InspectorProperty? ColorField(Component component, string name)
    {
        static InspectorProperty Rgb(string name, string caption, Vector3 v) =>
            new(name, Hex(new(v, 1), false), "rgb") { caption = caption, tooltip = "单击色块选择颜色，或输入 #RRGGBB。" };
        return (component, name) switch
        {
            (LightComponent light, "Color") => Rgb(name, "颜色", light.Color),
            (LocalLightComponent light, "Color") => Rgb(name, "颜色", light.Color),
            (EnvironmentComponent env, "FogTint") => Rgb(name, "雾色叠加", env.FogTint),
            (FluidFieldComponent fluid, "Color") => Rgb(name, "主体颜色", fluid.Color),
            (FluidFieldComponent fluid, "Accent") => Rgb(name, "强调颜色", fluid.Accent),
            (Graphic2DComponent sprite, "Tint") => Argb(name, "颜色", sprite.Tint),
            (RopeComponent rope, "RopeColor") => Argb(name, "绳索颜色", rope.RopeColor),
            _ => null
        };
    }

    public static object Parse(string text, bool alpha)
    {
        var color = Read(text, alpha);
        return alpha ? color : new Vector3(color.X, color.Y, color.Z);
    }

    static InspectorProperty Argb(string name, string caption, Vector4 color) =>
        new(name, Hex(color, true), "argb") { caption = caption, tooltip = UiTextInspector.ColorHint };

    // Mesh objects need not have a MeshRenderer component. The renderer uses
    // the object tint only for meshes that have no independent tint override.
    public static IEnumerable<InspectorProperty> MeshFields(GameObject owner)
    {
        if (owner.Meshes.Count == 0) yield break;
        if (owner.MaterialSlots.Count == 0)
        {
            yield return Argb("Tint", "材质颜色叠加", owner.Tint);
            yield break;
        }
        var slots = owner.MaterialSlots.Where(p => p.Key < owner.Meshes.Count && p.Value.Tint.HasValue)
            .OrderBy(p => p.Key).ToArray();
        if (slots.Length < owner.Meshes.Count)
            yield return Argb("Tint", "材质颜色叠加", owner.Tint);
        foreach (var (index, slot) in slots)
            yield return Argb($"Tint.{index}", $"材质槽 {index + 1} · {owner.Meshes[index].Material.Name}", slot.Tint!.Value);
    }

    public static void SetMesh(IReadOnlyList<GameObject> group, string name, string text)
    {
        var color = Read(text, true);
        // In play mode there is no scene rollback. Validate the full selection first.
        if (group.Any(obj => !MeshFields(obj).Any(field => field.name == name)))
            throw new InvalidOperationException("所选对象没有共同的材质颜色。");
        if (name == "Tint")
            foreach (var obj in group) obj.Tint = color;
        else
        {
            int index = int.Parse(name["Tint.".Length..]);
            foreach (var obj in group) obj.MaterialSlots[index].Tint = color;
        }
    }

    // The command queue, save/backup snapshots and rendering all run on the
    // same thread. Apply a temporary value only while drawing, then restore
    // the exact original (including float precision and shared text styles).
    internal sealed class Preview(GameObject owner, int index, string name, string text)
    {
        readonly Vector4 color = Read(text, true);
        sealed class Restore(Action action) : IDisposable { public void Dispose() => action(); }

        static IDisposable Replace<T>(T before, T next, Action<T> assign)
        {
            assign(next);
            return new Restore(() => assign(before));
        }

        public bool EmitsParticles => index >= 0 && owner.Components.ElementAtOrDefault(index) is ParticlesComponent;

        public IDisposable? Show(GameObject selected)
        {
            if (owner != selected) return null;
            if (index == -1)
            {
                if (name == "Tint") return Replace(owner.Tint, color, v => owner.Tint = v);
                if (name.StartsWith("Tint.", StringComparison.Ordinal) && int.TryParse(name.AsSpan(5), out var slot) &&
                    owner.MaterialSlots.TryGetValue(slot, out var material) && material.Tint is { } tint)
                    return Replace(tint, color, v => material.Tint = v);
                return null;
            }
            var component = owner.Components.ElementAtOrDefault(index);
            if (component is CameraComponent camera && name == "ClearColor")
                return Replace((camera.ClearColor,camera.SolidBackground), (color,true),
                    v => (camera.ClearColor,camera.SolidBackground) = v);
            if (component is HudComponent textOwner && name.StartsWith("Typography.", StringComparison.Ordinal) &&
                name.EndsWith("Color", StringComparison.Ordinal) &&
                UiTextInspector.Fields.FirstOrDefault(f => name == "Typography." + f.Name) is { } field)
                return Replace(textOwner.Typography, UiTextInspector.Change(textOwner.TextStyle(), field, text),
                    v => textOwner.Typography = v);
            var rgb = new Vector3(color.X,color.Y,color.Z);
            return (component, name) switch
            {
                (HudComponent hud, "Color") => Replace(hud.Color, text, v => hud.Color = v),
                (ParticlesComponent fx, "Color") => Replace(fx.Color, text, v => fx.Color = v),
                (LightComponent light, "Color") => Replace(light.Color, rgb, v => light.Color = v),
                (LocalLightComponent light, "Color") => Replace(light.Color, rgb, v => light.Color = v),
                (EnvironmentComponent env, "FogTint") => Replace(env.FogTint, rgb, v => env.FogTint = v),
                (FluidFieldComponent fluid, "Color") => Replace(fluid.Color, rgb, v => fluid.Color = v),
                (FluidFieldComponent fluid, "Accent") => Replace(fluid.Accent, rgb, v => fluid.Accent = v),
                (Graphic2DComponent sprite, "Tint") => Replace(sprite.Tint, color, v => sprite.Tint = v),
                (RopeComponent rope, "RopeColor") => Replace(rope.RopeColor, color, v => rope.RopeColor = v),
                _ => null
            };
        }
    }
}
