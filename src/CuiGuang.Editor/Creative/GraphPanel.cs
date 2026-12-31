using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class GraphPanel : MaterialWorkspace
{
    readonly Canvas board = new() { Width = 854, Height = 510 };
    readonly GameObject? target;
    MaterialAsset source;
    readonly Dictionary<int, SurfaceGraph> graphs = [];
    readonly HashSet<int> changed = [], committed = [];
    readonly ContentControl picker = new();
    readonly int[] originalSlots;
    int[] slots = [];
    SurfaceGraph graph = null!;
    SurfaceNode? selected, dragging;
    int slot, linking;
    Vector2 grip;
    const float CardWidth = 182, CardHeight = 124, OutputWidth = 200, OutputHeight = 184;
    const float EndX = 656, EndY = 142;

    public GraphPanel(GameObject owner) : this(MaterialAsset.Capture(owner), owner.Name, owner) { }

    public GraphPanel(MaterialAsset material, string name, GameObject? owner = null)
        : base("材质编辑器", "右键添加或平移    ·    拖线到空白处添加节点    ·    Alt + 单击断线    ·    Ctrl+D 复制    ·    P 预览    ·    F 显示全部", 384)
    {
        target = owner; source = material; graphStats.ToolTip = name;
        originalSlots = owner != null ? Enumerable.Range(0, owner.Meshes.Count).ToArray() :
            material.Slots.Keys.Union(material.Graphs.Keys).Append(0).Distinct().Order().ToArray();
        Tools.Children.Add(Caption("material", "材质槽").Margin(6));
        Tools.Children.Add(picker);
        if (owner == null) Tools.Children.Add(Tool("plus", "新增下一个空材质槽", () =>
        {
            int next = Enumerable.Range(0, slots.Length + 1).First(i => !slots.Contains(i));
            graphs[next] = SurfaceGraph.FromSlot(source, next);
            changed.Add(next); Switch(next); Checkpoint();
        }));
        Tools.Children.Add(Line());
        var menu = Btn(Caption("plus", "添加节点"), "搜索材质节点    Tab", () => { });
        menu.Background = B(FocusBlue);
        menu.Click += (_, _) => OpenPicker(null, anchor: menu);
        Tools.Children.Add(menu);
        Tools.Children.Add(Tool("trash", "删除所选节点和相连的线    Del", Remove));
        Tools.Children.Add(Line());
        var preset = Btn(Caption("rotate", "预设"), "替换当前槽的草稿，可撤销", () => { });
        preset.Click += (_, _) => Menu(preset,
            ("重置为棋盘格", "", () => ReplaceGraph(SurfaceGraph.Create())),
            ("铜绿斑驳", "多通道", () => ReplaceGraph(Patina())),
            ("釉面砖", "遮罩混合", () => ReplaceGraph(GlazedBricks())));
        Tools.Children.Add(preset);
        BuildWorkspace();
        board.MouseMove += (_, e) =>
        {
            if (dragging == null || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(board);
            MoveNode(dragging, Vector2.Clamp(new Vector2((float)p.X, (float)p.Y) - grip, new(-10000), new(10000)));
        };
        board.MouseLeftButtonUp += (_, _) => board.ReleaseMouseCapture();
        board.LostMouseCapture += (_, e) =>
        {
            if (e.OriginalSource != board) return;
            dragging = null;
            Checkpoint();
        };
        Switch(0);
    }

    internal void ReplaceGraph(SurfaceGraph replacement)
    {
        graphs[slot] = replacement;
        changed.Add(slot);
        Switch(slot);
        Checkpoint();
    }

    internal static SurfaceGraph Patina() => new()
    {
        Nodes =
        [
            new() { Id = 1, Position = new(24, 35), Rgb = 0x084745 },
            new() { Id = 2, Position = new(24, 210), Rgb = 0xFFC381 },
            new() { Id = 3, Position = new(322, 25), Kind = SurfaceNodeKind.Noise, A = 1, B = 2, Frequency = 14 },
            new() { Id = 4, Position = new(322, 182), Kind = SurfaceNodeKind.Scalar, Value = .29f },
            new() { Id = 5, Position = new(322, 339), Kind = SurfaceNodeKind.Scalar, Value = .06f }
        ],
        Output = 3, MetallicInput = 3, RoughnessInput = 4, EmissionInput = 5
    };

    internal static SurfaceGraph GlazedBricks() => new()
    {
        Nodes =
        [
            new() { Id = 1, Position = new(224, 8), Rgb = 0x095154 },
            new() { Id = 2, Position = new(224, 154), Rgb = 0xFCF2D9 },
            new() { Id = 3, Position = new(8, 220), Kind = SurfaceNodeKind.Scalar, Value = .12f },
            new() { Id = 4, Position = new(8, 366), Kind = SurfaceNodeKind.Scalar, Value = .94f },
            new() { Id = 5, Position = new(224, 300), Kind = SurfaceNodeKind.Bricks, A = 3, B = 4, Frequency = 4, Value = .08f },
            new() { Id = 6, Position = new(440, 126), Kind = SurfaceNodeKind.Mix, A = 1, B = 2, Mask = 5 }
        ],
        Output = 6, RoughnessInput = 5, Metallic = 0
    };

    void Switch(int id)
    {
        slots = originalSlots.Union(changed).Order().ToArray();
        slot = slots.Contains(id) ? id : 0;
        int index = Array.IndexOf(slots, slot);
        var names = slots.Select(i => $"{(long)i + 1}   " + (target?.Meshes[i].Material.Name ?? "表面")).ToArray();
        picker.Content = Choice(names, index, i => Switch(slots[i]), 136);
        if (!graphs.TryGetValue(slot, out var existing))
        {
            bool blank = target != null && !source.Slots.ContainsKey(slot) && target.Meshes[slot].BaseColorBgra == null;
            existing = source.Graphs.GetValueOrDefault(slot)?.Copy() ??
                (blank ? SurfaceGraph.Create() : SurfaceGraph.FromSlot(source, slot));
            graphs[slot] = existing;
        }
        graph = existing;
        solo = null;
        selected = graph.Nodes.FirstOrDefault(n => n.Id == graph.Output) ?? graph.Nodes.FirstOrDefault();
        linking = 0;
        details.ScrollToTop();
        Rebuild(refreshSurface: true);
        FitGraph();
    }

    void Add(SurfaceNodeKind kind, Vector2? position = null, SurfaceNode? duplicate = null)
    {
        if (graph.Nodes.Count >= 64) { Error("每个材质槽最多 64 个节点。"); return; }
        int next = Enumerable.Range(1, 65).First(i => graph.Nodes.All(n => n.Id != i));
        int a = selected?.Id ?? graph.Output;
        var node = duplicate?.Copy() ?? new SurfaceNode { Kind = kind };
        node.Id = next;
        node.Position = Vector2.Clamp(position ?? FreePosition(), new(-10000), new(10000));
        if (duplicate == null)
        {
            if (kind.ValueRange() is { } range) node.Value = range.Default;
            if (kind == SurfaceNodeKind.Radial) node.Frequency = 1;
            if (kind.InputCount() >= 1) node.A = a;
            if (kind.InputCount() >= 2) node.B = graph.Nodes.FirstOrDefault(n => n.Id != a)?.Id ?? a;
        }
        graph.Nodes.Add(node); selected = node; linking = 0;
        Update();
        if (position == null) FitGraph();
    }

    void Duplicate()
    {
        if (selected is not { } node) return;
        var position = node.Position + new Vector2(0, CardHeight + 24);
        bool occupied = graph.Nodes.Any(n => Math.Abs(n.Position.X - position.X) < CardWidth + 8 &&
            Math.Abs(n.Position.Y - position.Y) < CardHeight + 8);
        Add(node.Kind, occupied || position.Y > 10000 ? FreePosition() : position, node);
        FitGraph();
    }

    void Remove()
    {
        if (selected == null) return;
        if (solo == selected) solo = null;
        graph.Remove(selected.Id); selected = graph.Nodes.LastOrDefault(); linking = 0;
        Update();
    }

    void Update()
    {
        changed.Add(slot);
        Checkpoint();
        Rebuild(refreshSurface: true);
    }

    void PreviewColor(SurfaceNode node, string hex)
    {
        uint prior = node.Rgb;
        bool temporary = changed.Add(slot);
        try
        {
            node.Rgb = Convert.ToUInt32(hex[1..], 16);
            RefreshPreview(source.Slots.GetValueOrDefault(slot));
        }
        finally
        {
            node.Rgb = prior;
            if (temporary) changed.Remove(slot);
        }
    }

    void SetColor(SurfaceNode node, string hex)
    {
        uint rgb = Convert.ToUInt32(hex[1..], 16);
        if (rgb == node.Rgb) return;
        node.Rgb = rgb;
        Update();
    }

    string? graphError;

    void Rebuild(bool refreshSurface = false)
    {
        if (linking == 0 && dragLink) ReleaseLink();
        var prior = source.Slots.GetValueOrDefault(slot);
        if (refreshSurface)
        {
            BuildThumbnails();
            RefreshPreview(prior);
        }
        PaintGraph();
        Inspector.Children.Clear();
        Status(linking == 0 ? null : $"正在连接节点 {linking}，请选择输入端口，或按 Esc 取消。");
        if (graphError != null && linking == 0) Error(graphError);
        graphStats.Text = graphError == null ? $"{graph.Nodes.Count} 个节点" : "⚠  定位错误";
        graphStats.ToolTip = graphError;
        graphStats.Cursor = graphError == null ? Cursors.Arrow : Cursors.Hand;
        graphStats.Foreground = B(graphError == null ? Soft : "#FFAE89");
        context.Text = selected == null ? "材质输出" : $"{Info(selected.Kind).Name}   #{selected.Id}";
        if (selected is { } n)
        {
            var node = Group("节点参数");
            if (n.Kind == SurfaceNodeKind.Color)
            {
                Property(node, "颜色", ColorEntry($"#{n.Rgb:X6}", false,
                    hex => SetColor(n, hex), hex => PreviewColor(n, hex)));
                var palette = Row();
                foreach (uint color in new uint[] { 0xF9EBC7, 0xDE934F, 0xA9433A, 0x22646C, 0x516FA0, 0x233142, 0x10171F })
                {
                    var swatch = new Border { Background = ColorBrush($"#{color:X6}"), Width = 21, Height = 19, CornerRadius = new(3) };
                    var btn = Btn(swatch, $"#{color:X6}", () => { n.Rgb = color; Update(); }, 27); btn.Padding = new(1);
                    palette.Children.Add(btn);
                }
                node.Children.Add(palette);
            }
            if (n.Kind.IsPattern())
                Property(node, "重复次数", LiveNumber(n.Frequency, v => n.Frequency = v, 1, 128, true));
            if (n.Kind.ValueRange() is { } range)
            {
                var label = n.Kind switch
                {
                    SurfaceNodeKind.Scalar => "数值", SurfaceNodeKind.Dots => "直径占比",
                    SurfaceNodeKind.Bricks => "砖缝宽度", SurfaceNodeKind.Power => "指数",
                    SurfaceNodeKind.Posterize => "色阶数", SurfaceNodeKind.Hue => "色相 (°)",
                    _ => Info(n.Kind).Name
                };
                Property(node, label, LiveNumber(n.Value, v => n.Value = v, range.Min, range.Max, range.Whole));
            }
            if (n.Kind == SurfaceNodeKind.Mix)
            {
                if (n.Mask == 0) Property(node, "混合系数", LiveNumber(n.Weight, v => n.Weight = v, 0, 1));
                else Property(node, "遮罩", Btn($"节点 #{n.Mask}", "选中遮罩节点", () => Input(n, Port.Mask)),
                    Tool("close", "断开遮罩并恢复混合系数", () => SetSource(n, Port.Mask, 0), 25));
            }
            if (n.Kind.InputCount() > 0)
            {
                var hint = Text(Info(n.Kind).Hint, Soft, 11.5);
                hint.TextWrapping = TextWrapping.Wrap;
                node.Children.Add(hint.Margin(0, 4));
            }
            var connect = Btn(Caption("tree", "连接到", Blue), "将此节点连接到材质输出", () => { });
            connect.Click += (_, _) => Menu(connect, Channels.Select(p =>
                (PortLabel(p), SourceOf(null, p) == n.Id ? "已连接" : "", (Action)(() => Connect(n, p)))).ToArray());
            var watch = Btn(Caption("eye", solo == n ? "退出预览" : "预览节点"), "仅预览此节点    P", () => ToggleSolo(n));
            Highlight(watch, solo == n);
            node.Children.Add(Row(watch, connect.Margin(6)).Margin(0, 5, 0, 0));
        }
        var surfaceFields = Group("表面参数");
        SurfaceField(surfaceFields, Port.Metallic, graph.Metallic, v => graph.Metallic = v);
        SurfaceField(surfaceFields, Port.Roughness, graph.Roughness, v => graph.Roughness = v);
        SurfaceField(surfaceFields, Port.Emission, graph.Emission, v => graph.Emission = v);
        bool tintOnly = graph.TintOutput && graph.Nodes.Any(n => n.Id == graph.Output && n.Kind == SurfaceNodeKind.Color);
        surfaceFields.Children.Add(Text(tintOnly ? "颜色输出保留原始贴图" : "保存时烘焙 256 × 256 底色贴图", Muted, 11).Margin(0, 6));
        if (OriginalTexture(slot) is { } original)
        {
            surfaceFields.Children.Add(Text($"原图   {original.Name}   {original.Width} × {original.Height}", Soft, 11));
            if (!tintOnly) surfaceFields.Children.Add(Btn("恢复原图", "切换到底色叠乘原图", () =>
            {
                graphs[slot] = SurfaceGraph.FromSlot(source, slot); changed.Add(slot); Switch(slot); Checkpoint();
            }));
        }
        var texture = Group("纹理设置", false);
        Vector2 tiling = graph.Tiling ?? prior?.Tiling ?? Vector2.One;
        Vector2 offset = graph.Offset ?? prior?.Offset ?? Vector2.Zero;
        Property(texture, "平铺 U", Number(tiling.X, v => { graph.Tiling = new(v, tiling.Y); Update(); }, .01f, 16));
        Property(texture, "平铺 V", Number(tiling.Y, v => { graph.Tiling = new(tiling.X, v); Update(); }, .01f, 16));
        Property(texture, "偏移 U", Number(offset.X, v => { graph.Offset = new(v, offset.Y); Update(); }, -1, 1));
        Property(texture, "偏移 V", Number(offset.Y, v => { graph.Offset = new(offset.X, v); Update(); }, -1, 1));
        if (prior?.Normal != null)
        {
            Property(texture, "法线强度", Number(graph.NormalStrength ?? prior.NormalStrength, v => { graph.NormalStrength = v; Update(); }, 0, 3));
            texture.Children.Add(Text("法线   " + prior.Normal.Name, Soft, 11));
        }
        if (prior?.Orm != null) texture.Children.Add(Text("ORM   " + prior.Orm.Name, Soft, 11));
        if (target == null)
        {
            var defaults = Group("未覆盖槽的默认参数", false);
            Property(defaults, "基础色", ColorEntry(ColorPicker.Hex(source.Tint, source.Tint.W != 1), true, text =>
            {
                Defaults(source with { Tint = UiRichText.SceneColor(text) });
                Checkpoint();
            }));
            Property(defaults, "金属度", Number(Math.Max(0, source.Metallic), v => Defaults(source with { Metallic = v }), 0, 1));
            Property(defaults, "粗糙度", Number(source.Roughness < 0 ? .65f : source.Roughness,
                v => Defaults(source with { Roughness = v }), 0, 1));
            if (!originalSlots.Contains(slot))
                defaults.Children.Add(Btn("取消新增槽", "移除此槽及其所有节点", () =>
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
            catch (InvalidDataException e)
            {
                if (slot!=i) Switch(i);
                CompileError(e); LocateError();
                throw new InvalidDataException($"槽 {i + 1}   ·   {e.Message}", e);
            }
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
        void Resize(int w, int h)
        {
            var size = new Size(w, h);
            Measure(size); Arrange(new Rect(size)); UpdateLayout();
        }
        string original = Snapshot();
        Resize(630, 480);
        if (viewport.ActualWidth < 600 || details.ActualWidth < 240 || viewport.ActualHeight < 160)
            throw new InvalidOperationException("分屏下未保留画布和细节面板。");
        Resize(1320, 760);
        preview.ToggleSurface();
        search.Text = "noise";
        if (!preview.IsFlat || library.ActualWidth < 140 || viewport.ActualHeight < Stage.ActualHeight - 35 || Snapshot() != original)
            throw new InvalidOperationException("材质预览、缩放或节点库异常。");
        preview.ToggleSurface();
        var item = library.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single();
        item.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (selected?.Kind != SurfaceNodeKind.Noise || !thumbnails.ContainsKey(selected.Id))
            throw new InvalidOperationException("未生成噪声节点预览。");
        var incoming = wires.First(w => w.target == selected).path;
        var previousCurve = incoming.Data;
        MoveNode(selected, selected.Position + new Vector2(18, 10));
        if (incoming.Data == previousCurve || Canvas.GetLeft(cards[selected]) != selected.Position.X)
            throw new InvalidOperationException("移动节点后连线没有更新。");
        linking = selected.Id;
        ClickOutput(Port.BaseColor);
        graph.Validate();
        if (graph.Output != 4 || board.Children.Count < 4) throw new InvalidOperationException("材质图节点编辑测试失败。");
        var broken = graph.Nodes.Single(n=>n.Id==graph.Output);
        int originalInput=broken.A;
        broken.A=0; Rebuild(true); LocateError();
        if(errorNode!=broken.Id || selected!=broken) throw new InvalidOperationException("未定位未连接的材质节点。");
        broken.A=originalInput; Rebuild(true);
        float previousFrequency=broken.Frequency;
        var control=(DockPanel)LiveNumber(broken.Frequency,n=>broken.Frequency=n,1,128,true);
        var scrub=control.Children.OfType<Slider>().Single();
        var oldBake=thumbnails[broken.Id];
        scrub.Value=previousFrequency==16 ? 15 : 16;
        if (thumbnails[broken.Id]==oldBake || broken.Frequency==previousFrequency)
            throw new InvalidOperationException("拖动参数未实时烘焙材质节点。");
        scrub.Value=previousFrequency;
        ExerciseChannels();
        var originalNode = selected!;
        int count = graph.Nodes.Count;
        Duplicate();
        if (graph.Nodes.Count != count + 1 || selected == originalNode || selected!.A != originalNode.A ||
            selected.Kind != originalNode.Kind || selected.Id == originalNode.Id || selected.Position == originalNode.Position)
            throw new InvalidOperationException("复制材质节点失败。");
        graph.Validate();

        ReplaceGraph(GlazedBricks());
        var mix = selected!;
        int mask = mix.Mask;
        if (!wires.Any(w => w.target == mix && w.port == Port.Mask && w.source.Id == mask) ||
            BuildSlot(slot).Orm?.Valid != true || !thumbnails.ContainsKey(mix.Id))
            throw new InvalidOperationException("釉面砖预设的混合遮罩未生效。");
        search.Text = "调色 hue";
        library.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single()
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var hue = selected!;
        if (hue.Kind != SurfaceNodeKind.Hue || hue.A != mix.Id || hue.B != 0 ||
            inputs.Values.Count(input => input.node == hue) != 1 || !thumbnails.ContainsKey(hue.Id))
            throw new InvalidOperationException("单输入调色节点的搜索、连接或预览异常。");
        linking = hue.Id;
        Input(mix, Port.Mask);
        if (mix.Mask != mask || linking != 0) throw new InvalidOperationException("遮罩允许了循环连接。");
        SetSource(mix, Port.Mask, 0);
        linking = mask;
        inputs.Single(pair => pair.Value == (mix, Port.Mask)).Key.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (mix.Mask != mask) throw new InvalidOperationException("未能重新连接混合遮罩。");
        Connect(hue, Port.BaseColor);
        graph.Validate();
    }
}
