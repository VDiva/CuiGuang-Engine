using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

internal sealed partial class PlayInspector
{
    // Original IDs stay reserved for KeepTransforms. Only the tail of the
    // outliner belongs to objects created by scripts or subsequent scene loads.
    GameObject[] extra = [];
    int[] parents = [];
    int[] persistent = [];
    string? sceneName;
    (int structure, int count, long persistence, string name)? last;
    static long nextRevision;
    public long Revision { get; private set; }
    public int Selected { get; set; }
    public int Count => Initial.Length + extra.Length;

    public object? Hierarchy()
    {
        var scene = Session.Scene;
        var version = (scene.StructureVersion, scene.Objects.Count, GameObject.PersistentVersion, scene.Name);
        if (last == version) return null;
        last = version;

        var added = scene.Objects.Where(o => (uint)Id(o) >= Initial.Length).ToArray();
        bool changed = !extra.AsSpan().SequenceEqual(added);
        var selected = Find(Selected);
        if (changed)
        {
            foreach (var node in extra)
            {
                ids.Remove(node);
                slots.Remove(node);
            }
            extra = added;
            foreach (var node in extra) ids.Add(node,ids.Count);
        }
        // -2 reserves a deleted document slot, -1 is a live root.
        var links = new int[Count];
        Array.Fill(links,-2);
        List<int> roots = [];
        foreach (var node in scene.Objects)
        {
            var id = Id(node);
            links[id] = node.Parent == null ? -1 : Id(node.Parent);
            if (node.Parent == null && node.Persistent) roots.Add(id);
        }
        if (!changed && sceneName == scene.Name && parents.AsSpan().SequenceEqual(links)
            && roots.SequenceEqual(persistent)) return null;

        if (changed || Revision == 0) Revision = Interlocked.Increment(ref nextRevision);
        Selected = selected != null ? Id(selected) : scene.Objects.Count > 0 ? Id(scene.Objects[0]) : -1;
        sceneName = scene.Name;
        parents = links;
        persistent = roots.ToArray();
        return new
        {
            kind = "playHierarchy", name = sceneName, parents, persistent, id = Selected, revision = Revision,
            // Full inspector fields are sent only when selected.
            extra = changed ? extra.Select(node => new
            {
                name = node.Name, source = node.Source, parent = links[Id(node)], enabled = node.Enabled,
                meshes = node.Meshes.Count, triangles = node.Meshes.Sum(mesh => (long)mesh.Indices.Length / 3),
                components = node.Components.Select(c => c.GetType().Name),
                values = new[] { node.Position.X,node.Position.Y,node.Position.Z,node.Rotation.X,node.Rotation.Y,
                    node.Rotation.Z,node.Scale.X,node.Scale.Y,node.Scale.Z }
            }).ToArray() : null
        };
    }
}
