using System.Globalization;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CuiGuang.Core;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

internal sealed partial class RigEditor
{
    bool keepMesh = true;
    bool PinMesh => setup && slot < 0 && keepMesh && rig.Slots.Any(s => s.Mesh != null);
    void PlaceJoint(Action change)
    {
        var old = PinMesh ? rig.BindMatrices() : null;
        change();
        if (old != null) rig.PreserveMeshPose(old);
    }

    void ShowLayers(bool show)
    {
        Stop();
        brushing = false;
        layers = show;
        if (show) setup = true;
        slot = show ? rig.Slots.FindLastIndex(s => s.Bone == Bone.Name) : -1;
        Refresh();
    }

    void SelectPart(int index, int part = -1)
    {
        Stop();
        brushing = false;
        bone = index;
        layers = part >= 0;
        if (layers) setup = true;
        slot = part;
        Refresh();
    }

    void Tree()
    {
        hierarchy.Children.Clear();
        int selected = 0;
        void Item(FrameworkElement element, string tip, bool active, Action choose)
        {
            var button = Btn(element, tip, choose);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Height = 26;
            if (active)
            {
                selected = hierarchy.Children.Count;
                button.Background = B(Picked);
            }
            hierarchy.Children.Add(button);
        }

        void Branch(string parent, int depth)
        {
            for (int i = 0; i < rig.Bones.Count; i++)
            {
                var b = rig.Bones[i];
                if (b.Parent != parent) continue;
                int index = i;
                var icon = Icon(depth == 0 ? "target" : "tree", index == bone ? Mint : Ink, 13);
                int count = rig.Slots.Count(s => s.Bone == b.Name);
                var badge = IsTarget(b.Name) ? Text("◆ IK", "#FF9ABB", 11) : Text(count > 0 ? count.ToString() : "", Ink, 11);
                Item(Docked(icon.Margin(Math.Min(80, depth * 13), 0, 7), badge, Text(b.Name, Fg, 12)),
                    b.Name, index == bone, () => SelectPart(index));
                Branch(b.Name, depth + 1);
            }
        }

        if (!layers) Branch("", 0);
        else
        {
            for (int i = rig.Slots.Count - 1; i >= 0; i--)
            {
                int index = i;
                var s = rig.Slots[i];
                var swatch = new Border { Width = 11, Height = 11, CornerRadius = new(3), Background = B(s.Color) };
                Item(Docked(swatch.Margin(5, 0, 8), s.Mesh != null ? Text("网格", Mint, 11) : null, Text(s.Name, Fg, 12)), $"{s.Name}  ·  {s.Bone}",
                    i == slot, () => SelectPart(rig.BoneIndex(s.Bone), index));
            }
            if (rig.Slots.Count == 0) hierarchy.Children.Add(Text("点 + 添加第一个附件", Ink).Margin(12, 10));
        }
        if (selected * 26 < treeScroll.VerticalOffset || (selected + 1) * 26 > treeScroll.VerticalOffset + treeScroll.ViewportHeight)
            treeScroll.ScrollToVerticalOffset(Math.Max(0, selected * 26 - treeScroll.ViewportHeight / 2));
    }

    void AddBone() => Edit(() =>
    {
        var child = new RigBone2D
        {
            Name = Unique("bone", rig.Bones.Select(b => b.Name)), Parent = Bone.Name, X = Bone.Length
        };
        rig.Bones.Add(child);
        setup = overlay = true;
        layers = false;
        slot = -1;
        bone = rig.Bones.Count - 1;
    });

    void DeleteBone()
    {
        if (rig.Ik.Any(ik => ik.Target == Bone.Name || ik.Bones.Contains(Bone.Name)) ||
            rig.Slots.Any(s => s.Mesh?.Vertices.Any(v => v.Weights.Any(w => w.Bone == Bone.Name)) == true))
        { Error("此骨骼在 IK 或网格中使用，请先移除约束或解绑。"); return; }
        if (rig.Bones.Count == 1 || rig.Bones.Any(b => b.Parent == Bone.Name))
        { Error("请至少保留一根骨骼。删除父骨前需要先移走或删除子骨。"); return; }
        Edit(() =>
        {
            string name = Bone.Name;
            int parent = rig.BoneIndex(Bone.Parent);
            rig.Slots.RemoveAll(s => s.Bone == name);
            foreach (var c in rig.Clips) c.Keys.RemoveAll(k => k.Bone == name);
            rig.Bones.RemoveAt(bone);
            bone = Math.Max(0, parent);
        });
    }

