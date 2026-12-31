using System.Numerics;
using System.Windows;
using System.Windows.Input;
using CuiGuang.Core;

namespace CuiGuang.Editor;

partial class Studio
{
    // selected is the active object used by the inspector. Never keep references
    // to an old scene after replacing the scene, undoing, or entering play mode.
    HashSet<GameObject> selection = [];
    Scene? selectionScene;
    GameObject? selectionLead, rangeAnchor;
    GameObject[]? selectionGeometry;
    ClipboardTree? objectClipboard;

    IReadOnlyCollection<GameObject> SelectedObjects
    {
        get
        {
            if (selectionScene != scene || selectionLead != selected) EditorSelectionChanged(selected);
            return selection;
        }
    }

    void EditorSelectionChanged(GameObject obj)
    {
        selectionScene = scene;
        rangeAnchor = selectionLead = obj;
        selection = [obj];
        selectionGeometry = null;
        overlayWidth = -1;
    }

    void SelectSet(IEnumerable<GameObject> objects, GameObject? active = null, bool keepAnchor = false)
    {
        var group = objects.ToHashSet();
        if (group.Count == 0) return;
        selectionScene = scene;
        selected = selectionLead = active != null && group.Contains(active) ? active : group.Last();
        selection = group;
        selectionGeometry = null;
        overlayWidth = -1;
        if (!keepAnchor) rangeAnchor = selected;
        RevealSelected();
        RebuildHierarchy();
        RebuildInspector();
    }

