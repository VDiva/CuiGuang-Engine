using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

internal sealed partial class RigEditor
{
    bool brushing;
    float radius = 24, strength = .3f;
    Button weightButton = null!;
    bool IsTarget(string name) => rig.Ik.Exists(k => k.Target == name);

    Button Dropdown(string label, string tip, Action<Button> open)
    {
        Button button = null!;
        button = Btn(Row(Text(label, Fg, 12.5, true), Icon("down", Ink, 11).Margin(5, 0, 0)), tip, () =>
        {
            board.Finish();
            open(button);
        });
        return button;
    }

    Button TemplateMenu() => Dropdown("模板", "更换角色草稿，可撤销", b => Menu(b,
        ("空白角色", "", () => Template(Rig2D.Blank())),
        ("星灯示例", "分层", () => Template(Rig2D.Sample())),
        ("星灯 · 围巾与挥手", "蒙皮 + IK", () => Template(Rig2D.RiggedSample()))));

    Button WeightMenu() => weightButton = Dropdown("权重", "选择附件后自动建骨、绑定网格或刷权重", b =>
    {
        if (slot < 0)
        {
            if (rig.Slots.Count == 0) { Mode(true); Error("请先在骨骼上添加图形或项目 PNG。"); return; }
            Menu(b, rig.Slots.Select((s, i) => (s.Name, s.Mesh == null ? s.Bone : "网格", (Action)(() =>
            {
                SelectPart(rig.BoneIndex(s.Bone), i);
                if (s.Mesh != null) Brush();
            }))).Reverse().ToArray());
            return;
        }
        var part = rig.Slots[slot];
        var items = new List<(string, string, Action)>();
        if (part.Mesh != null) items.Add((brushing ? "退出权重笔刷" : "刷权重", part.Name, Brush));
        items.Add((part.Mesh == null ? "绑定现有骨架" : "按现有骨架重算权重", "距离衰减", () => Bind("")));
        items.Add(("按长轴建骨并绑定", "3 骨", () => Bind("auto")));
        items.Add(("正面人形建骨并绑定", "15 骨", () => Bind("humanoid")));
        if (part.Mesh != null) items.Add(("移除网格，恢复刚性附件", "", () => Edit(() => part.Mesh = null)));
        Menu(b, items.ToArray());
    });

    void Bind(string axis) => Edit(() =>
    {
        var part = rig.Slots[slot];
        string[] names = [];
        if (axis != "")
        {
            var prefix = Unique("rig", rig.Bones.Select(b => b.Name.Split('.')[0])) + ".";
            names = rig.AutoRig(part, prefix, axis: axis);
        }
        bool human = axis == "humanoid";
        rig.AutoBind(part, names, human ? 14 : 10, human ? 24 : 8);
        PaintBone(part, names.FirstOrDefault());
        setup = layers = overlay = brushing = true;
    });

    void PaintBone(RigSlot2D part, string? prefer = null)
    {
        var names = part.Mesh!.Vertices.SelectMany(v => v.Weights).GroupBy(w => w.Bone);
        var first = names.MaxBy(g => g.Sum(w => w.Weight))!;
        bone = rig.BoneIndex(prefer ?? first.Key);
    }

    void Brush()
    {
        if (!brushing) { PaintBone(rig.Slots[slot]); overlay = true; }
        brushing = !brushing;
        Refresh();
    }

    void SkinInspector(RigSlot2D part)
    {
        if (part.Mesh == null)
        {
            inspector.Children.Add(Row(Btn("自动绑定", "绑定现有骨骼", () => Bind("")),
                Btn("骨链", "沿附件长轴创建三根骨骼并绑定", () => Bind("auto")),
                Btn("人形", "创建正面人形骨架并绑定", () => Bind("humanoid"))).Margin(0, 5));
            return;
        }
        var mesh = part.Mesh;
        Header($"{mesh.Vertices.Count} 顶点    {mesh.Triangles.Length / 3} 三角形", "tree");
        inspector.Children.Add(Row(Btn(brushing ? "结束笔刷" : "刷权重", "Shift + 左键减弱权重", Brush),
            Btn("重算", "按全部骨骼距离重算权重", () => Bind("")),
            Btn("解绑", "移除网格，恢复刚性附件", () => Edit(() => part.Mesh = null))).Margin(0, 4));
        if (!brushing) return;
        var weights = mesh.Vertices.SelectMany(v => v.Weights).GroupBy(w => w.Bone)
            .ToDictionary(g => g.Key, g => g.Average(w => w.Weight));
        Options("当前骨骼", Bone.Name, rig.Bones.Select((b, i) => (b.Name, Index: i))
            .OrderByDescending(t => weights.GetValueOrDefault(t.Name))
            .Select(t => (t.Name, (Action)(() => bone = t.Index))));
        Number("半径 / px", radius, v => radius = v is >= .1f and <= 8192 ? v : throw new InvalidDataException("半径范围 0.1 至 8192。"));
        Number("强度", strength, v => strength = v is > 0 and <= 1 ? v : throw new InvalidDataException("强度应大于 0 且不超过 1。"));
        inspector.Children.Add(Row(Text("●  0", "#519CFF"), Text("    ●  0.5", Mint), Text("    ●  1", "#FFD358")).Margin(0, 5));
    }

    Button IkMenu() => Dropdown("IK", "对当前骨骼添加约束，或选择已有目标", button =>
    {
        var items = new List<(string, string, Action)>
        {
            ("添加双骨 IK", Bone.Name, () => MakeIk(2)),
            ("添加单骨 IK", Bone.Name, () => MakeIk(1))
        };
        foreach (var ik in rig.Ik) items.Add(("选择 " + ik.Name, ik.Target, () => FocusIk(ik)));
        Menu(button, items.ToArray());
    });