    void RenameBone(string value)
    {
        string old = Bone.Name;
        foreach (var b in rig.Bones.Where(b => b.Parent == old)) b.Parent = value;
        foreach (var s in rig.Slots.Where(s => s.Bone == old)) s.Bone = value;
        foreach (var ik in rig.Ik)
        {
            if (ik.Target == old) ik.Target = value;
            for (int i = 0; i < ik.Bones.Length; i++) if (ik.Bones[i] == old) ik.Bones[i] = value;
        }
        foreach (var s in rig.Slots)
            if (s.Mesh != null)
                foreach (var w in s.Mesh.Vertices.SelectMany(v => v.Weights)) if (w.Bone == old) w.Bone = value;
        foreach (var key in rig.Clips.SelectMany(c => c.Keys).Where(k => k.Bone == old)) key.Bone = value;
        Bone.Name = value;
    }

    void Reparent(int index)
    {
        var pose = rig.Pose(null, 0);
        var selected = Bone;
        Matrix3x2.Invert(index < 0 ? Matrix3x2.Identity : pose[index], out var inverse);
        var local = pose[bone] * inverse;
        var x = new Vector2(local.M11, local.M12);
        var y = new Vector2(local.M21, local.M22);
        if (Math.Abs(Vector2.Dot(Vector2.Normalize(x), Vector2.Normalize(y))) > .0001f)
            throw new InvalidDataException("换父骨会产生剪切，请先调整父级的非等比缩放。");
        selected.ScaleX = x.Length();
        selected.ScaleY = local.GetDeterminant() / selected.ScaleX;
        selected.X = local.M31;
        selected.Y = local.M32;
        selected.Rotation = float.RadiansToDegrees(MathF.Atan2(local.M12, local.M11));
        selected.Parent = index < 0 ? "" : rig.Bones[index].Name;
        // Restore parent-first storage, preserving order within the moved subtree.
        var moved = new HashSet<string> { selected.Name };
        foreach (var b in rig.Bones) if (moved.Contains(b.Parent)) moved.Add(b.Name);
        rig.Bones = rig.Bones.OrderBy(b => moved.Contains(b.Name)).ToList();
        bone = rig.Bones.IndexOf(selected);
    }

    void AddSlot() => Edit(() =>
    {
        slot = rig.Slots.Count;
        setup = layers = true;
        rig.Slots.Add(new()
        {
            Name = Unique("part", rig.Slots.Select(s => s.Name)), Bone = Bone.Name, X = Bone.Length / 2,
            Width = Bone.Length, Height = Math.Max(10, Bone.Length * .38f), Shape = "ellipse", Color = Mint
        });
    });

