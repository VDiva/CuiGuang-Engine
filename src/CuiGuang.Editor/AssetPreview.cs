using System.Numerics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static CuiGuang.Editor.Kit;
using CuiGuang.Core;

namespace CuiGuang.Editor;

partial class Studio
{
    const string DragFormat = "CuiGuang.Asset";
    object? projectDrag;
    AssetPreview? preview;
    readonly TextBlock placementText = Text("", Fg, 11.5);
    readonly TranslateTransform placementOffset = new();
    Border placementTag = null!;
    FrameworkElement contact = null!;

    // The OS only receives a marker. A drag can leave and re-enter the viewport,
    // or end in the hierarchy, without keeping a ghost in the editable scene.
    bool CanDropProjectAsset(DragEventArgs e) =>
        projectDrag != null && e.Data.GetDataPresent(DragFormat);

    void MakeDraggable(Button tile, object resource)
    {
        Point origin = default;
        tile.PreviewMouseLeftButtonDown += (_, e) => origin = e.GetPosition(tile);
        tile.PreviewMouseMove += (_, e) =>
        {
            if (!tile.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
            var delta = e.GetPosition(tile) - origin;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            e.Handled = true;
            tile.ReleaseMouseCapture();
            projectDrag = resource;
            try { DragDrop.DoDragDrop(tile, new DataObject(DragFormat, "asset"), DragDropEffects.Copy); }
            finally { EndAssetPreview(); projectDrag = null; }
        };
    }

    void EnableAssetDrops()
    {
        screen.AllowDrop = true;
        contact = Icon("target", Accent, 19);
        contact.Visibility = Visibility.Collapsed;
        overlay.Children.Add(contact);
        placementTag = Box(placementText.Margin(9, 4), "#EB1C1E23", corner: 4);
        placementTag.BorderThickness = new Thickness(2, 0, 0, 0);
        placementTag.BorderBrush = B(Accent);
        placementTag.RenderTransform = placementOffset;
        placementTag.Visibility = Visibility.Collapsed;
        overlay.Children.Add(placementTag);
        EnableFilePlacement();
        void Over(object sender, DragEventArgs e)
        {
            if (!CanDropProjectAsset(e)) return;
            if (preview == null) BeginAssetPreview(projectDrag!);
            MoveAssetPreview(e.GetPosition(screen));
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        screen.DragEnter += Over;
        screen.DragOver += Over;
        screen.DragLeave += (_, _) => EndAssetPreview();
        screen.Unloaded += (_, _) => EndAssetPreview();
        screen.Drop += (_, e) =>
        {
            if (!CanDropProjectAsset(e)) return;
            if (preview == null) BeginAssetPreview(projectDrag!);
            e.Effects = CommitAssetPreview(e.GetPosition(screen)) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
    }

    // Accept a single external model in the scene as a placement. Multiple
    // files and scene files still bubble up to the regular batch importer.
    void EnableFilePlacement()
    {
        Task<GameObject>? loading = null;
        Point cursor = default;
        void Cancel()
        {
            if (loading == null) return;
            loading = null;
            EndAssetPreview();
            status.Text = "就绪";
        }
        async void Enter(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)
                || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: 1 } files
                || Path.GetExtension(files[0]).ToLowerInvariant() is not (".obj" or ".gltf" or ".glb")) return;
            cursor = e.GetPosition(screen);
            e.Effects = DragDropEffects.Copy; e.Handled = true;
            status.Text = "正在读取  ·  " + Path.GetFileName(files[0]);
            var task = loading = Task.Run(() => LoadModel(files[0]));
            try
            {
                var obj = await task;
                if (loading != task) return;
                BeginAssetPreview(obj); MoveAssetPreview(cursor);
                status.Text = "松开放置  ·  " + obj.Name;
            }
            catch (Exception ex) { if (loading == task) status.Text = "读取失败  ·  " + ex.Message; }
        }
        screen.DragEnter += Enter;
        screen.DragOver += (_, e) =>
        {
            if (loading == null) return;
            cursor = e.GetPosition(screen);
            MoveAssetPreview(cursor);
            e.Effects = DragDropEffects.Copy; e.Handled = true;
        };
        screen.DragLeave += (_, _) => Cancel();
        screen.Unloaded += (_, _) => Cancel();
        screen.Drop += async (_, e) =>
        {
            if (loading == null) return;
            var task = loading;
            var point = e.GetPosition(screen);
            var original = scene;
            e.Effects = DragDropEffects.Copy; e.Handled = true;
            loading = null;
            EndAssetPreview();
            try
            {
                var model = await task;
                if (scene != original || !screen.IsVisible || loading != null || projectDrag != null) return;
                BeginAssetPreview(model);
                if (CommitAssetPreview(point)) { Browse(2); Log("已导入  ·  " + model.Name); }
            }
            catch (Exception ex) { EndAssetPreview(); Report(ex); }
        };
    }

    void DropProjectAsset(GameObject? parent)
    {
        EndAssetPreview();
        if (projectDrag is GameObject model) SpawnModel(model, parent);
        else if (projectDrag is Swatch paint) ApplySwatch(paint, parent);
    }

    sealed class AssetPreview
    {
        public readonly Scene Original, View;
        public readonly GameObject? Model;
        public readonly Swatch? Paint;
        public int Target = -1;
        public Point? Requested;
        public Point? Rendered;
        readonly Vector3 center;
        readonly float radius;
        Vector3 lastNormal;
        float support;