    void MakeIk(int count) => Edit(() =>
    {
        var ik = rig.AddIk(Bone.Name, count);
        bone = rig.BoneIndex(ik.Target);
        layers = setup = false;
        overlay = move = true;
        slot = -1;
    });

    void FocusIk(RigIk2D ik)
    {
        overlay = move = true;
        setup = false;
        SelectPart(rig.BoneIndex(ik.Target));
    }

    void IkInspector()
    {
        foreach (var ik in rig.Ik.Where(k => k.Target == Bone.Name || k.Bones.Contains(Bone.Name)))
        {
            Header(ik.Name, "target");
            Field("目标", Btn(Text(ik.Target, "#FF9ABB", 12), "选择并拖动目标", () => FocusIk(ik)));
            Number("混合 0–1", ik.Mix, v => ik.Mix = v);
            if (ik.Bones.Length > 1)
                Options("弯曲方向", ik.BendPositive ? "正向" : "反向",
                    [("正向", () => ik.BendPositive = true), ("反向", () => ik.BendPositive = false)]);
            inspector.Children.Add(Btn("移除约束，保留目标骨", "保留目标及其动画", () => Edit(() => rig.Ik.Remove(ik))));
        }
    }

    Button MotionMenu() => Dropdown("动作", "根据选中的骨骼或网格生成循环动画", button =>
    {
        void Create(string label, string preset) => Edit(() =>
        {
            var names = new HashSet<string> { Bone.Name };
            if (preset == "wave")
            {
                if (slot >= 0 && rig.Slots[slot].Mesh is { } mesh)
                    names = mesh.Vertices.SelectMany(v => v.Weights).Select(w => w.Bone).ToHashSet();
                else foreach (var b in rig.Bones) if (names.Contains(b.Parent) && !IsTarget(b.Name)) names.Add(b.Name);
            }
            string[] targets = rig.Bones.Where(b => names.Contains(b.Name)).Select(b => b.Name).ToArray();
            var generated = rig.GenerateMotion(targets, Unique(label, rig.Clips.Select(c => c.Name)), preset, 1.6f, preset == "bounce" ? 18 : 14);
            clip = rig.Clips.IndexOf(generated);
            bone = rig.BoneIndex(targets[0]);
            slot = -1;
            layers = setup = false;
            time = 0;
        });
        Menu(button, ("生成波浪", "网格或骨链", () => Create("波浪", "wave")),
            ("生成摆动", Bone.Name, () => Create("摆动", "sway")), ("生成弹跳", Bone.Name, () => Create("弹跳", "bounce")));
    });

    Button SpineMenu() => Dropdown("Spine", "交换项目 Assets 下的 Spine 工程、JSON 与 PNG", b => Menu(b,
        ("导入工程或 JSON…", "替换草稿", () => Exchange(true)),
        ("导入并指定贴图目录…", "", () => Exchange(true, customImages: true)),
        ("导出 Spine 工程…", ".spine", () => Exchange(false, native: true)),
        ("导出 Spine 4.3 JSON…", "JSON + PNG", () => Exchange(false, v43: true)),
        ("导出 Spine 4.2 JSON…", "JSON + PNG", () => Exchange(false))));

    async void Exchange(bool import, bool native = false, bool v43 = false, bool customImages = false)
    {
        Stop();
        var assets = Path.Combine(root, "Assets");
        var window = Window.GetWindow(this);
        FileDialog dialog = import ? new OpenFileDialog { Filter = "Spine 工程或骨架|*.spine;*.json" }
            : new SaveFileDialog { Filter = native ? "Spine 工程|*.spine" : "Spine JSON|*.json",
                DefaultExt = native ? ".spine" : ".json", OverwritePrompt = false };
        dialog.InitialDirectory = assets;
        dialog.Title = import ? "选择项目 Assets 中的 Spine 文件（贴图也需在 Assets 内）" : "在项目 Assets 内导出为新文件";
        if (dialog.ShowDialog(window) != true) return;
        string? images = null;
        if (customImages)
        {
            var folder = new OpenFolderDialog { Title = "选择 Assets 中的 PNG 目录", InitialDirectory = assets };
            if (folder.ShowDialog(window) != true) return;
            images = folder.FolderName;
        }
        string path = dialog.FileName;
        native = path.EndsWith(".spine", StringComparison.OrdinalIgnoreCase);
        try
        {
            ProjectDatabase.Inside(assets, path);
            IsEnabled = false;
            hint.Text = "正在" + (import ? "读取 " : "导出 ") + Path.GetFileName(path) + " …";
            var snapshot = data;
            string[] notes = [];
            var next = await Task.Run(() =>
            {
                if (import)
                    return native ? RigSpineProject.Import(root, path, out notes, images) : RigSpine.Import(root, path, out notes, images);
                var source = JsonSerializer.Deserialize<Rig2D>(snapshot, Rig2D.Json)!;
                notes = native ? RigSpineProject.Export(source, root, path) : RigSpine.Export(source, root, path, v43);
                return null;
            });
            if (next != null)
            {
                if (snapshot != data) throw new IOException("转换中角色已修改，请重新导入。");
                Template(next);
            }
            string status = (import ? "已导入草稿，可撤销或另存为" : "已导出") + "  ·  " + Path.GetFileName(path);
            hint.Text = status;
            hint.Foreground = B(Mint);
            if (notes.Length != 0 && IsLoaded)
                MessageBox.Show(window, string.Join(Environment.NewLine, notes.Take(12)), status, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            Error(ex.Message);
            if (IsLoaded) MessageBox.Show(window, ex.Message, "Spine 交换失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsEnabled = true; }
    }
}
