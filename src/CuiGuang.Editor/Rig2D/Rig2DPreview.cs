using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge;

// Shared by the asset tab, project thumbnails and MCP captures. Character coordinates
// have Y up. Flip PNGs in local space so the top row remains at the top after projection.
internal sealed class Rig2DPreview(string projectRoot)
{
    readonly Dictionary<(string, string), BitmapSource?> images = [];
    int pixels;
    internal int Missing => images.Values.Count(image => image == null);
    internal void Clear() { images.Clear(); pixels = 0; }

    internal BitmapSource Image(string texture, string color)
    {
        if (images.GetValueOrDefault((texture, color)) is { } cached) return cached;
        string path = ProjectDatabase.Inside(Path.Combine(projectRoot, "Assets"), Path.Combine(projectRoot, texture));
        using var stream = File.OpenRead(path);
        if (stream.Length > 32 * 1024 * 1024) throw new InvalidDataException("PNG 文件不能超过 32 MiB。");
        var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None).Frames[0];
        int w = frame.PixelWidth, h = frame.PixelHeight;
        if (w > 4096 || h > 4096 || pixels + w * h > 32 * 1024 * 1024)
            throw new InvalidDataException("贴图边长不能超过 4096，当前预览贴图总量不能超过 3200 万像素。");
        var bitmap = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        byte[] buffer = new byte[w * h * 4];
        bitmap.CopyPixels(buffer, w * 4, 0);
        if (!color.Equals("#FFFFFF", StringComparison.OrdinalIgnoreCase))
        {
            var rgb = ((SolidColorBrush)B(color)).Color;
            for (int i = 0; i < buffer.Length; i += 4)
            {
                buffer[i] = (byte)(buffer[i] * rgb.B / 255);
                buffer[i + 1] = (byte)(buffer[i + 1] * rgb.G / 255);
                buffer[i + 2] = (byte)(buffer[i + 2] * rgb.R / 255);
            }
        }
        var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, buffer, w * 4);
        result.Freeze();
        pixels += w * h;
        return images[(texture, color)] = result;
    }

    BitmapSource? Texture(RigSlot2D slot)
    {
        var key = (slot.Texture, slot.Color);
        if (images.TryGetValue(key, out var image)) return image;
        try { return Image(slot.Texture, slot.Color); }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException
            or NotSupportedException or FormatException or InvalidOperationException)
        { return images[key] = null; }
    }

    internal static Matrix3x2 Fit(Rig2D rig, Matrix3x2[] pose, Size size)
    {
        var bounds = Rect.Empty;
        for (int i = 0; i < pose.Length; i++)
        {
            bounds.Union(At(pose[i]));
            bounds.Union(At(pose[i], rig.Bones[i].Length));
        }
        foreach (var slot in rig.Slots)
        {
            if (slot.Mesh is { } mesh)
            {
                foreach (var p in mesh.Deform(rig, pose)) bounds.Union(new Point(p.X, p.Y));
                continue;
            }
            var m = slot.World(rig, pose);
            foreach (var point in Corners(m)) bounds.Union(point);
        }
        var scale = (float)(.80 * Math.Min(size.Width / Math.Max(20, bounds.Width), size.Height / Math.Max(20, bounds.Height)));
        return Matrix3x2.CreateTranslation(-(float)(bounds.X + bounds.Width / 2), -(float)(bounds.Y + bounds.Height / 2))
            * Matrix3x2.CreateScale(scale, -scale) * Matrix3x2.CreateTranslation((float)size.Width / 2, (float)size.Height / 2);
    }

    internal static Point At(Matrix3x2 m, float x = 0, float y = 0) =>
        new(m.M31 + x * m.M11 + y * m.M21, m.M32 + x * m.M12 + y * m.M22);

    static Point[] Corners(Matrix3x2 m) =>
        [At(m, -.5f, -.5f), At(m, .5f, -.5f), At(m, .5f, .5f), At(m, -.5f, .5f)];

    internal static StreamGeometry Polygon(params Point[] points)
    {
        var shape = new StreamGeometry();
        using var ctx = shape.Open();
        ctx.BeginFigure(points[0], true, true);
        for (int i = 1; i < points.Length; ++i) ctx.LineTo(points[i], true, false);
        return shape;
    }

    // Draw each textured triangle with its own affine UV transform. Aliased shared
    // edges keep the background from bleeding through the interior of the mesh.
    static void DrawTexture(DrawingContext dc, RigMesh2D mesh, Point[] points, BitmapSource image)
    {
        var group = new DrawingGroup();
        RenderOptions.SetEdgeMode(group, EdgeMode.Aliased);
        using (var layer = group.Open())
        {
            var ids = mesh.Triangles;
            var unit = new Rect(0, 0, 1, 1);
            for (int i = 0; i < ids.Length; i += 3)
            {
                int j = ids[i], k = ids[i + 1], l = ids[i + 2];
                var a = points[j]; var b = points[k]; var c = points[l];
                var p = mesh.Vertices[j]; var q = mesh.Vertices[k]; var r = mesh.Vertices[l];
                var uv = new Matrix((double)q.U - p.U, (double)q.V - p.V, (double)r.U - p.U, (double)r.V - p.V, p.U, p.V);
                if (!uv.HasInverse)
                {
                    // An imported face may intentionally sample one texel or a line.
                    // Open the collapsed UV axes by a fraction of a texel for WPF.
                    double du = .05 / image.PixelWidth, dv = .05 / image.PixelHeight;
                    if (uv.M11 == 0 && uv.M12 == 0 && uv.M21 == 0 && uv.M22 == 0)
                        uv.M11 = p.U < .5 ? du : -du;
                    if (Math.Abs(uv.M11) + Math.Abs(uv.M12) >= Math.Abs(uv.M21) + Math.Abs(uv.M22))
                    {
                        if (Math.Abs(uv.M11) > Math.Abs(uv.M12)) uv.M22 += r.V < .5 ? dv : -dv;
                        else uv.M21 += r.U < .5 ? du : -du;
                    }
                    else if (Math.Abs(uv.M21) > Math.Abs(uv.M22)) uv.M12 += q.V < .5 ? dv : -dv;
                    else uv.M11 += q.U < .5 ? du : -du;
                    if (!uv.HasInverse) continue;
                }
                uv.Invert();
                var screen = new Matrix(b.X - a.X, b.Y - a.Y, c.X - a.X, c.Y - a.Y, a.X, a.Y);
                layer.PushClip(Polygon(a, b, c));
                layer.PushTransform(new MatrixTransform(uv * screen));
                layer.DrawImage(image, unit);
                layer.Pop();
                layer.Pop();
            }
        }
        dc.DrawDrawing(group);
    }

    static StreamGeometry Wireframe(RigMesh2D mesh, Point[] points)
    {
        // Unify the winding so folds and mixed winding imports still fill as a union.
        var path = new StreamGeometry { FillRule = FillRule.Nonzero };
        using var context = path.Open();
        var ids = mesh.Triangles;
        for (int i = 0; i < ids.Length; i += 3)
        {
            var a = points[ids[i]]; var b = points[ids[i + 1]]; var c = points[ids[i + 2]];
            if (System.Windows.Vector.CrossProduct(b - a, c - a) < 0) (b, c) = (c, b);
            context.BeginFigure(a, true, true);
            context.LineTo(b, true, false);
            context.LineTo(c, true, false);
        }
        return path;
    }

    internal void Draw(DrawingContext dc, Rig2D rig, Matrix3x2[] pose, Matrix3x2 view,
        bool bones, int selected = -1, int slotIndex = -1)
    {
        var unit = new Rect(-.5, -.5, 1, 1);
        StreamGeometry? wire = null;
        for (int i = 0; i < rig.Slots.Count; i++)
        {
            var slot = rig.Slots[i];
            if (slot.Mesh is { } mesh)
            {
                var points = Array.ConvertAll(mesh.Deform(rig, pose), p => At(view, p.X, p.Y));
                var texture = slot.Shape == "image" ? Texture(slot) : null;
                if (texture != null) DrawTexture(dc, mesh, points, texture);
                if (texture == null || slotIndex == i)
                {
                    var geometry = Wireframe(mesh, points);
                    if (texture == null) dc.DrawGeometry(B(slot.Shape == "image" ? "#ED497D" : slot.Color), null, geometry);
                    if (slotIndex == i) wire = geometry;
                }
                continue;
            }
            var m = slot.World(rig, pose) * view;
            dc.PushTransform(new MatrixTransform(m.M11, m.M12, -m.M21, -m.M22, m.M31, m.M32));
            switch (slot.Shape)
            {
                case "ellipse": dc.DrawEllipse(B(slot.Color), null, new(), .5, .5); break;
                case "triangle":
                    dc.DrawGeometry(B(slot.Color), null, Polygon(new(-.5, .5), new(.5, .5), new(0, -.5)));
                    break;
                case "image":
                    if (Texture(slot) is { } image) dc.DrawImage(image, unit);
                    else dc.DrawRectangle(B("#ED497D"), null, unit);
                    break;
                default: dc.DrawRectangle(B(slot.Color), null, unit); break;
            }
            dc.Pop();
        }
        if (wire != null) dc.DrawGeometry(null, new(B("#99FFC15A"), .8), wire);
        else if (slotIndex >= 0)
        {
            var corners = Corners(rig.Slots[slotIndex].World(rig, pose) * view);
            dc.DrawGeometry(null, new(B(SelectedGold), 1.5), Polygon(corners));
            foreach (var p in corners) dc.DrawEllipse(B(SelectedGold), null, p, 3, 3);
        }
        if (!bones) return;
        for (int i = 0; i < pose.Length; ++i) if (i != selected) Bone(i, false);
        if (selected >= 0) Bone(selected, true);

        void Bone(int index, bool active)
        {
            var m = pose[index] * view;
            var start = At(m);
            var tip = At(m, rig.Bones[index].Length);
            var v = tip - start;
            if (v.Length < .01) return;
            var normal = new System.Windows.Vector(-v.Y, v.X) * (Math.Min(4, v.Length * .15) / v.Length);
            var end = start + v * .24;
            var shape = Polygon(start, end + normal, tip, end - normal);
            var tint = B(active ? SelectedGold : "#B37EDEEE");
            dc.DrawGeometry(tint, new(B("#990C1826"), 1), shape);
            dc.DrawEllipse(B("#223347"), new(tint, active ? 2 : 1.5), start, active ? 5 : 3, active ? 5 : 3);
            if (active) dc.DrawEllipse(tint, new(B("#192333"), 1), tip, 4, 4);
        }
    }

    internal static BitmapSource Render(Rig2D rig, string root, RigClip2D? clip, float time, bool bones, int size)
    {
        var visual = new DrawingVisual();
        var preview = new Rig2DPreview(root);
        var pose = rig.Pose(clip, time);
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(B("#1A212C"), null, new(0, 0, size, size));
            preview.Draw(dc, rig, pose, Fit(rig, pose, new(size, size)), bones);
        }
        if (preview.Missing > 0) throw new InvalidDataException("部分角色贴图无法读取，请检查 PNG 路径、尺寸与格式。");
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    internal static byte[] Png(Rig2D rig, string projectRoot, RigClip2D? clip, float time, bool showBones)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Render(rig, projectRoot, clip, time, showBones, 768)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