    void PickImage(bool replace)
    {
        var assets = Path.Combine(root, "Assets");
        var dialog = new OpenFileDialog
        {
            Title = "选择项目 Assets 中的透明 PNG", InitialDirectory = assets, Filter = "PNG 图片|*.png"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        Edit(() =>
        {
            var path = ProjectDatabase.Inside(assets, dialog.FileName);
            string texture = Path.GetRelativePath(root, path).Replace('\\', '/');
            preview.Clear();
            var image = preview.Image(texture, "#FFFFFF");
            if (!replace)
            {
                slot = rig.Slots.Count;
                rig.Slots.Add(new()
                {
                    Name = Unique("png", rig.Slots.Select(s => s.Name)), Bone = Bone.Name,
                    Width = image.PixelWidth, Height = image.PixelHeight, X = Bone.Length / 2
                });
            }
            var s = rig.Slots[slot];
            s.Shape = "image";
            s.Color = "#FFFFFF";
            s.Texture = texture;
            setup = layers = true;
        });
    }

    void Order(int offset) => Edit(() =>
    {
        int target = Math.Clamp(slot + offset, 0, rig.Slots.Count - 1);
        (rig.Slots[target], rig.Slots[slot]) = (rig.Slots[slot], rig.Slots[target]);
        slot = target;
    });

    void Header(string caption, string icon = "sliders") =>
        inspector.Children.Add(Caption(icon, caption, Mint).Margin(0, 9, 0, 6));

    void Field(string label, FrameworkElement control)
    {
        var name = Text(label, Ink, 12);
        name.Width = 70;
        inspector.Children.Add(Docked(name, null, control).Margin(0, 2));
    }

    void Input(string label, string text, Action<string> update, bool rebuild = true)
    {
        var box = new TextBox { Text = text, FontSize = 12 };
        box.GotKeyboardFocus += (_, _) => box.SelectAll();
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            if (e.Key == Key.Escape) box.Text = text;
            e.Handled = true;
            Focus();
        };
        box.LostKeyboardFocus += (_, _) =>
        {
            string value = box.Text.Trim();
            if (value == text) return;
            text = value;
            Edit(() => update(value), rebuild);
        };
        Field(label, box);
    }

    void Number(string label, float value, Action<float> update, bool rebuild = false) =>
        Input(label, value.ToString("0.####", CultureInfo.InvariantCulture), s =>
        {
            if (!float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !float.IsFinite(v))
                throw new InvalidDataException("请输入有限数字。");
            update(v);
        }, rebuild);

    void Options(string label, string value, IEnumerable<(string Text, Action Change)> choices)
    {
        Button button = null!;
        button = Btn(Docked(null, Icon("down", Ink, 11), Text(value, Fg, 12)), value, () =>
            Menu(button, choices.Select(c => (c.Text, "", (Action)(() => Edit(c.Change)))).ToArray()));
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Background = B("#161D26");
        Field(label, button);
    }

    string PoseCaption => Bone.Name + (KeyAtTime != null ? "   ·   关键帧" : "   ·   插值姿势");

