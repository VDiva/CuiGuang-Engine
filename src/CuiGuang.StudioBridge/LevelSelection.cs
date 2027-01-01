using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

internal static class LevelSelection
{
    public static GameObject[] Roots(IEnumerable<GameObject> selection)
    {
        var all = selection.ToHashSet();
        return all.Where(item => {
            for (var p = item.Parent; p != null; p = p.Parent)
                if (all.Contains(p)) return false;
            return true;
        }).ToArray();
    }

    public static (Vector3 Center, float Radius) Bounds(Scene scene, GameObject[] selection)
    {
        if (selection.Length == 1) return scene.BoundsOf(selection[0]);
        return MarqueeSelection.Bounds(scene, Roots(selection));
    }

    public static GameObject[] Box(Scene scene, Matrix4x4 viewProjection, Vector4 drag)
    {
        var bounds = new Vector4(2 * Math.Min(drag.X,drag.Z) - 1, 2 * Math.Max(drag.X,drag.Z) - 1,
            1 - 2 * Math.Max(drag.Y,drag.W), 1 - 2 * Math.Min(drag.Y,drag.W));
        var hits = new List<GameObject>();
        foreach (var node in scene.Objects)
        {
            if (!node.ActiveInHierarchy || node.Get<RectTransformComponent>() != null) continue;
            var skeleton = node.Get<Skeleton2DComponent>();
            if (drag.Z < drag.X && (node.Meshes.Count > 0 || skeleton != null))
            {
                var transform = node.World * viewProjection;
                if (node.Meshes.Any(mesh => MarqueeSelection.Intersects(mesh, transform, bounds)) ||
                    skeleton?.Geometry is { } pose && MarqueeSelection.Intersects(pose, transform, bounds)) hits.Add(node);
                continue;
            }
            if (node.Meshes.Count == 0 && skeleton == null && !World.IsCamera(node) && !World.IsLight(node)) continue;
            var p = Vector4.Transform(new Vector4(node.Bounds().Center, 1), viewProjection);
            if (p.W > 0 && p.Z >= 0 && p.Z <= p.W && p.X >= bounds.X * p.W && p.X <= bounds.Y * p.W &&
                p.Y >= bounds.Z * p.W && p.Y <= bounds.W * p.W) hits.Add(node);
        }
        return hits.ToArray();
    }
}

static partial class Program
{
    sealed partial class Viewport
    {
        readonly HashSet<GameObject> hidden = [];
        sealed class VisibilityState
        {
            public readonly HashSet<object> Ids = [];
            public HashSet<object>? BeforeIsolate;
        }
        readonly VisibilityState editVisibility = new();
        VisibilityState? playVisibility;
        VisibilityState VisibilitySettings => playVisibility ?? editVisibility;
        Scene? filtered;
        int filteredVersion;
        Scene VisibleScene => game && session == null ? scene! : filtered ?? scene!;
        Vector4? marquee;
        bool centerPivot, localAxes;
        GameObject[] Selection => multi ?? [FocusObject];

        void RefreshVisibility()
        {
            filtered = null;
            if (scene == null) return;
            var state = VisibilitySettings;
            hidden.Clear();
            if (play == null && doc.RegionActive) hidden.UnionWith(scene.Objects.Where(doc.RegionHides));
            if (state.Ids.Count != 0)
                hidden.UnionWith(scene.Objects.Where(o => state.Ids.Contains(doc.ViewId(o))));
            if (hidden.Count != 0)
            {
                filtered = new Scene { Name = scene.Name, SunIntensity = scene.SunIntensity, Shadows = scene.Shadows };
                filtered.SetDocumentPath(scene.SourcePath);
                filtered.Objects.AddRange(scene.Objects.Where(o => !hidden.Contains(o)));
                filteredVersion = scene.StructureVersion;
            }
            else state.BeforeIsolate = null;
            Reply(new { kind = "visibility", isolated = state.BeforeIsolate != null,
                ids = scene.Objects.Select((o, i) => hidden.Contains(o) ? play?.Id(o) ?? i : -1).Where(i => i >= 0) });
            CancelPlacement();
            dirty = handlesDirty = framePending = true;
        }

        void Visibility(JsonElement data)
        {
            string? mode = data.GetProperty("mode").GetString();
            var targets = data.GetProperty("ids").Deserialize<int[]>() ?? [];
            var nodes = mode is "all" or "restore" ? [] : targets.Where(i => (uint)i < (play?.Count ?? doc.Scene.Objects.Count))
                .Select(i => play?.Require(i) ?? doc.Scene.Objects[i]).ToArray();
            var state = VisibilitySettings;
            var hiddenIds = state.Ids;
            var selected = new HashSet<GameObject>();
            foreach (var node in LevelSelection.Roots(nodes))
            {
                selected.Add(node);
                selected.UnionWith(scene!.DescendantsOf(node));
            }
            switch (mode)
            {
                case "show": hiddenIds.ExceptWith(selected.Select(doc.ViewId)); break;
                case "hide": hiddenIds.UnionWith(selected.Select(doc.ViewId)); break;
                case "all": hiddenIds.Clear(); if (play == null) doc.ClearRegions(); break;
                case "restore":
                    hiddenIds.Clear();
                    if (state.BeforeIsolate != null) hiddenIds.UnionWith(state.BeforeIsolate);
                    break;
                case "isolate" when selected.Count != 0:
                    state.BeforeIsolate = new(hiddenIds);
                    hiddenIds.Clear();
                    hiddenIds.UnionWith(scene!.Objects.Where(o => !selected.Contains(o)).Select(doc.ViewId));
                    break;
                default: return;
            }
            if (mode != "isolate") state.BeforeIsolate = null;
            RefreshVisibility();
        }

        void PickSet(GameObject[] hits, JsonElement data)
        {
            bool ctrl = data.TryGetProperty("ctrl",out var control) && control.GetBoolean();
            bool shift = data.TryGetProperty("shift",out var add) && add.GetBoolean();
            if (hits.Length == 0)
            {
                if (ctrl || shift || multi == null) return;
                hits = [FocusObject];
            }
            var selected = ctrl || shift ? Selection.ToHashSet() : new HashSet<GameObject>();
            if (ctrl) selected.SymmetricExceptWith(hits);
            else selected.UnionWith(hits);
            if (selected.Count == 0) return;
            var active = hits.LastOrDefault(selected.Contains) ?? selected.First();
            if (play != null) play.Selected = play.Id(active);
            else doc.Selected = doc.Scene.Objects.IndexOf(active);
            multi = selected.Count > 1 ? selected.ToArray() : null;
            pivot = null;
            framePending = handlesDirty = true;
            var ids = scene!.Objects.Select((o,i) => selected.Contains(o) ? play?.Id(o) ?? i : -1).Where(i => i >= 0);
            Reply(new { kind = "selected", id = play?.Selected ?? doc.Selected, ids });
            RefreshInspector();
        }
    }
}
