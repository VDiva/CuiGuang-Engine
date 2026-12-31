using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    // Only the local drag marker leaves the window. Object references stay in this editor.
    const string HierarchyDrag = "CuiGuang.Hierarchy";
    readonly HashSet<GameObject> collapsedBranches = [];
    GameObject? hierarchyDrag;
    GameObject[] hierarchyMoving = [];
    Grid? selectedNameCell;
    TextBox? hierarchyRenameBox;
    Border? activeDropCue;
    long lastTreeScroll;
    bool scrollToSelected, persistentFolded;
    readonly HashSet<GameObject> persistentMembers = [];
    (int structure, int count, long persistent) hierarchyVersion;
    (int structure, int count, long persistent) LiveHierarchyVersion =>
        (scene.StructureVersion, scene.Objects.Count, GameObject.PersistentVersion);

    UIElement BuildHierarchyBody()
    {
        var search = Search(filter, "搜索场景对象", clearable: true).Margin(7, 6);
        var tree = Scroll(hierarchy);
        tree.Background = B("Transparent");
        tree.AllowDrop = true;
        hierarchy.Focusable = true;
        hierarchy.FocusVisualStyle = null;
        hierarchy.KeyDown += HierarchyNavigation;
        var body = new Grid();
        body.Children.Add(tree);
        var blankCue = DropCue();
        body.Children.Add(blankCue);
        filter.TextChanged += (_, _) =>
        {
            RebuildHierarchy();
            tree.ScrollToTop();
        };
        tree.MouseRightButtonUp += (_, e) => { RootMenu(); e.Handled = true; };
        tree.PreviewDragEnter += Dragging;
        tree.PreviewDragOver += Dragging;
        tree.PreviewDrop += Dragging;
        tree.PreviewDragLeave += (_, _) => ClearDropCue();
        return Below(search, body);

        void Dragging(object sender, DragEventArgs e)
        {
            bool asset = CanDropProjectAsset(e);
            if (!asset && (hierarchyDrag == null || !e.Data.GetDataPresent(HierarchyDrag))) return;
            e.Handled = true;
            bool drop = e.RoutedEvent == DragDrop.PreviewDropEvent;
            var point = e.GetPosition(tree);
            if (!drop && Environment.TickCount64 - lastTreeScroll > 45)
            {
                int delta = point.Y < 18 ? -14 : point.Y > tree.ActualHeight - 18 ? 14 : 0;
                if (delta != 0)
                {
                    tree.ScrollToVerticalOffset(tree.VerticalOffset + delta);
                    lastTreeScroll = Environment.TickCount64;
                }
            }
            // Dropping on the centre changes the parent. The two edges insert between siblings.
            var target = VisualTreeHelper.HitTest(tree, point)?.VisualHit;
            while (target is Visual && target != tree && target is not Grid { Tag: HierarchyRow })
                target = VisualTreeHelper.GetParent(target);
            GameObject? parent = null, sibling = null;
            var cue = blankCue;
            int edge = 0, indent = 0;
            if (target is Grid { Tag: HierarchyRow row } hit)
            {
                if (row.PersistentHeader) { ClearDropCue(); e.Effects = DragDropEffects.None; return; }
                cue = row.Cue; parent = row.Object;
                double y = e.GetPosition(hit).Y;
                if (!asset && parent != null && (y < 6 || y > hit.ActualHeight - 6))
                {
                    edge = y < 6 ? -1 : 1;
                    indent = row.Indent + 19;
                    sibling = parent; parent = parent.Parent;
                }
            }
            bool valid = asset || hierarchyMoving.All(obj => obj != sibling && scene.CanReparent(obj, parent, UiLayout.KeepWorldOnDrop(obj, parent)));
            e.Effects = !valid ? DragDropEffects.None : asset ? DragDropEffects.Copy : DragDropEffects.Move;
            if (drop || !valid || cue != activeDropCue) ClearDropCue();
            if (!valid) return;
            if (drop)
            {
                if (asset) DropProjectAsset(parent);
                else if (hierarchyMoving.Length > 1) MoveBranches(hierarchyMoving, parent, sibling, edge > 0);
                else MoveInHierarchy(hierarchyMoving[0], parent, sibling, edge > 0);
                return;
            }
            activeDropCue = cue;
            cue.Visibility = Visibility.Visible;
            cue.Margin = new Thickness(indent + 4, 0, 4, 0);
            cue.Background = B(edge == 0 ? "#382F80D7" : "Transparent");
            cue.BorderThickness = edge switch { -1 => new(0, 2, 0, 0), 1 => new(0, 0, 0, 2), _ => new(1) };
        }
    }

    sealed record HierarchyRow(GameObject? Object, Border Cue, int Indent, bool PersistentHeader);
    static Border DropCue() => new()
    {
        IsHitTestVisible = false, BorderBrush = B(Accent), CornerRadius = new(3), Visibility = Visibility.Hidden
    };
    void ClearDropCue()
    {
        if (activeDropCue != null) activeDropCue.Visibility = Visibility.Hidden;
        activeDropCue = null;
    }

    bool MoveInHierarchy(GameObject child, GameObject? parent, GameObject? sibling = null, bool after = false)
    {
        bool keepWorld = UiLayout.KeepWorldOnDrop(child, parent);
        if (!scene.CanReparent(child, parent, keepWorld) || sibling == child ||
            (sibling != null && (sibling.Parent != parent || !scene.Objects.Contains(sibling)))) return false;
        if (child.Parent == parent)
        {
            var peers = scene.ChildrenOf(parent).ToList();
            int previousIndex = peers.IndexOf(child);
            peers.RemoveAt(previousIndex);
            int nextIndex = sibling == null ? peers.Count : peers.IndexOf(sibling) + (after ? 1 : 0);
            if (previousIndex == nextIndex) return false;
        }
        Remember();
        if (!scene.Reparent(child, parent, keepWorld)) return false;
        scene.ReorderSiblings([child], sibling, after);
        selected = child;
        EditorSelectionChanged(child);
        RevealSelected();
        RefreshAll();
        Log(parent == null ? $"已移动到场景根级  ·  {child.Name}" : $"已移动  ·  {parent.Name} / {child.Name}");
        return true;
    }

    void MoveBranches(GameObject[] roots, GameObject? parent, GameObject? sibling, bool after)
    {
        if (roots.Any(obj => obj == sibling || !scene.CanReparent(obj, parent, UiLayout.KeepWorldOnDrop(obj, parent)))) return;
        Remember();
        foreach (var obj in roots) scene.Reparent(obj, parent, UiLayout.KeepWorldOnDrop(obj, parent));
        scene.ReorderSiblings(roots, sibling, after);
        SelectSet(roots, selected);
        RebuildAssets();
    }

    void RevealSelected()
    {
        var root = selected;
        for (var ancestor = selected.Parent; ancestor != null; ancestor = ancestor.Parent)
        {
            root = ancestor;
            collapsedBranches.Remove(ancestor);
        }
        if (playing && root.Persistent) persistentFolded = false;
        else folded = false;
        scrollToSelected = true;
    }

    List<GameObject> VisibleHierarchyObjects() => hierarchy.Children.OfType<Grid>()
        .Select(row => (row.Tag as HierarchyRow)?.Object).OfType<GameObject>().ToList();

    void HierarchyNavigation(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement != hierarchy || (Keyboard.Modifiers & ~ModifierKeys.Shift) != 0 ||
            e.Key is not (Key.Up or Key.Down or Key.Right or Key.Left)) return;
        e.Handled = true;
        var rows = VisibleHierarchyObjects();
        int i = rows.IndexOf(selected);
        if (i < 0) { if (rows.Count > 0) Select(rows[0]); return; }
        if (e.Key == Key.Up && i > 0) ChooseObject(rows[i - 1], Keyboard.Modifiers, true);
        if (e.Key == Key.Down && i + 1 < rows.Count) ChooseObject(rows[i + 1], Keyboard.Modifiers, true);
        if (e.Key == Key.Right)
        {
            if (collapsedBranches.Remove(selected)) RebuildHierarchy();
            else if (i + 1 < rows.Count && rows[i + 1].Parent == selected) Select(rows[i + 1]);
        }
        if (e.Key == Key.Left)
        {
            if (filter.Text.Trim().Length == 0 && scene.ChildrenOf(selected).Any() && collapsedBranches.Add(selected))
                RebuildHierarchy();
            else if (selected.Parent != null) Select(selected.Parent);
        }
    }

    void SetBranches(GameObject? root, bool open)
    {
        if (filter.Text.Length != 0) filter.Clear();
        if (root == null)
        {
            folded = persistentFolded = false;
            collapsedBranches.Clear();
            if (!open)
                foreach (var obj in scene.Objects)
                    if (obj.Parent != null) collapsedBranches.Add(obj.Parent);
        }
        else
        {
            foreach (var obj in scene.DescendantsOf(root).Prepend(root))
                if (open) collapsedBranches.Remove(obj); else collapsedBranches.Add(obj);
        }
        RebuildHierarchy();
    }

    void RefreshPlayHierarchy()
    {
        if (LiveHierarchyVersion == hierarchyVersion) return;
        bool selectionLost = !scene.Objects.Contains(selected);
        if (selectionLost) selected = MainCamera;
        int previousCount = SelectedObjects.Count;
        bool lockLost = lockedObject != null && !scene.Objects.Contains(lockedObject);
        RebuildHierarchy();
        if (selectionLost || lockLost || previousCount != SelectedObjects.Count ||
            persistentToggle?.IsChecked != InspectedPersistence) RebuildInspector();
    }

    void RebuildHierarchy()
    {
        selectionGeometry = null;
        ClearDropCue();
        CancelHierarchyRename();
        selectedNameCell = null;
        hierarchy.Children.Clear();
        var members = scene.Objects.ToHashSet();
        collapsedBranches.IntersectWith(members);
        hierarchyVersion = LiveHierarchyVersion;
        persistentMembers.Clear();
        if (playing)
        {
            if (selectionScene == scene) selection.IntersectWith(members);
            if (rangeAnchor != null && !members.Contains(rangeAnchor)) rangeAnchor = selected;
            foreach (var root in SceneManager.GetPersistentScene().GetRootGameObjects())
            {
                persistentMembers.Add(root);
                persistentMembers.UnionWith(scene.DescendantsOf(root));
            }
        }
        if (persistentMembers.Count == 0) persistentFolded = false;
        string query = filter.Text.Trim();
        bool searching = query.Length > 0;
        var visible = new HashSet<GameObject>();
        int matches = 0, persistentMatches = 0;
        if (searching)
        {
            // Include the ancestor chain without losing the user's original collapse state.
            foreach (var obj in scene.Objects)
            {
                if (!obj.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)) continue;
                matches++;
                if (persistentMembers.Contains(obj)) persistentMatches++;
                for (GameObject? node = obj; node != null && visible.Add(node); node = node.Parent) { }
            }
        }
        var children = scene.Objects.ToLookup(o => o.Parent);
        if (persistentMembers.Count > 0)
            AddGroup(true, "常驻场景 (Persistent)", persistentMembers.Count, persistentMatches);
        AddGroup(false, scene.Name, scene.Objects.Count - persistentMembers.Count, matches - persistentMatches);
        if (searching && matches == 0) hierarchy.Children.Add(Text("没有匹配的对象", Muted).Margin(25, 12));
        if (scrollToSelected && selectedNameCell is { } cell)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { if (cell.IsLoaded) cell.BringIntoView(); });
        scrollToSelected = false;

        void AddGroup(bool persistent, string title, int count, int hits)
        {
            bool collapsed = persistent ? persistentFolded : folded;
            string countLabel = searching ? hits.ToString() : SelectedObjects.Count > 1
                ? $"{SelectedObjects.Count(o => persistentMembers.Contains(o) == persistent)} / {count}" : count.ToString();
            var root = Btn(Docked(Row(Icon(collapsed && !searching ? "right" : "down", Soft, 14),
                Icon("scene", persistent ? SelectedGold : Accent, 16).Margin(5, 0, 7)), Text(countLabel, Muted, 11).Margin(6),
                Text(title, Fg, 12.5, true)), persistent ? "切换场景时保留这些对象及其子级" : "展开或收起场景，右键创建对象", () =>
            {
                if (persistent) persistentFolded = searching || !collapsed;
                else folded = searching || !collapsed;
                if (searching) filter.Clear(); else RebuildHierarchy();
            });
            root.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            root.Padding = new(5, 0, 4, 0);
            AddRow(null, root, persistentHeader: persistent);
            if (collapsed && !searching) return;
            var stack = new Stack<(GameObject obj, int depth)>();
            void PushChildren(GameObject? parent, int depth)
            {
                foreach (var item in children[parent].Reverse())
                    if ((parent != null || persistentMembers.Contains(item) == persistent) &&
                        (!searching || visible.Contains(item))) stack.Push((item, depth));
            }
            PushChildren(null, 0);
            while (stack.TryPop(out var entry))
            {
                var (obj, depth) = entry;
                bool expandable = children.Contains(obj);
                bool open = searching || !collapsedBranches.Contains(obj);
                int indent = Math.Min(60, depth * 14);
                AddRow(obj, ObjectRow(obj, indent, expandable, open, query), indent);
                if (open && expandable) PushChildren(obj, depth + 1);
            }
        }
    }

    void AddRow(GameObject? obj, UIElement content, int indent = 0, bool persistentHeader = false)
    {
        bool active = obj != null && SelectedObjects.Contains(obj);
        var row = new Grid { Background = B("Transparent"), Height = obj == null ? 27 : 24 };
        var background = Box(content, active ? obj == selected ? Active : "#243F57" :
            hierarchy.Children.Count % 2 == 0 ? "#292929" : Bg);
        if (active) { background.BorderBrush = B(obj == selected ? SelectedGold : Accent); background.BorderThickness = new(2, 0, 0, 0); }
        var cue = DropCue().Margin(4);
        row.Tag = new HierarchyRow(obj, cue, indent, persistentHeader);
        row.Children.Add(background);
        if (indent > 0)
            row.Children.Add(new Border
            {
                Width = 1, Background = B(active ? "#4D7598" : "#414141"), IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(9 + indent, 0, 0, 0)
            });
        row.Children.Add(cue);
        row.PreviewMouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            hierarchy.Focus();
            if (!persistentHeader) SceneContextMenu(obj);
        };
        hierarchy.Children.Add(row);
    }

    UIElement ObjectRow(GameObject obj, int indent, bool expandable, bool open, string query)
    {
        bool chosen = SelectedObjects.Contains(obj);
        bool ancestorHidden = obj.Parent is { ActiveInHierarchy: false };
        bool direct = obj.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase);
        var (key, color) = ObjectIcon(obj);
        if (obj.Meshes.Count == 0 && key == "cube")
            (key, color) = expandable ? ("folder", "#DAB58D") : ("cube", Soft);
        var label = Text(obj.Name, chosen ? "#FFFFFF" : !direct ? Muted : query.Length == 0 ? Fg : Accent, 12);
        var name = Btn(Docked(Icon(key, chosen ? SelectedGold : color, 15).Margin(2, 0, 7), null, label),
            obj.Name + (ancestorHidden ? "  ·  父级已禁用" : "  ·  双击聚焦，拖动调整层级"),
            () => { hierarchy.Focus(); ChooseObject(obj, Keyboard.Modifiers, true); });
        name.Height = 24; name.Padding = new(0, 0, 2, 0); name.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        if (!obj.ActiveInHierarchy) name.Opacity = .48;
        name.PreviewMouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            Select(obj); FocusObject(); e.Handled = true;
        };
        Point origin = default;
        name.PreviewMouseLeftButtonDown += (_, e) => origin = e.GetPosition(name);
        name.PreviewMouseMove += (_, e) =>
        {
            if (!name.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed || (e.GetPosition(name) - origin).Length < 5) return;
            name.ReleaseMouseCapture();
            hierarchyDrag = obj;
            hierarchyMoving = SelectedObjects.Contains(obj) ? SelectionRoots() : [obj];
            try { DragDrop.DoDragDrop(name, new DataObject(HierarchyDrag, "row"), DragDropEffects.Move); }
            finally { hierarchyDrag = null; hierarchyMoving = []; ClearDropCue(); }
        };
        var cell = new Grid();
        cell.Children.Add(name);
        if (obj == selected) selectedNameCell = cell;
        var visibility = Btn(Icon(obj.Enabled ? "eye" : "hide", ancestorHidden ? "#59616D" : Muted, 14),
            ancestorHidden ? "父级已禁用，点击切换本对象的启用状态" : obj.Enabled ? "隐藏对象" : "显示对象", () => ShowObject(obj), 25);
        visibility.Height = 24; visibility.Padding = new(0);
        if (obj.Source == World.Camera) visibility.IsEnabled = false;
        var fold = Btn(Icon(open ? "down" : "right", Soft, 13), "展开或收起，按住 Alt 同时操作所有子级", () =>
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) { SetBranches(obj, !open); return; }
            if (open) collapsedBranches.Add(obj); else collapsedBranches.Remove(obj);
            RebuildHierarchy();
        }, 16);
        fold.Padding = new(0); fold.Height = 24;
        if (!expandable) fold.Visibility = Visibility.Hidden;
        fold.IsEnabled = query.Length == 0;
        return Docked(fold.Margin(10 + indent - (chosen ? 2 : 0), 0, 0, 0), visibility, cell);
    }

    void RenameSelected()
    {
        if (hierarchyRenameBox != null) return;
        ShowPane(Pane.Hierarchy);
        RevealSelected();
        if (filter.Text.Length > 0) filter.Clear(); else RebuildHierarchy();
        if (selectedNameCell is not { } cell) return;
        var input = new TextBox { Text = selected.Name, Height = 24, Tag = selected };
        hierarchyRenameBox = input;
        cell.Children.Add(input);
        void Finish(bool commit)
        {
            if (hierarchyRenameBox != input) return;
            CancelHierarchyRename();
            if (commit) RenameObject((GameObject)input.Tag, input.Text);
        }
        input.LostKeyboardFocus += (_, _) => Finish(true);
        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Escape or Key.Enter)) return;
            e.Handled = true;
            Finish(e.Key == Key.Enter);
            hierarchy.Focus();
        };
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (hierarchyRenameBox != input) return;
            if (!input.IsVisible) { CancelHierarchyRename(); return; }
            input.BringIntoView(); input.Focus(); input.SelectAll();
        });
    }

    void CancelHierarchyRename()
    {
        var field = hierarchyRenameBox;
        hierarchyRenameBox = null;
        if (field?.Parent is Grid cell) cell.Children.Remove(field);
    }

    bool RenameObject(GameObject obj, string value)
    {
        string next = value.Trim();
        if (!scene.Objects.Contains(obj) || next.Length == 0 || next == obj.Name) return false;
        Remember();
        obj.Name = next;
        RebuildHierarchy(); RebuildInspector(); RebuildAssets();
        return true;
    }

    void SceneContextMenu(GameObject? obj)
    {
        if (obj == null) { RootMenu(); return; }
        if (obj != selected)
        {
            if (SelectedObjects.Contains(obj)) SelectSet(SelectedObjects, obj);
            else Select(obj);
        }
        ObjectMenu();
    }

    void RootMenu()
    {
        var menu = CreationMenu();
        MenuDivider(menu);
        MenuCommand(menu, "粘贴对象", PasteObjects, "Ctrl+V");
        MenuCommand(menu, "全部展开", () => SetBranches(null, true));
        MenuCommand(menu, "收起所有分组", () => SetBranches(null, false));
        menu.IsOpen = true;
    }

    void ObjectMenu()
    {
        var obj = selected;
        var menu = CreationMenu(obj);
        MenuCommand(menu, "聚焦对象", FocusObject, "F");
        MenuCommand(menu, "重命名", RenameSelected, "F2");
        if (obj.Parent != null || SelectedObjects.Any(o => o.Parent != null))
            MenuCommand(menu, "移至场景根级", () =>
            {
                if (SelectedObjects.Count > 1) MoveBranches(SelectionRoots(), null, null, false);
                else MoveInHierarchy(obj, null);
            });
        if (scene.ChildrenOf(obj).Any())
        {
            MenuCommand(menu, "展开所有子级", () => SetBranches(obj, true));
            MenuCommand(menu, "收起所有子级", () => SetBranches(obj, false));
        }
        if (obj.Source != World.Camera) MenuCommand(menu, obj.Enabled ? "隐藏对象" : "显示对象", () => ShowObject(obj));
        var view = Submenu(menu, "视角对齐");
        MenuCommand(view, "将视角对齐到主摄像机", Home, "Home");
        MenuCommand(view, "主摄像机匹配当前视角", AlignCamera, "Ctrl+Shift+F");
        if (obj.Source is not (World.Camera or World.Light)) MenuCommand(menu, "保存为预制体…", SavePrefab);
        MenuDivider(menu);
        MenuCommand(menu, "粘贴对象", PasteObjects, "Ctrl+V");
        if (SelectedObjects.Any(o => o.Source is not (World.Camera or World.Light)))
        {
            MenuCommand(menu, "复制", CopyObjects, "Ctrl+C");
            MenuCommand(menu, "创建副本", Duplicate, "Ctrl+D");
            MenuCommand(menu, "删除对象", DeleteSelected, "Del");
        }
        menu.IsOpen = true;
    }
}
