using System.IO;
using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;
using Wire = System.Windows.Shapes.Path;

namespace CuiGuang.Editor;

sealed partial class GraphPanel : CreativePanel
{
    static readonly string[] Kinds = ["颜色", "棋盘格", "条纹", "渐变", "噪声", "相加", "相乘", "混合"];
    readonly Canvas board = new() { Width = 854, Height = 510 };
    readonly GameObject? target;
    MaterialAsset source;
    readonly string title;
    readonly Dictionary<int, SurfaceGraph> graphs = [];
    readonly HashSet<int> changed = [], committed = [];
    readonly ContentControl picker = new();
    readonly MaterialPreview preview = new(256);
    readonly int[] originalSlots;
    int[] slots = [];
    SurfaceGraph graph = null!;
    SurfaceNode? selected, dragging;
    int slot, linking;
    Vector2 grip;
    const float CardWidth = 166, CardHeight = 120;
    const float EndX = 656, EndY = 173;

    public GraphPanel(GameObject owner) : this(MaterialAsset.Capture(owner), owner.Name, owner) { }

    public GraphPanel(MaterialAsset material, string name, GameObject? owner = null)
        : base("材质编辑器", "material", "右键添加节点或拖动平移  ·  滚轮缩放  ·  单击输出再选输入端口  ·  F 显示全部", customInspector: true)
    {
        target = owner; source = material; title = name;
        originalSlots = owner != null ? Enumerable.Range(0, owner.Meshes.Count).ToArray() :
            material.Slots.Keys.Union(material.Graphs.Keys).Append(0).Distinct().Order().ToArray();
        Tools.Children.Add(Text("材质槽", Soft).Margin(6));
        Tools.Children.Add(picker);
        if (owner == null) Tools.Children.Add(Btn("+ 槽", "新增下一个空材质槽", () =>
        {
            int next = Enumerable.Range(0, slots.Length + 1).First(i => !slots.Contains(i));
            graphs[next] = SurfaceGraph.FromSlot(source, next);
            changed.Add(next); Switch(next); Checkpoint();
        }));
        Tools.Children.Add(Line());
        var menu = Btn(Caption("plus", "新建节点", Cyan), "", () => { });
        menu.Click += (_, _) => Menu(menu, Kinds.Select((name, i) => (name, "", (Action)(() => Add((SurfaceNodeKind)i)))).ToArray());
        Tools.Children.Add(menu);
        Tools.Children.Add(Btn("删除所选", "移除节点和相连的线", Remove));
        Tools.Children.Add(Line());
        Tools.Children.Add(Btn("重置图", "用初始棋盘图替换当前槽的草稿", () =>
        {
            graphs[slot] = SurfaceGraph.Create(); changed.Add(slot); Switch(slot); Checkpoint();
        }));
        BuildWorkspace();
        board.MouseMove += (_, e) =>
        {
            if (dragging == null || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(board);
            dragging.Position = Vector2.Clamp(new Vector2((float)p.X, (float)p.Y) - grip,
                new(-10000), new(10000));
            changed.Add(slot); PaintGraph();
        };
        board.MouseLeftButtonUp += (_, _) => board.ReleaseMouseCapture();
        board.LostMouseCapture += (_, _) => { dragging = null; Checkpoint(); };
        Switch(0);
    }

    void Switch(int id)
    {
        slots = originalSlots.Union(changed).Order().ToArray();
        slot = slots.Contains(id) ? id : 0;
        int index = Array.IndexOf(slots, slot);
        var names = slots.Select(i => $"{(long)i + 1}   " + (target?.Meshes[i].Material.Name ?? "表面")).ToArray();
        picker.Content = Choice(names, index, i => Switch(slots[i]), 146);
        if (!graphs.TryGetValue(slot, out var existing))
        {
            bool blank = target != null && !source.Slots.ContainsKey(slot) && target.Meshes[slot].BaseColorBgra == null;
            existing = source.Graphs.GetValueOrDefault(slot)?.Copy() ??
                (blank ? SurfaceGraph.Create() : SurfaceGraph.FromSlot(source, slot));
            graphs[slot] = existing;
        }
        graph = existing;
        selected = graph.Nodes.FirstOrDefault(n => n.Id == graph.Output) ?? graph.Nodes.FirstOrDefault();
        linking = 0;
        Document.Text = title + "    /    " + names[index];
        Rebuild();
        FitGraph();
    }

    void Add(SurfaceNodeKind kind, Vector2? position = null)
    {
        if (graph.Nodes.Count >= 64) { Error("每个材质槽最多 64 个节点。"); return; }
        int next = Enumerable.Range(1, 65).First(i => graph.Nodes.All(n => n.Id != i));
        int a = selected?.Id ?? graph.Output;
        var node = new SurfaceNode { Kind = kind, Id = next, Position = position ?? FreePosition() };
        if (kind != SurfaceNodeKind.Color)
        {
            node.A = a;
            node.B = graph.Nodes.FirstOrDefault(n => n.Id != a)?.Id ?? a;
        }
        graph.Nodes.Add(node); selected = node; linking = 0;
        Update();
        if (position == null) FitGraph();
    }

    void Remove()
    {
        if (selected == null) return;
        graph.Remove(selected.Id); selected = graph.Nodes.LastOrDefault(); linking = 0;
        Update();
    }

    void Update()
    {
        changed.Add(slot);
        Checkpoint();
        Rebuild();
    }

    void Input(SurfaceNode? destination, bool b)
    {
        if (linking != 0)
        {
            if (destination?.Id == linking) { Error("节点不能连接自身。"); return; }
            if (destination == null) graph.Output = linking;
            else if (b) destination.B = linking;
            else destination.A = linking;
            selected = destination ?? selected; linking = 0; Update();
        }
        else
        {
            selected = destination ?? selected;
            Rebuild(); Status("先单击源节点的「输出 ●」，再单击要连接的输入。");
        }
    }

    void DrawWire(int id, double x, double y)
    {
        if (graph.Nodes.FirstOrDefault(n => n.Id == id) is not { } source) return;
        Point start = new(source.Position.X + CardWidth - 13, source.Position.Y + 97);
        double offset = Math.Max(54, Math.Abs(x - start.X) * .42);
        var bezier = new BezierSegment(new Point(start.X + offset, start.Y), new Point(x - offset, y), new Point(x, y), true);
        var geometry = new PathGeometry([new PathFigure(start, [bezier], false)]);
        board.Children.Add(new Wire { Data = geometry, Stroke = B(selected == source ? Accent : "#549C9F"),
            StrokeThickness = selected == source ? 2.5 : 2, IsHitTestVisible = false });
    }

    void PaintGraph()
    {
        board.Children.Clear();
        foreach (var node in graph.Nodes)
        {
            if (node.Kind == SurfaceNodeKind.Color) continue;
            DrawWire(node.A, node.Position.X + 12, node.Position.Y + 50);
            DrawWire(node.B, node.Position.X + 12, node.Position.Y + 80);
        }
        DrawWire(graph.Output, EndX + 12, EndY + 51);
        foreach (var n in graph.Nodes.OrderBy(n => selected == n))
        {
            var body = new Canvas();
            var header = Box(Text($"   {n.Id}    {Kinds[(int)n.Kind]}", Fg, 13, true), selected == n ? "#39525C" : Slate, 31, 5);
            header.Width = CardWidth - 3; header.Cursor = Cursors.SizeAll;
            header.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                selected = n; linking = 0;
                Point p = e.GetPosition(board);
                grip = new Vector2((float)p.X, (float)p.Y) - n.Position;
                if (board.CaptureMouse()) dragging = n;
                Rebuild();
            };
            At(body, header, 0, 0);
            if (n.Kind == SurfaceNodeKind.Color)
            {
                var swatch = new Border { Background = ColorBrush($"#{n.Rgb:X6}"), CornerRadius = new(5), Width = 140, Height = 37 };
                At(body, swatch, 11, 40); At(body, Text($"#{n.Rgb:X6}", Soft, 11), 10, 89);
            }
            else
            {
                void Port(bool b, int id)
                {
                    var btn = Btn(Text($"●   {(b ? 'B' : 'A')}     {(id > 0 ? id.ToString() : "空")}", id > 0 ? Cyan : Accent),
                        "连接到此输入", () => Input(n, b));
                    At(body, btn, 0, b ? 66 : 36);
                }
                Port(false, n.A); Port(true, n.B);
                if (n.Kind is SurfaceNodeKind.Mix or SurfaceNodeKind.Checker or SurfaceNodeKind.Gradient or SurfaceNodeKind.Noise or SurfaceNodeKind.Stripe)
                    At(body, Text(n.Kind == SurfaceNodeKind.Mix ? $"{n.Weight:P0}" : "× " + F(n.Frequency), Soft, 12), 110, 41);
            }
            var output = Btn(Text("输出  ●", linking == n.Id ? Accent : Cyan, 12, true), "再单击目标输入", () =>
            {
                selected = n; linking = linking == n.Id ? 0 : n.Id; Rebuild();
            });
            At(body, output, 104, 84);
            var card = Box(body, "#282F39", CardHeight, 7);
            card.Width = CardWidth; card.BorderBrush = B(selected == n ? Cyan : "#45505F"); card.BorderThickness = new(1.3);
            card.MouseLeftButtonDown += (_, e) => { selected = n; e.Handled = true; Rebuild(); };
            At(board, card, n.Position.X, n.Position.Y);
        }
        var sink = new StackPanel();
        sink.Children.Add(Box(Text("   表面输出   /   PBR", Accent, 13, true), "#49372D", 31, 4));
        var albedo = Btn(Text("●   底色    " + (graph.Output == 0 ? "未连接" : graph.Output), Cyan), "", () => Input(null, false));
        albedo.HorizontalContentAlignment = HorizontalAlignment.Left;
        sink.Children.Add(albedo.Margin(0, 5));
        sink.Children.Add(Text($"金属度       {F(graph.Metallic)}", Soft).Margin(12, 3));
        sink.Children.Add(Text($"粗糙度       {F(graph.Roughness)}", Soft).Margin(12, 3));
        sink.Children.Add(Text($"自发光       {F(graph.Emission)}", Soft).Margin(12, 3));
        var final = Box(sink, "#282D35", 155, 6); final.Width = 173;
        final.BorderBrush = B("#8A6041"); final.BorderThickness = new(1.3);
        At(board, final, EndX, EndY);
    }