    void Inspect()
    {
        inspector.Children.Clear();
        if (!setup)
        {
            Header("动作片段", "play");
            Input("名称", CurrentClip.Name, name => CurrentClip.Name = name);
            Number("时长 / 秒", CurrentClip.Duration, value =>
            {
                float ratio = value / CurrentClip.Duration;
                foreach (var k in CurrentClip.Keys) k.Time = Math.Min(value, k.Time * ratio);
                time = Math.Min(value, time * ratio);
                CurrentClip.Duration = value;
            }, true);
            Number("定位 / 秒", time, value => time = Math.Clamp(value, 0, CurrentClip.Duration), true);
            IkInspector();
            poseLabel = Text(PoseCaption, Mint, 12.5, true);
            inspector.Children.Add(Docked(Icon("sliders", Mint).Margin(0, 0, 6), null, poseLabel).Margin(0, 9, 0, 6));
            var key = CurrentClip.Sample(Bone.Name, time);
            Number("位移 X", key.X, v => EnsureKey().X = v);
            Number("位移 Y", key.Y, v => EnsureKey().Y = v);
            Number("旋转 / °", key.Rotation, v => EnsureKey().Rotation = v);
            Number("缩放 X", key.ScaleX, v => EnsureKey().ScaleX = v);
            Number("缩放 Y", key.ScaleY, v => EnsureKey().ScaleY = v);
            string[] curves = ["linear", "smooth", "step"], labels = ["线性", "缓动", "阶梯"];
            Options("过渡", labels[Array.IndexOf(curves, key.Curve)],
                curves.Select((c, i) => (labels[i], (Action)(() => EnsureKey().Curve = c))));
            inspector.Children.Add(Btn("还原绑定姿势", "将当前帧的偏移与旋转置零，缩放恢复为 1", () => Edit(() =>
            {
                var frame = EnsureKey();
                frame.Rotation = frame.X = frame.Y = 0;
                frame.ScaleX = frame.ScaleY = 1;
            })).Margin(0, 6));
            return;
        }

        if (slot < 0)
        {
            Header("绑定骨骼", "tree");
            Input("名称", Bone.Name, RenameBone);
            var excluded = new HashSet<string> { Bone.Name };
            foreach (var b in rig.Bones) if (excluded.Contains(b.Parent)) excluded.Add(b.Name);
            Options("父骨骼", Bone.Parent == "" ? "无" : Bone.Parent,
                rig.Bones.Select((b, i) => (b.Name, Change: (Action)(() => Reparent(i))))
                    .Where(pair => !excluded.Contains(pair.Name)).Prepend(("无", () => Reparent(-1))));
            if (rig.Slots.Any(s => s.Mesh != null))
            {
                var pin = new CheckBox { IsChecked = keepMesh, Content = "调整关节时固定网格", Foreground = B(Ink) };
                pin.Click += (_, _) => keepMesh = pin.IsChecked == true;
                inspector.Children.Add(pin.Margin(0, 5));
            }
            Number("位置 X", Bone.X, v => PlaceJoint(() => Bone.X = v));
            Number("位置 Y", Bone.Y, v => PlaceJoint(() => Bone.Y = v));
            Number("角度 / °", Bone.Rotation, v => PlaceJoint(() => Bone.Rotation = v));
            Number("长度", Bone.Length, v => Bone.Length = v);
            Number("缩放 X", Bone.ScaleX, v => PlaceJoint(() => Bone.ScaleX = v));
            Number("缩放 Y", Bone.ScaleY, v => PlaceJoint(() => Bone.ScaleY = v));
            inspector.Children.Add(Row(Btn(Caption("plus", "子骨"), "", AddBone),
                Btn(Caption("trash", "删除骨骼"), "同时删除此骨骼上的附件和关键帧", DeleteBone)).Margin(0, 5));
            IkInspector();
            Header("骨骼附件", "scene");
            inspector.Children.Add(Row(Btn("＋ 图形", "", AddSlot), Btn("＋ 项目 PNG", "选择 Assets 中的 PNG", () => PickImage(false))));
            foreach (var s in rig.Slots.Where(s => s.Bone == Bone.Name).Reverse())
                inspector.Children.Add(Btn(Text(s.Name, Ink), "编辑此附件", () => SelectPart(bone, rig.Slots.IndexOf(s))));
            return;
        }

        var part = rig.Slots[slot];
        Header("附件图层", "scene");
        Input("名称", part.Name, s => part.Name = s);
        SkinInspector(part);
        Options("绑定骨骼", part.Bone, rig.Bones.Select((b, i) =>
            (b.Name, (Action)(() => { if (!brushing) bone = i; part.Bone = b.Name; }))));
        string[] shapes = ["rect", "ellipse", "triangle", "image"], types = ["矩形", "椭圆", "三角形", "PNG 图片"];
        if (part.Mesh == null) Options("类型", types[Array.IndexOf(shapes, part.Shape)], shapes.Take(3).Select((shape, i) =>
            (types[i], (Action)(() => { part.Shape = shape; part.Texture = ""; }))));
        Field("替换贴图", Btn(Text(part.Texture == "" ? "选择项目 PNG" : Path.GetFileName(part.Texture), Mint, 12),
            part.Texture, () => PickImage(true)));
        Field("着色", ColorPicker.Field(part.Color, false, s => Edit(() => { part.Color = s; preview.Clear(); })));
        if (part.Mesh == null)
        {
            Number("偏移 X", part.X, v => part.X = v);
            Number("偏移 Y", part.Y, v => part.Y = v);
            Number("角度 / °", part.Rotation, v => part.Rotation = v);
            Number("宽度", part.Width, v => part.Width = v);
            Number("高度", part.Height, v => part.Height = v);
        }
        inspector.Children.Add(Row(Btn("上移", "向前一层", () => Order(1)), Btn("下移", "向后一层", () => Order(-1)),
            Btn("置顶", "", () => Order(512)), Tool("trash", "删除附件", () => Edit(() =>
            {
                rig.Slots.RemoveAt(slot);
                slot = -1;
            }))).Margin(0, 6));
    }
}
