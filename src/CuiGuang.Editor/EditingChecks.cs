using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;

namespace CuiGuang.Editor;

partial class Studio
{
    // Run synchronously in the existing editor self-check. No user scenes or
    // clipboard entries are modified, even when one of the assertions fails.
    void CheckEditing()
    {
        static void Verify(bool ok, string test)
        {
            if (!ok) throw new InvalidOperationException("Editor interaction: " + test);
        }
        static bool Near(Vector3 a, Vector3 b) => Vector3.DistanceSquared(a, b) < 1e-7f;

        var original = scene;
        var oldSelection = SelectedObjects.ToArray();
        var active = selected;
        var previousAnchor = rangeAnchor;
        var clipboard = objectClipboard;
        var oldPast = past.ToArray(); var oldFuture = future.ToArray();
        var previousState = (tool, localSpace, centerPivot, snapEnabled, dirty, folded, gameView);
        var previousPrefs = (preferences, showGrid, gridStep, angleStep, scaleStep, mouseAction);
        var backupState = (projectBackups.Interval, projectBackups.IsEnabled);
        var previousCamera = (camera.Position, camera.Yaw, camera.Pitch, camera.Orthographic, camera.OrthoHeight, camera.FarPlane);
        var previousFilter = filter.Text;
        var oldBranches = collapsedBranches.ToArray();
        try
        {
            past.Clear(); future.Clear();
            scene = World.Create(false);
            scene.Objects.RemoveAll(o => o.Meshes.Count != 0);
            var group = new GameObject("组") { Position = new(-1, 0, 0) };
            var child = World.Primitive("立方体");
            var other = World.Primitive("立方体"); other.Position = Vector3.UnitX;
            scene.Objects.AddRange([group, child, other]);
            Verify(scene.Reparent(child, group, false), "parenting");
            selected = group; EditorSelectionChanged(group);
            filter.Clear(); folded = false;
            ApplyPreferences(new EditorPreferences
            {
                Grid = true, Snap = true, BackupSeconds = 120, MoveStep = 1, RotateStep = 30,
                ScaleStep = .25f, LookSensitivity = 2, InvertY = true
            }, startup: true);
            Verify(showGrid && snapEnabled && gridStep == 1 && angleStep == 30 && scaleStep == .25f &&
                projectBackups.IsEnabled && projectBackups.Interval.TotalSeconds == 120, "editor preferences");
            camera.Look(0, 0);
            mouseAction = "fly";
            ApplyPointerDelta(new(20, 10));
            mouseAction = "";
            Verify(Math.Abs(camera.Yaw - .16f) < 1e-6f && Math.Abs(camera.Pitch - .08f) < 1e-6f, "look sensitivity and invert Y");
            showGrid = snapEnabled = false;
            ApplyPreferences(preferences with { AutoBackup = false });
            Verify(!projectBackups.IsEnabled && !showGrid && !snapEnabled, "preserve toolbar overrides");
            centerPivot = true; localSpace = snapEnabled = false;
            camera.Look(0, 0); camera.Position = new(0, 0, 7); camera.Orthographic = false;
            SetTool(2); RefreshAll(); UpdateLayout();
            ChooseObject(other, ModifierKeys.Shift, true);
            Verify(SelectedObjects.Count == 3 && SelectionRoots().Length == 2, "range with selected ancestor");
            ChooseObject(group, ModifierKeys.Control, true);
            Verify(SelectedObjects.Count == 2 && !SelectedObjects.Contains(group), "Ctrl toggle");
            ChooseObject(group, ModifierKeys.Control, true);
            var drag = new HandleDrag(this, default, null);
            drag.Move(new Vector3(1, 2, 0));
            Verify(Near(child.WorldPosition, new(0, 2, 0)) && Near(other.WorldPosition, new(2, 2, 0)),
                "selected descendant moved twice");
            drag.Move(Vector3.Zero);
            drag.Rotate(Vector3.UnitY, 90);
            Verify(Near(child.WorldPosition, Vector3.UnitZ) && Near(other.WorldPosition, -Vector3.UnitZ), "group rotation");
            drag.Rotate(Vector3.UnitY, 0);
            drag.Scale(3, 2);
            Verify(child.Scale == Vector3.One && Near(child.WorldPosition, -Vector3.UnitX * 2), "group scale");
            drag.Scale(3, 1);
            Verify(RoundStep(1.29f, .5f) == 1.5f && RoundStep(-38, 15) == -45, "snap steps");

            double w = screen.ActualWidth, h = screen.ActualHeight;
            Verify(w > 1 && h > 1, "scene view missing");
            Verify(ObjectsInBox(new Rect(0, 0, w, h), false).Count == 2, "marquee");
            ToggleProjection();
            var vp = EditorProjection();
            Verify(camera.Orthographic && Project(child.WorldPosition, vp, w, h, out _), "orthographic projection");
            Project(child.WorldPosition, vp, w, h, out var at);
            Verify(World.Pick(scene, RayOriginAt(at), RayAt(at)) == child, "off-axis orthographic ray");
            Verify(ObjectsInBox(new Rect(at.X + 2, at.Y, 1, 1), true).Contains(child), "crossing marquee");
            var corner = Vector3.Transform(child.Meshes[0].Vertices[0].Position, child.World);
            Verify(Project(corner, vp, w, h, out var pixel) &&
                new VertexIndex([child], vp, w, h).Nearest(pixel) != null, "vertex snap");
            UpdateHandles(vp);
            Verify(manipulator.HandleHit(manipulator.Origin + new System.Windows.Vector(70, 0), 2) == 0, "move arrow");
            SetTool(3); UpdateHandles(vp);
            Verify(manipulator.HandleHit(manipulator.Origin + new System.Windows.Vector(48, -48), 3) == 2, "rotation ring");
            SetTool(4); UpdateHandles(vp);
            Verify(manipulator.HandleHit(manipulator.Origin, 4) == 3, "uniform scale");
            CompassClick(1);
            Verify(Near(camera.Forward, -Vector3.UnitY) && Matrix4x4.Invert(EditorProjection(), out _),
                "top view basis");
            CompassClick(2);
            ToggleProjection();
            Verify(!camera.Orthographic, "perspective restore");

            CopyObjects();
            int count = scene.Objects.Count;
            Verify(DuplicateSelection() && scene.Objects.Count == count + 3, "duplicate forest");
            Verify(DeleteSelection() && scene.Objects.Count == count, "delete forest");
            Verify(past.Count == 2, "one undo per group edit");
            scene = World.Create(false); selected = Light;
            PasteObjects();
            Verify(SelectedObjects.Count == 2 && scene.Objects.Count == 6 &&
                scene.Objects.Count(o => o.Parent?.Name == "组") == 1, "cross-scene paste");
            var pasted = scene.Objects.Single(o => o.Parent?.Name == "组");
            pasted.Parent!.Rotation = new Vector3(10, 35, 20);
            pasted.Position = Vector3.UnitX;
            var before = pasted.World;
            Select(pasted); CopyObjects();
            scene = World.Create(false); selected = Light;
            PasteObjects();
            Verify(Near(selected.WorldPosition, before.Translation) &&
                Near(Vector3.TransformNormal(Vector3.UnitZ, selected.World), Vector3.TransformNormal(Vector3.UnitZ, before)),
                "world transform detached from copied parent");

            static void Click(ItemsControl menu, params string[] path)
            {
                foreach (var label in path)
                    menu = menu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, label));
                menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            var root = selected;
            Click(CreationMenu(root), "3D 对象", "胶囊体");
            Verify(selected.Parent == root && selected.Get<ColliderComponent>() != null, "create 3D child");
            Click(CreationMenu(), "2D 对象", "精灵", "圆形");
            Verify(selected.Parent == null && selected.Meshes.Count == 1, "create 2D sprite");
            int objectsBefore = scene.Objects.Count, editsBefore = past.Count;
            Click(CreationMenu(), "UI", "按钮");
            Verify(selected.Parent?.Get<CanvasComponent>() != null && selected.Get<HudComponent>()?.Widget?.Kind == UiKind.Button
                && scene.Objects.Count == objectsBefore + 3 && past.Count == editsBefore + 1, "one edit for canvas, event system and control");
            History(false);
            Verify(scene.Objects.Count == objectsBefore, "undo implicit canvas");
            Click(CreationMenu(), "选择主摄像机");
            Verify(selected == MainCamera && future.Count == 1, "camera selection preserves redo");
            History(true);
            FocusObject();
            DrawCanvasPreview(true, false); UpdateLayout(); DrawCanvasPreview(true, false); UpdateLayout();
            pressPoint = new(screen.ActualWidth * .5, screen.ActualHeight * .5);
            moved = false;
            Verify(SceneUiView().TryProject(selected, out var buttonQuad) && !buttonQuad.Overlay &&
                UiView.Game(scene, (float)screen.ActualWidth, (float)screen.ActualHeight).TryProject(selected, out var gameQuad) &&
                gameQuad.Overlay && gameQuad.A != buttonQuad.A, "screen canvas projected only in scene");
            Verify(PickSceneObject(pressPoint) == selected && BeginCanvasDrag(pressPoint), "canvas preview selection");
            var targetPixel = buttonQuad.Pixel(buttonQuad.Pivot + buttonQuad.AxisX * 20 + buttonQuad.AxisY * 10);
            DragCanvas(new(targetPixel.X, targetPixel.Y));
            EndCanvasDrag(true);
            mouseAction = "";
            Verify(Vector2.Distance(selected.Get<RectTransformComponent>()!.AnchoredPosition, new(20, 10)) < .001f, "drag UI in canvas coordinates");
            History(false);
            Verify(selected.Get<RectTransformComponent>()?.AnchoredPosition == Vector2.Zero, "undo canvas drag");
            var layoutSize = CanvasSize();
            float width = layoutSize.X, height = layoutSize.Y;
            UiLayout.TryResolve(selected, width, height, out var bounds);
            ApplyAnchors(selected, 3, 2, false);
            Verify(UiLayout.TryResolve(selected, width, height, out var anchored)
                && Math.Abs(anchored.X - bounds.X) < .001f && Math.Abs(anchored.Y - bounds.Y) < .001f
                && Math.Abs(anchored.Width - bounds.Width) < .001f && Math.Abs(anchored.Height - bounds.Height) < .001f, "preserve UI bounds");
            ApplyAnchors(selected, 3, 2, true);
            Verify(UiLayout.TryResolve(selected, width, height, out var aligned) && aligned.Width == width && Math.Abs(aligned.Y) < .001f,
                "snap UI to top with horizontal stretch");
            History(false); History(false);
            Verify(selected.Get<RectTransformComponent>()?.AnchorMin == new Vector2(.5f), "undo anchor presets");
            var canvas = selected.Parent!;
            var view = canvas.Get<CanvasComponent>()!;
            UiLayout.SetRenderMode(canvas, view, UnityEngine.RenderMode.WorldSpace);
            canvas.Position = new(50, 50, 0);
            FocusObject();
            canvas.Rotation = new(0, 35, 0);
            DrawCanvasPreview(true, false); UpdateLayout();
            Verify(SceneUiView().TryProject(selected, out var tilted) && tilted.TopLeft.W != tilted.TopRight.W &&
                PickCanvas(pressPoint) == selected, "tilted world button pick");
            var uiFrame = new RenderTargetBitmap((int)screen.ActualWidth, (int)screen.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            uiFrame.Render(sceneUI);
            byte[] pixelColor = new byte[4];
            uiFrame.CopyPixels(new Int32Rect((int)pressPoint.X, (int)pressPoint.Y, 1, 1), pixelColor, 4, 0);
            Verify(pixelColor[3] != 0, "projected world button drawn");
            var caption = selected.Get<HudComponent>()!;
            var originalCaption = caption.Text;
            caption.Text = "<color=#ff0000><b>文字</b></color>";
            bool RedCaption()
            {
                DrawCanvasPreview(true, false); UpdateLayout();
                uiFrame.Clear();
                uiFrame.Render(sceneUI);
                int[] pixels = new int[uiFrame.PixelWidth*uiFrame.PixelHeight];
                uiFrame.CopyPixels(pixels,uiFrame.PixelWidth*4,0);
                return pixels.Any(p => ((p>>16)&255) > 155 && ((p>>8)&255) < 80 && (p&255) < 80);
            }
            Verify(RedCaption(), "rich text projected onto a tilted world button");
            caption.Typography = caption.TextStyle() with { MaxVisibleCharacters=0 };
            Verify(!RedCaption(), "live text visibility refreshes the cached WPF image");
            caption.Text = originalCaption;
            caption.Typography = null;
            var blocker = World.Primitive("立方体");
            blocker.Position = Vector3.Lerp(camera.Position, tilted.WorldCenter, .65f);
            blocker.Scale = new(.2f, .4f, .05f);
            scene.Objects.Add(blocker);
            DrawCanvasPreview(true, false); UpdateLayout();
            uiFrame.Clear();
            uiFrame.Render(sceneUI);
            uiFrame.CopyPixels(new Int32Rect((int)pressPoint.X, (int)pressPoint.Y, 1, 1), pixelColor, 4, 0);
            Verify(pixelColor[3] == 0 && PickSceneObject(pressPoint) == blocker, "mesh hides only the blocked pixels of UI");
            var edge = tilted.Pixel(Vector4.Lerp(Vector4.Lerp(tilted.TopLeft, tilted.BottomLeft, .5f), tilted.Pivot, .5f));
            uiFrame.CopyPixels(new Int32Rect((int)edge.X, (int)edge.Y, 1, 1), pixelColor, 4, 0);
            Verify(pixelColor[3] != 0 && PickCanvas(new(edge.X, edge.Y)) == selected, "uncovered UI remains visible and clickable");
            scene.Objects.Remove(blocker);
            UpdateHandles(EditorProjection(), selected.WorldPosition);
            Verify(manipulator.IsVisible && (manipulator.Origin - pressPoint).Length < 1, "UI gizmo displayed at projected pivot");
            var uiStart = new LocalPose(selected);
            handleDrag = new HandleDrag(this, pressPoint, null);
            handleDrag.Move(Vector3.TransformNormal(new(20, 10, 3), tilted.ParentToWorld));
            Verify(Vector2.Distance(selected.Get<RectTransformComponent>()!.AnchoredPosition, new(20, 10)) < .001f &&
                Math.Abs(selected.Position.Z - 3) < .001f, "XYZ gizmo moves anchored coordinates in rotated world canvas");
            handleDrag.Rotate(Vector3.UnitY, 30);
            handleDrag.Scale(3, 1.5f);
            Verify(Math.Abs(selected.Rotation.Y - 30) < .001f && selected.Scale == new Vector3(1.5f), "UI rotation and scale handles");
            CancelHandleDrag();
            Verify(new LocalPose(selected) == uiStart, "cancel restores UI coordinates");
            Select(canvas);
            Verify(!EditingCanvas, "world canvas supports regular XYZ handles");
            UiLayout.SetRenderMode(canvas, view, UnityEngine.RenderMode.ScreenSpaceCamera);
            Verify(UiView.Game(scene, width, height).TryProject(canvas, out var cameraPlane) && !cameraPlane.Overlay &&
                Vector2.Distance(cameraPlane.C, layoutSize) < .01f, "camera canvas fills game view");
            Click(CreationMenu(canvas), "UI", "面板");
            var panel = selected;
            Click(CreationMenu(panel), "UI", "滑动条");
            Verify(selected.Parent == panel && panel.Parent == canvas && scene.Objects.Count == objectsBefore + 5,
                "preserve nested canvas context");
            Click(CreationMenu(), "创建空对象");
            var entries = ComponentEntries(selected).ToArray();
            var controls = ComponentNode.Tree(entries).Children.Single(c => c.Label == "UI").Children.Single(c => c.Label == "控件");
            var toggle = controls.Children.Single(c => c.Label == "开关").Entry!;
            Verify(toggle.Matches("UI toggle") && toggle.Matches("控件 开关"), "component path and type search");
            static IEnumerable<DependencyObject> Controls(DependencyObject root)
            {
                yield return root;
                foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                    foreach (var nested in Controls(child)) yield return nested;
            }
            var picker = BuildComponentPicker(componentButton, selected);
            void Choose(string name) => Controls(picker.Child).OfType<Button>().Single(b => Equals(b.ToolTip, name))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Choose("UI");
            Choose("布局");
            Choose("返回上一级");
            Choose("控件");
            var search = Controls(picker.Child).OfType<TextBox>().Single();
            search.Text = "物理 sphere";
            Verify(Controls(picker.Child).OfType<Button>().Any(b => Equals(b.ToolTip, "物理/碰撞体/球碰撞体")), "search across folders");
            search.Clear();
            Choose("UI/控件/开关");
            Verify(selected.Get<RectTransformComponent>() != null && selected.Get<HudComponent>()?.Widget?.Kind == UiKind.Toggle,
                "control and layout dependency");
            History(false);
            Verify(selected.Components.Count == 0, "undo component with dependency");
            Select(MainCamera); DrawCanvasPreview(true, false);
        }
        finally
        {
            scene = original;
            selected = active;
            (tool, localSpace, centerPivot, snapEnabled, dirty, folded, gameView) = previousState;
            (preferences, showGrid, gridStep, angleStep, scaleStep, mouseAction) = previousPrefs;
            (projectBackups.Interval, projectBackups.IsEnabled) = backupState;
            (camera.Position, camera.Yaw, camera.Pitch, camera.Orthographic, camera.OrthoHeight, camera.FarPlane) = previousCamera;
            objectClipboard = clipboard;
            past.Clear(); future.Clear();
            for (int i = oldPast.Length - 1; i >= 0; i--) past.Push(oldPast[i]);
            for (int i = oldFuture.Length - 1; i >= 0; i--) future.Push(oldFuture[i]);
            collapsedBranches.Clear(); collapsedBranches.UnionWith(oldBranches);
            selection = oldSelection.ToHashSet(); selectionScene = scene; selectionLead = selected; rangeAnchor = previousAnchor;
            filter.Text = previousFilter;
            RefreshTransformControls(); RefreshAll();
        }
    }
}