    void ChooseObject(GameObject obj, ModifierKeys keys, bool inHierarchy = false)
    {
        bool ctrl = keys.HasFlag(ModifierKeys.Control);
        bool shift = keys.HasFlag(ModifierKeys.Shift);
        if (!ctrl && !shift) { Select(obj); return; }
        var next = new HashSet<GameObject>(SelectedObjects);
        if (shift && inHierarchy && rangeAnchor != null)
        {
            var rows = VisibleHierarchyObjects();
            int a = rows.IndexOf(rangeAnchor), b = rows.IndexOf(obj);
            if (a >= 0 && b >= 0)
            {
                if (!ctrl) next.Clear();
                for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) next.Add(rows[i]);
                SelectSet(next, obj, true);
                return;
            }
        }
        if (ctrl && !next.Add(obj) && next.Count > 1) next.Remove(obj);
        else next.Add(obj);
        SelectSet(next, next.Contains(obj) ? obj : selected);
    }

    // Applying a world-space delta twice would displace selected descendants.
    GameObject[] SelectionRoots(bool editableOnly = false)
    {
        var chosen = SelectedObjects;
        static bool Editable(GameObject o) => o.Source is not (World.Camera or World.Light);
        bool IsRoot(GameObject o)
        {
            if (!chosen.Contains(o) || (editableOnly && !Editable(o))) return false;
            for (var p = o.Parent; p != null; p = p.Parent)
                if (chosen.Contains(p) && (!editableOnly || Editable(p))) return false;
            return true;
        }
        return scene.Objects.Where(IsRoot).ToArray();
    }

    GameObject[] SelectedGeometry()
    {
        var chosen = SelectedObjects;
        return selectionGeometry ??= scene.Objects.Where(obj =>
        {
            for (GameObject? p = obj; p != null; p = p.Parent)
                if (chosen.Contains(p)) return true;
            return false;
        }).ToArray();
    }

    bool EditorShortcut(KeyEventArgs e)
    {
        if (mouseAction == "fly" || e.IsRepeat || Keyboard.FocusedElement is System.Windows.Controls.TextBox) return false;
        if (mouseAction != "")
        {
            if (e.Key == Key.Escape)
            {
                if (mouseAction == "canvas") EndCanvasDrag(false);
                else CancelHandleDrag();
                screen.ReleaseMouseCapture();
            }
            return true;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.C: CopyObjects(); return true;
                case Key.V: PasteObjects(); return true;
                case Key.A:
                    var candidates = hierarchy.IsKeyboardFocusWithin ? VisibleHierarchyObjects() : scene.Objects;
                    SelectSet(candidates.Where(o => o.Source is not (World.Camera or World.Light)), selected);
                    return true;
            }
        }
        if (Keyboard.Modifiers != ModifierKeys.None) return false;
        switch (e.Key)
        {
            case Key.X: ToggleLocal(); return true;
            case Key.Z: TogglePivot(); return true;
            case Key.O: ToggleProjection(); return true;
            case Key.V when tool == 2 && screen.IsMouseOver:
                status.Text = "顶点吸附  ·  按住 V，从选中物体的顶点拖到目标顶点";
                return true;
            case Key.Escape when SelectedObjects.Count > 1: Select(selected); return true;
            default: return false;
        }
    }

    void SelectCreated(GameObject[] roots)
    {
        filter.Clear();
        SelectSet(roots);
        SetTool(2);
        RebuildAssets();
        Log($"已添加 {roots.Length} 个对象  ·  {selected.Name}");
    }

    bool DuplicateSelection()
    {
        if (SelectedObjects.Count <= 1) return false;
        var roots = SelectionRoots(editableOnly: true);
        if (roots.Length == 0) return true;
        Remember();
        var copies = new GameObject[roots.Length];
        for (int i = 0; i < roots.Length; ++i)
        {
            var copy = copies[i] = scene.DuplicateTree(roots[i]);
            copy.TrySetWorldPosition(copy.WorldPosition + new Vector3(.55f, 0, 0));
        }
        SelectCreated(copies);
        return true;
    }

    bool DeleteSelection()
    {
        if (SelectedObjects.Count <= 1) return false;
        var roots = SelectionRoots(editableOnly: true);
        if (roots.Length == 0) return true;
        Remember();
        var parent = roots[0].Parent;
        foreach (var root in roots) scene.RemoveTree(root);
        selected = parent ?? Light;
        EditorSelectionChanged(selected);
        RevealSelected(); RefreshAll();
        Log($"已删除 {roots.Length} 个对象及其子级");
        return true;
    }

    // Clipboard entries store detached trees. Mesh data is immutable and shared.
    // Preserve the original local transform when the original parent still exists.
    sealed record ClipboardRoot(int Index, WeakReference<GameObject>? Parent, Matrix4x4 World, GameObject[] ParentChain);
    sealed record ClipboardTree(Scene Tree, ClipboardRoot[] Roots);

    void CopyObjects()
    {
        var roots = SelectionRoots(editableOnly: true);
        if (roots.Length == 0) { Log("请选择可复制的游戏对象"); return; }
        var subtree = roots.ToHashSet();
        foreach (var root in roots) subtree.UnionWith(scene.DescendantsOf(root));
        var tree = new Scene();
        var copies = new Dictionary<GameObject, GameObject>();
        foreach (var obj in scene.Objects)
            if (subtree.Contains(obj)) tree.Objects.Add(copies[obj] = obj.Clone());
        foreach (var (original, copy) in copies)
            if (original.Parent != null && copies.TryGetValue(original.Parent, out var parent))
                tree.Reparent(copy, parent, keepWorld: false);
        var ancestors = new Dictionary<GameObject, GameObject>();
        GameObject[] ParentChain(GameObject root)
        {
            var chain = new List<GameObject>();
            for (var p = root.Parent; p != null; p = p.Parent)
            {
                if (!ancestors.TryGetValue(p, out var frame))
                    ancestors[p] = frame = new GameObject(p.Name) { Position = p.Position, Rotation = p.Rotation, Scale = p.Scale };
                chain.Add(frame);
            }
            chain.Reverse();
            return chain.ToArray();
        }
        objectClipboard = new ClipboardTree(tree, roots.Select(root => new ClipboardRoot(
            tree.Objects.IndexOf(copies[root]), root.Parent == null ? null : new(root.Parent),
            root.World, ParentChain(root))).ToArray());
        Log($"已复制 {roots.Length} 个对象，可以切换场景后粘贴");
    }

    void PasteObjects()
    {
        if (objectClipboard == null) { Log("请先复制游戏对象"); return; }
        var tree = objectClipboard.Tree.Clone();
        var roots = new List<GameObject>();
        var ancestors = new Dictionary<GameObject, GameObject>();
        Remember();
        scene.Objects.AddRange(tree.Objects);
        void Attach(GameObject child, GameObject? parent)
        {
            if (parent != null) scene.Reparent(child, parent, keepWorld: false);
            string basis = child.Name;
            for (int suffix = 1; scene.ChildrenOf(parent).Any(o => o != child && o.Name == child.Name); suffix++)
                child.Name = $"{basis} ({suffix})";
        }
        foreach (var entry in objectClipboard.Roots)
        {
            var obj = tree.Objects[entry.Index];
            GameObject? parent = null;
            if (entry.Parent != null && (!entry.Parent.TryGetTarget(out parent) || !scene.Objects.Contains(parent)))
            {
                parent = null;
                if (Matrix4x4.Decompose(entry.World, out var scale, out var rotation, out _))
                {
                    obj.Position = entry.World.Translation;
                    obj.Scale = scale;
                    obj.Rotation = ToEuler(Matrix4x4.CreateFromQuaternion(rotation));
                }
                else
                {
                    // A sheared world matrix cannot fit in one TRS. Preserve its
                    // parent transform with ordinary empty objects when copying.
                    foreach (var frame in entry.ParentChain)
                    {
                        if (!ancestors.TryGetValue(frame, out var copy))
                        {
                            ancestors[frame] = copy = frame.Clone();
                            scene.Objects.Add(copy);
                            Attach(copy, parent);
                        }
                        parent = copy;
                    }
                }
            }
            Attach(obj, parent);
            roots.Add(obj);
        }
        SelectCreated(roots.ToArray());
    }
}