        public AssetPreview(Scene original, object resource)
        {
            Original = original;
            if (resource is GameObject model)
            {
                Model = model.Clone();
                Model.Enabled = true;
                Model.Position = Vector3.Zero;
                (center, radius) = Model.Bounds();
                View = new() { Name = original.Name, SunIntensity = original.SunIntensity, Shadows = original.Shadows };
                View.Objects.AddRange(original.Objects);
                View.Objects.Add(Model);
            }
            else
            {
                Paint = (Swatch)resource;
                // Clone the parent links once. Meshes and their GPU buffers stay shared.
                View = original.Clone();
            }
        }

        public void Resolve(FlyCamera camera, Vector3 ray)
        {
            // Distances along off-axis rays differ from camera-space depth.
            float depth = Vector3.Dot(camera.Forward, ray);
            bool found = World.TryPick(Original, camera.Position, ray, out var hit, .045f / depth, 350 / depth);
            if (Model == null)
            {
                int index = found ? Original.Objects.IndexOf(hit.Object) : -1;
                if (index == Target) return;
                if (Target >= 0)
                {
                    var old = Original.Objects[Target];
                    var copy = View.Objects[Target];
                    copy.Tint = old.Tint; copy.Metallic = old.Metallic; copy.Roughness = old.Roughness;
                }
                Target = index;
                if (index >= 0) Paint!.Apply(View.Objects[index]);
                return;
            }

            if (found) Snap(hit.Position, hit.Normal);
            else
            {
                float distance = ray.Y == 0 ? -1 : -camera.Position.Y / ray.Y;
                if (distance is > .05f and < 150)
                    Snap(camera.Position + ray * distance, ray.Y < 0 ? Vector3.UnitY : -Vector3.UnitY);
                else
                    Model.Position = camera.Position + ray * MathF.Max(4, 2.5f * radius) - center;
            }
        }

        void Snap(Vector3 point, Vector3 normal)
        {
            // Project actual vertices onto the contact normal. This also seats
            // rotated models and meshes with off-centre pivots on slanted faces.
            if (normal != lastNormal)
            {
                var axis = Vector3.TransformNormal(normal, Matrix4x4.Transpose(Model!.World));
                float low = float.MaxValue;
                foreach (var mesh in Model.Meshes)
                    foreach (ref readonly var v in mesh.Vertices.AsSpan())
                        low = MathF.Min(low, Vector3.Dot(axis, v.Position));
                support = Vector3.Dot(center, normal) - low;
                lastNormal = normal;
            }
            Model!.Position = point - center + normal * MathF.Max(.001f, support);
        }
    }

    void BeginAssetPreview(object resource) => preview = new(scene, resource);
    void EndAssetPreview()
    {
        preview = null;
        contact.Visibility = placementTag.Visibility = Visibility.Collapsed;
        overlayWidth = -1;
    }

    void PlacementLabel(AssetPreview drag, Point point)
    {
        string title;
        if (drag.Model is { } model)
        {
            var p = model.WorldPosition;
            title = $"{model.Name}    X {p.X:0.00}    Y {p.Y:0.00}    Z {p.Z:0.00}";
        }
        else
        {
            var name = drag.Target < 0 ? "移到物体上预览" : drag.Original.Objects[drag.Target].Name;
            title = $"{drag.Paint!.Name}    →    {name}";
        }
        if (placementText.Text != title) placementText.Text = title;
        placementText.MaxWidth = Math.Max(64, Math.Min(290, screen.ActualWidth - 26));
        contact.Visibility = placementTag.Visibility = Visibility.Visible;
        Canvas.SetLeft(contact, point.X - 9.5);
        Canvas.SetTop(contact, point.Y - 9.5);
        placementTag.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        placementOffset.X = Math.Max(4, Math.Min(point.X + 17, screen.ActualWidth - placementTag.DesiredSize.Width - 6));
        placementOffset.Y = point.Y + 47 > screen.ActualHeight ? point.Y - 34 : point.Y + 17;
    }

    // DragOver may run hundreds of times per frame. Keep only the latest sample.
    void MoveAssetPreview(Point point)
    {
        if (preview != null) preview.Requested = point;
    }

    Scene PreviewScene()
    {
        var drag = preview;
        if (drag == null) return scene;
        if (drag.Original != scene || scene.Objects.Count != drag.View.Objects.Count - (drag.Model == null ? 0 : 1))
        {
            EndAssetPreview();
            return scene;
        }
        if (drag.Requested is not Point point || screen.ActualWidth < 1 || screen.ActualHeight < 1) return scene;
        if (point != drag.Rendered)
        {
            drag.Resolve(camera, RayAt(point));
            drag.Rendered = point;
            PlacementLabel(drag, point);
            overlayWidth = -1;
        }
        return drag.Model != null || drag.Target >= 0 ? drag.View : scene;
    }

    bool CommitAssetPreview(Point point)
    {
        MoveAssetPreview(point);
        // Flush any coalesced move before the next frame. Insert exactly the
        // object we displayed, with a single history entry at commit time.
        var view = PreviewScene();
        var drag = preview;
        EndAssetPreview();
        if (drag == null || view == scene) return false;
        if (drag.Model != null) Insert(drag.Model);
        else ApplySwatch(drag.Paint!, scene.Objects[drag.Target]);
        return true;
    }
}