    void Rebuild()
    {
        PaintGraph();
        Inspector.Children.Clear();
        Status(linking == 0 ? null : $"正在连接节点 {linking}  ·  请选择一个输入端口。");
        graphStats.Text = $"{graph.Nodes.Count} 个节点    ·    表面输出 {graph.Output}";
        var prior = source.Slots.GetValueOrDefault(slot);
        try
        {
            var surface = changed.Contains(slot) || prior == null && source.Graphs.ContainsKey(slot)
                ? BuildSlot(slot) : prior;
            if (surface == null && !graph.TintOutput) surface = graph.BuildSlot(null);
            preview.Show(source, surface);
            preview.Visibility = Visibility.Visible;
        }
        catch (InvalidDataException e)
        {
            Error(e.Message);
            preview.Visibility = Visibility.Hidden;
            graphStats.Text = "请检查节点连接";
        }
        if (selected is { } n)
        {
            Section($"节点 {n.Id}    /    {Kinds[(int)n.Kind]}");
            if (n.Kind == SurfaceNodeKind.Color)
            {
                Field("颜色", Entry($"#{n.Rgb:X6}", value =>
                {
                    string hex = value.Trim().TrimStart('#');
                    if (hex.Length == 6 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
                    { n.Rgb = rgb; Update(); }
                    else { Rebuild(); Error("请输入 #RRGGBB 格式的颜色。"); }
                }));
                var palette = Row();
                foreach (uint color in new uint[] { 0xF9EBC7, 0xDE934F, 0xA9433A, 0x22646C, 0x516FA0, 0x233142, 0x10171F })
                {
                    var swatch = new Border { Background = ColorBrush($"#{color:X6}"), Width = 23, Height = 19, CornerRadius = new(3) };
                    var btn = Btn(swatch, $"#{color:X6}", () => { n.Rgb = color; Update(); }, 29); btn.Padding = new(1);
                    palette.Children.Add(btn);
                }
                Inspector.Children.Add(palette);
            }
            else if (n.Kind == SurfaceNodeKind.Mix) Field("混合系数", Number(n.Weight, v => { n.Weight = v; Update(); }, 0, 1));
            else if (n.Kind is not (SurfaceNodeKind.Add or SurfaceNodeKind.Multiply))
                Field("重复次数", Number(n.Frequency, v => { n.Frequency = MathF.Round(v); Update(); }, 1, 128));
            Inspector.Children.Add(Btn("将此节点连接到底色", "", () => { linking = n.Id; Input(null, false); }));
        }
        Section("表面参数");
        Field("金属度", Number(graph.Metallic, v => { graph.Metallic = v; Update(); }, 0, 1));
        Field("粗糙度", Number(graph.Roughness, v => { graph.Roughness = v; Update(); }, 0, 1));
        Field("自发光", Number(graph.Emission, v => { graph.Emission = v; Update(); }, 0, 16));
        bool tintOnly = graph.TintOutput && graph.Nodes.Any(n => n.Id == graph.Output && n.Kind == SurfaceNodeKind.Color);
        Inspector.Children.Add(Text(tintOnly ? "颜色输出保留原始贴图" : "保存时烘焙 256 × 256 底色贴图", Muted, 11).Margin(0, 10));
        if (OriginalTexture(slot) is { } original)
        {
            Inspector.Children.Add(Text($"原图   {original.Name}   {original.Width} × {original.Height}", Soft, 11));
            if (!tintOnly) Inspector.Children.Add(Btn("恢复原图", "切换到底色叠乘原图", () =>
            {
                graphs[slot] = SurfaceGraph.FromSlot(source, slot); changed.Add(slot); Switch(slot); Checkpoint();
            }));
        }
        Section("纹理设置");
        Vector2 tiling = graph.Tiling ?? prior?.Tiling ?? Vector2.One;
        Vector2 offset = graph.Offset ?? prior?.Offset ?? Vector2.Zero;
        Field("平铺 U", Number(tiling.X, v => { graph.Tiling = new(v, tiling.Y); Update(); }, .01f, 16));
        Field("平铺 V", Number(tiling.Y, v => { graph.Tiling = new(tiling.X, v); Update(); }, .01f, 16));
        Field("偏移 U", Number(offset.X, v => { graph.Offset = new(v, offset.Y); Update(); }, -1, 1));
        Field("偏移 V", Number(offset.Y, v => { graph.Offset = new(offset.X, v); Update(); }, -1, 1));
        if (prior?.Normal != null)
        {
            Field("法线强度", Number(graph.NormalStrength ?? prior.NormalStrength, v => { graph.NormalStrength = v; Update(); }, 0, 3));
            Inspector.Children.Add(Text("法线   " + prior.Normal.Name, Soft, 11));
        }
        if (prior?.Orm != null) Inspector.Children.Add(Text("ORM   " + prior.Orm.Name, Soft, 11));
        if (target == null)
        {
            Section("基础参数    /    未覆盖的材质槽");
            Field("基础色", Entry(Hex(source.Tint), text =>
            {
                if (ParseColor(text, source.Tint.W) is { } color) Defaults(source with { Tint = color });
                else { Rebuild(); Error("颜色格式应为 #RRGGBB。"); }
            }));
            Field("金属度", Number(Math.Max(0, source.Metallic), v => Defaults(source with { Metallic = v }), 0, 1));
            Field("粗糙度", Number(source.Roughness < 0 ? .65f : source.Roughness,
                v => Defaults(source with { Roughness = v }), 0, 1));
            if (!originalSlots.Contains(slot))
                Inspector.Children.Add(Btn("取消新增槽", "移除此槽及其所有节点", () =>
                {
                    changed.Remove(slot); graphs.Remove(slot); Switch(0); Checkpoint();
                }));
        }
    }

    void Defaults(MaterialAsset updated)
    {
        source = updated;
        foreach (int i in graphs.Keys.Where(i => !changed.Contains(i) && !source.Graphs.ContainsKey(i)).ToArray())
            graphs.Remove(i);
        Switch(slot);
    }

    TextureMap? OriginalTexture(int i) => source.OriginalAlbedo.GetValueOrDefault(i)
        ?? (!source.Graphs.TryGetValue(i, out var prior) || prior.TintOutput &&
            prior.Nodes.Any(n => n.Id == prior.Output && n.Kind == SurfaceNodeKind.Color)
            ? source.Slots.GetValueOrDefault(i)?.Albedo : null);

    MaterialSlot BuildSlot(int i)
    {
        var prior = source.Slots.GetValueOrDefault(i)?.Clone() ?? new MaterialSlot();
        prior.Tint ??= source.Tint;
        if (OriginalTexture(i) is { } original) prior.Albedo = original;
        var graph = graphs[i];
        var result = graph.BuildSlot(prior);
        if (graph.TintOutput && result.Albedo == prior.Albedo)
        {
            // Editing a legacy slot's roughness or UV should not quantize its inherited HDR tint.
            var originalTint = SurfaceGraph.FromSlot(source, i).Nodes[0].Rgb;
            if (graph.Nodes.First(n => n.Id == graph.Output).Rgb == originalTint)
                result.Tint = source.Slots.GetValueOrDefault(i)?.Tint;
        }
        return result;
    }

    sealed record State(Dictionary<int, SurfaceGraph> Changes, Vector4 Tint, float Metallic, float Roughness);
    protected override string Snapshot() => Pack(new State(changed.ToDictionary(i => i, i => graphs[i]),
        source.Tint, source.Metallic, source.Roughness));
    protected override void Restore(string state)
    {
        graphs.Clear();
        changed.Clear();
        var restored = Unpack<State>(state);
        source = source with { Tint = restored.Tint, Metallic = restored.Metallic, Roughness = restored.Roughness };
        foreach (var (i, draft) in restored.Changes)
        {
            graphs[i] = draft;
            changed.Add(i);
        }
        Switch(slot);
    }

    MaterialAsset Build()
    {
        var result = source with { Slots = new(source.Slots), Graphs = new(source.Graphs), OriginalAlbedo = new(source.OriginalAlbedo) };
        // Never bake an unedited legacy slot merely because it was previewed.
        foreach (int i in changed)
        {
            try
            {
                result.Slots[i] = BuildSlot(i);
                result.Graphs[i] = graphs[i].Copy();
                if (OriginalTexture(i) is { } original && original != result.Slots[i].Albedo) result.OriginalAlbedo[i] = original;
                else result.OriginalAlbedo.Remove(i);
            }
            catch (InvalidDataException e) { throw new InvalidDataException($"槽 {i + 1}   ·   {e.Message}", e); }
        }
        return result;
    }

    void IncludeBlankPreview()
    {
        if (target != null && changed.Count == 0 && committed.Count == 0 && !graph.TintOutput && !source.Graphs.ContainsKey(slot))
        { changed.Add(slot); Checkpoint(); }
    }
    protected override void SaveFile(string path) { IncludeBlankPreview(); Build().Save(path); }
    public override Action Prepare()
    {
        if (target == null) throw new InvalidOperationException("请选择场景对象。");
        IncludeBlankPreview();
        var result = Build();
        return () =>
        {
            var component = target.Components.OfType<MaterialGraphComponent>().FirstOrDefault() ?? target.Add(new MaterialGraphComponent());
            foreach (int i in changed.Union(committed))
            {
                if (result.Graphs.TryGetValue(i, out var authored)) component.Graphs[i] = authored.Copy();
                else component.Graphs.Remove(i);
                if (result.Slots.TryGetValue(i, out var surface)) target.MaterialSlots[i] = surface.Clone();
                else target.MaterialSlots.Remove(i);
                if (result.OriginalAlbedo.TryGetValue(i, out var original)) component.OriginalAlbedo[i] = original;
                else component.OriginalAlbedo.Remove(i);
            }
            if (component.Graphs.Count == 0) target.Components.Remove(component);
            committed.Clear(); committed.UnionWith(changed);
        };
    }

    public override void Exercise()
    {
        Add(SurfaceNodeKind.Noise);
        linking = selected!.Id; Input(null, false);
        graph.Validate();
        if (graph.Output != 4 || board.Children.Count < 4) throw new InvalidOperationException("材质图节点编辑测试失败。");
    }
}
