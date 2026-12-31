using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;

namespace CuiGuang.Editor;

partial class Studio
{
    // Runs only under --check. Uses the real WPF visual tree and the same
    // hit testing and command paths as drag/drop. Never writes user layouts.
    async Task CheckWorkspace(Action<string> capture)
    {
        static void Verify(bool ok, string note)
        {
            if (!ok) throw new InvalidOperationException(note);
        }
        // Try a deterministic mix of edge docks, tab merges, reorders and
        // detached windows. Every panel must still occur exactly once.
        var probe = DockLayout.Default();
        Verify(probe.Root is { Vertical: false, A: { Vertical: true, A.Active: Pane.Scene, B.Active: Pane.Project },
            B: { Vertical: true, A.Active: Pane.Hierarchy, B.Active: Pane.Inspector } }, "Default panel positions");
        var previous = new DockLayout
        {
            Root = DockNode.Split(false, .81,
                DockNode.Split(true, .755,
                    DockNode.Split(false, .159 / .81, DockNode.Group(Pane.Hierarchy), DockNode.Group(Pane.Scene, Pane.Game)),
                    DockNode.Group(Pane.Project, Pane.Console)), DockNode.Group(Pane.Inspector))
        };
        Verify(previous.IsPreviousDefault(1580, 960), "Previous factory layout");
        previous.Root.Ratio = .76;
        Verify(!previous.IsPreviousDefault(1580, 960), "Keep user-resized layout");
        ShowPane(Pane.Project);
        UpdateLayout();
        var originalLayout = layout.Encode();
        var viewportHeight = screen.ActualHeight;
        ToggleDrawer();
        UpdateLayout();
        Verify(!projectBody.IsVisible && hierarchy.IsVisible && inspector.IsVisible && screen.ActualHeight > viewportHeight,
            "Collapse content drawer");
        ShowPane(Pane.Console);
        UpdateLayout();
        Verify(console.IsVisible, "Output log reopens collapsed drawer");
        ShowPane(Pane.Project);
        ToggleDrawer();
        ToggleDrawer();
        UpdateLayout();
        Verify(projectBody.IsVisible && layout.Encode() == originalLayout && Math.Abs(screen.ActualHeight - viewportHeight) < 1,
            "Restore drawer and splitter positions");
        var random = new Random(231);
        for (int i = 0; i < 500; i++)
        {
            var pane = (Pane)random.Next(6);
            var side = (DropSide)random.Next(6);
            var nodes = probe.Root.Leaves().ToArray();
            var target = nodes[random.Next(nodes.Length)];
            probe.Move(pane, target, side, random.Next(target.Tabs.Count + 1), new(pane, 80, 90, 310, 280));
            probe = DockLayout.Parse(probe.Encode()) ?? throw new InvalidOperationException("Lost or repeated panel");
        }

        var original = scene.Clone();
        int count = scene.Objects.Count;
        var gate = scene.Objects.First(o => o.Name == "朱漆山门");
        var parent = gate.Parent!;
        var lamp = scene.Objects.First(o => o.Name == "绛纱灯 · 左");
        var before = lamp.WorldPosition;
        Verify(parent != null && lamp.Parent?.Parent == parent, "Sample hierarchy missing");
        SetBranches(null, false);
        int foldedCount = hierarchy.Children.Count;
        Select(lamp);
        Verify(hierarchy.Children.Count > foldedCount && selectedNameCell != null, "Reveal selection");
        Verify(MoveInHierarchy(lamp, parent, gate) && lamp.Parent == parent, "Reparent rejected");
        // Single-precision subtraction and addition of the new parent's offset can round by one ULP.
        Verify(System.Numerics.Vector3.DistanceSquared(lamp.WorldPosition, before) <= 1e-12f,
            $"Reparent changed world position from {before} to {lamp.WorldPosition}");
        Verify(parent!.Children.SequenceEqual(scene.Objects.Where(obj => obj.Parent == parent)) &&
               parent.Children.SkipWhile(obj => obj != lamp).Skip(1).FirstOrDefault() == gate, "Sibling order after reparent");
        Verify(!MoveInHierarchy(parent!, lamp), "Hierarchy cycle");
        Verify(RenameObject(lamp, "移动测试"), "Rename");
        History(false);
        Verify(selected.Name == "绛纱灯 · 左" && selected.Parent?.Name == "山门建筑", "Undo rename");
        History(false);
        Verify(scene.Objects.First(o => o.Name == "绛纱灯 · 左").Parent?.Name == "檐下花灯", "Undo reparent");
        SetBranches(null, true);
        Select(scene.Objects.First(o => o.Name == "山门建筑"));
        int treeSize = scene.DescendantsOf(selected).Count() + 1;
        Duplicate();
        Verify(scene.Objects.Count == count + treeSize, "Subtree duplication");
        DeleteSelected(); Verify(scene.Objects.Count == count, "Subtree delete");
        ReplaceScene(original, null); SetTool(0); UpdateLayout();
        Verify(folders.Children.OfType<Button>().All(x => x.ContextMenu?.Items.Count > 0)
            && tiles.Children.OfType<Button>().All(x => x.ContextMenu?.Items.Count > 0)
            && ((FrameworkElement)panels[Pane.Project].Body).ContextMenu != null, "Project context commands");
        await Task.Delay(250);
        var start = new Point(screen.ActualWidth * .43, screen.ActualHeight * .78);
        var end = new Point(screen.ActualWidth * .55, screen.ActualHeight * .78);
        BeginAssetPreview(primitives[0]); MoveAssetPreview(start);
        var a = PreviewScene().Objects[^1].Position;
        MoveAssetPreview(end);
        var b = PreviewScene().Objects[^1].Position;
        Verify(a != b && scene.Objects.Count == count && past.Count == 0, "Preview mutated scene or did not move");
        await Task.Delay(400);
        Verify(preview != null && PreviewScene() != scene && renderer.TriangleCount == scene.Objects.Sum(o => o.Meshes.Sum(m => m.Indices.Length / 3)) + 12,
            $"Preview not displayed, active {preview != null}, {renderer.TriangleCount} triangles, pivot {b}");
        Verify(placementTag.IsVisible && placementText.Text.Contains("X "), "Preview coordinates");
        capture("placement");
        EndAssetPreview();
        Verify(PreviewScene() == scene && !placementTag.IsVisible && past.Count == 0, "Cancel placement");
        BeginAssetPreview(primitives[0]); MoveAssetPreview(end);
        Verify(CommitAssetPreview(end) && selected.Position == b && past.Count == 1, "Placement mismatch");
        History(false); Verify(scene.Objects.Count == count, "Undo placement");
        BeginAssetPreview(palette[0]); MoveAssetPreview(end);
        var painted = PreviewScene();
        Verify(painted != scene && painted.Objects.Where((o, i) => o.Tint != scene.Objects[i].Tint).Count() == 1,
            "Material hover should affect only one temporary object");
        EndAssetPreview();
        Verify(PreviewScene() == scene, "Material hover not cancelled");
        BeginAssetPreview(palette[0]);
        Verify(CommitAssetPreview(end) && past.Count == 1 && selected.Metallic == palette[0].Metallic, "Commit material");
        History(false);
        Verify(past.Count == 0, "Undo material");
        SetTool(0);
        var saved = layout.Encode();
        Point Aim(Pane p, double x, double y)
        {
            UpdateLayout();
            var area = groups.Single(g => g.Node.Tabs.Contains(p)).Surface;
            return area.PointToScreen(new Point(area.ActualWidth * x, area.ActualHeight * y));
        }
        var gameDrop = Aim(Pane.Scene, .85, .48);
        var tabs = groups.Single(g => g.Node.Tabs.Contains(Pane.Game)).Tabs;
        dockDrag = new(Pane.Game, (Border)tabs.Children[1], new Point());
        PreviewDock(gameDrop);
        Verify(dropTint?.IsVisible == true, "Missing docking preview");
        capture("docking"); EndDockDrag();
        FinishDock(Pane.Game, gameDrop);
        for (int i = 0; i < 40 && gameBitmap == null; i++) await Task.Delay(100);
        Verify(screen.IsVisible && gameScreen.IsVisible && gameBitmap != null
            && layout.Find(Pane.Game) != layout.Find(Pane.Scene), "Split view");
        FinishDock(Pane.Console, Aim(Pane.Inspector, .5, .80));
        await Task.Delay(260); capture("split");
        Verify(console.IsVisible && inspector.IsVisible, "Vertical split");
        FinishDock(Pane.Console, Aim(Pane.Project, .5, .5));
        Verify(layout.Find(Pane.Console) == layout.Find(Pane.Project), "Tab docking");
        ShowPane(Pane.Project);
        ToggleZoom(Pane.Hierarchy);
        Verify(!screen.IsVisible && hierarchy.IsVisible, "Maximize panel");
        ToggleZoom(Pane.Hierarchy);
        FloatPanel(Pane.Hierarchy, PointToScreen(new Point(200, 90)));
        await Task.Delay(100);
        Verify(floatingWindows.Count == 1 && Window.GetWindow(hierarchy) != this, "Floating panel");
        var serialized = layout.Encode();
        Verify(DockLayout.Parse(serialized)?.Encode() == serialized && DockLayout.Parse("{}") == null, "Layout recovery");
        ReturnPanel(Pane.Hierarchy);
        Verify(floatingWindows.Count == 0 && Window.GetWindow(hierarchy) == this, "Redock panel");
        layout = DockLayout.Parse(saved)!;
        BuildWorkspace();
        ShowPane(Pane.Scene);
        Verify(layout.Root.Leaves().Count() == 4 && layout.Windows.Count == 0, "Restore workspace");
    }
}
