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
    readonly bool singleSlot;
    MaterialAsset source;
    readonly Dictionary<int, SurfaceGraph> graphs = [];
    readonly HashSet<int> changed = [], committed = [];
    readonly ContentControl picker = new();
    readonly int[] originalSlots;
    int[] slots = [];
    SurfaceGraph graph = null!;
    SurfaceNode? primary, dragging;
    SurfaceNode? selected
    {
        get => primary;
        set { primary = value; additional.Clear(); }
    }
    int slot, linking;
    Vector2 grip;
    const float CardWidth = 182, CardHeight = 124, OutputWidth = 200, OutputHeight = 344;
    const float EndX = 656, EndY = 90;
    partial void AnimationSettings(MaterialSlot? prior);

    public GraphPanel(GameObject owner) : this(MaterialAsset.Capture(owner), owner.Name, owner) { }

    public GraphPanel(MaterialAsset material, string name, GameObject? owner = null, bool singleSlot = false)
        : base("材质编辑器", "左键框选    ·    C 注释    ·    右键添加或平移    ·    拖线创建节点    ·    Alt + 单击断线    ·    Ctrl+D 复制    ·    P 预览    ·    F 显示全部", 384)
    {
        target = owner; source = material; graphStats.ToolTip = name;
        this.singleSlot = singleSlot;
        originalSlots = singleSlot ? [0] : owner != null ? Enumerable.Range(0, owner.Meshes.Count).ToArray() :
            material.Slots.Keys.Union(material.Graphs.Keys).Append(0).Distinct().Order().ToArray();
        if (!singleSlot)
        {
            Tools.Children.Add(Caption("material", "材质槽").Margin(6));
            Tools.Children.Add(picker);
            if (owner == null) Tools.Children.Add(Tool("plus", "新增下一个空材质槽", () =>
            {
                int next = Enumerable.Range(0, slots.Length + 1).First(i => !slots.Contains(i));
                graphs[next] = SurfaceGraph.FromSlot(source, next);
                changed.Add(next); Switch(next); Checkpoint();
            }));
            Tools.Children.Add(Line());
        }
        var menu = Btn(Caption("plus", "添加节点"), "搜索材质节点    Tab", () => { });
        menu.Background = B(FocusBlue);
        menu.Click += (_, _) => OpenPicker(null, anchor: menu);
        Tools.Children.Add(menu);
        Tools.Children.Add(Tool("trash", "删除所选节点和相连的线    Del", Remove));
        Tools.Children.Add(Line());
        var preset = Btn(Caption("rotate", "预设"), "替换当前槽的草稿，可撤销", () => { });
        preset.Click += (_, _) => Menu(preset,
            ("浏览材质库…", "缩略图", OpenMaterialGallery),
            ("重置为棋盘格", "", () => ReplaceGraph(SurfaceGraph.Create())),
            ("铜绿斑驳", "多通道", () => ReplaceGraph(Patina())),
            ("釉面砖", "遮罩混合", () => ReplaceGraph(GlazedBricks())));
        Tools.Children.Add(preset);
        AuthoringMenu();
        BuildWorkspace();
        board.MouseMove += (_, e) =>
        {
            if (dragging == null || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(board);
            ShiftSelection(new Vector2((float)p.X, (float)p.Y) - grip - dragging.Position);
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
        if (duplicate != null) node.Parameter = null;
        node.Id = next;
        node.Position = Vector2.Clamp(position ?? FreePosition(), new(-10000), new(10000));
        if (duplicate == null)
        {
            if (kind.ValueRange() is { } range) node.Value = range.Default;
            if (kind == SurfaceNodeKind.Radial) node.Frequency = 1;
            if (kind == SurfaceNodeKind.Panner) node.UVScale = new(.12f, 0);
            if (kind == SurfaceNodeKind.Reroute) node.Collapsed = true;
            if (kind == SurfaceNodeKind.Custom) node.Expression = "lerp(a,b,0.5+0.5*sin(time))";
            if (kind == SurfaceNodeKind.Function) node.FunctionName = graph.Functions.FirstOrDefault()?.Name;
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
        if (additional.Count > 0)
        {
            PasteNodes(CopyNodes(), atCursor: false);
            return;
        }
        var position = node.Position + new Vector2(0, CardHeight + 24);
        bool occupied = graph.Nodes.Any(n => Math.Abs(n.Position.X - position.X) < CardWidth + 8 &&
            Math.Abs(n.Position.Y - position.Y) < CardHeight + 8);
        Add(node.Kind, occupied || position.Y > 10000 ? FreePosition() : position, node);
        FitGraph();
    }

    void Remove()
    {
        if (selected == null) return;
        if (IsPicked(solo)) solo = null;
        foreach (var node in Selection()) graph.Remove(node.Id);
        selected = graph.Nodes.LastOrDefault(); linking = 0;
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
            RefreshPreview(source.Slots.GetValueOrDefault(slot), dragging: true);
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
        SelectionTools();
        PinnedFields();
        LayerFields();
        if (selected is { } n && additional.Count == 0)
        {
            var node = Group("节点参数");
            if (n.Kind is SurfaceNodeKind.Color or SurfaceNodeKind.Scalar)
                node.Children.Add(Btn(n.Pinned ? "★ 取消收藏" : "☆ 收藏此参数", "放到细节顶部，随材质保存",
                    () => { n.Pinned = !n.Pinned; Update(); }));
            if (n.Kind is SurfaceNodeKind.Scalar or SurfaceNodeKind.Color)
            {
                var parameter = Entry(n.Parameter ?? "", text =>
                {
                    var name = text.Trim();
                    if (name != "" && graph.Nodes.Any(other => other != n && other.Parameter == name))
                    {
                        Rebuild();
                        Error("此槽已使用这个参数名，请换一个名称。");
                        return;
                    }
                    n.Parameter = name == "" ? null : name;
                    Update();
                });
                parameter.MaxLength = 64;
                parameter.ToolTip = "填写名称后，可在材质实例中单独调整该节点。留空可取消暴露。";
                Property(node, "实例参数名", parameter);
                ParameterSettings(node, n);
            }
            if (n.Kind is SurfaceNodeKind.Texture or SurfaceNodeKind.TextureUV) TextureSettings(node, n);
            ShaderFields(node, n);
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
                    SurfaceNodeKind.Time => "时间倍率", SurfaceNodeKind.Rotator => "转速 圈/秒",
                    SurfaceNodeKind.SmoothStep => "上限", SurfaceNodeKind.Fresnel => "边缘指数",
                    _ => Info(n.Kind).Name
                };
                Property(node, label, LiveNumber(n.Value, v => n.Value = v, range.Min, range.Max, range.Whole,
                    control: n.Kind == SurfaceNodeKind.Scalar ? n.Control : null));
            }
            if (n.Kind == SurfaceNodeKind.Mix)
            {
                if (n.Mask == 0) Property(node, "混合系数", LiveNumber(n.Weight, v => n.Weight = v, 0, 1));
                else Property(node, "遮罩", Btn($"节点 #{n.Mask}", "选中遮罩节点", () => Input(n, Port.Mask)),
                    Tool("close", "断开遮罩并恢复混合系数", () => SetSource(n, Port.Mask, 0), 25));
            }
            if (n.Kind.InputCount() > 0 || n.Kind >= SurfaceNodeKind.UV)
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
            NodeAppearance(node);
        }
        var surfaceFields = Group("表面参数");
        SurfaceField(surfaceFields, Port.Metallic, graph.Metallic, v => graph.Metallic = v);
        SurfaceField(surfaceFields, Port.Roughness, graph.Roughness, v => graph.Roughness = v);
        SurfaceField(surfaceFields, Port.Emission, graph.Emission, v => graph.Emission = v);
        bool tintOnly = graph.TintSource != null;
        var mode = graph.AlphaMode ?? prior?.AlphaMode ?? MaterialAlphaMode.Auto;
        Property(surfaceFields, "透明模式", Choice(["自动", "不透明", "裁剪", "混合"], (int)mode,
            i => { graph.AlphaMode = (MaterialAlphaMode)i; Update(); }));
        if (mode is MaterialAlphaMode.Auto or MaterialAlphaMode.Mask)
            Property(surfaceFields, "裁剪阈值", LiveNumber(graph.AlphaCutoff ?? prior?.AlphaCutoff ?? .5f,
                v => graph.AlphaCutoff = v, 0, 1));
        if (mode == MaterialAlphaMode.Opaque && graph.AlphaInput != 0)
            surfaceFields.Children.Add(Text("不透明模式会忽略不透明度连线。", Gold, 11));
        int[] sizes = [64, 128, 256, 512, 1024, 2048];
        Property(surfaceFields, "烘焙尺寸", Choice(sizes.Select(s => $"{s} × {s}").ToArray(),
            Array.IndexOf(sizes, graph.BakeSize), i => { graph.BakeSize = sizes[i]; Update(); }));
        if (tintOnly) surfaceFields.Children.Add(Text("颜色输出保留原始贴图", Muted, 11).Margin(0, 6));
        if (OriginalTexture(slot) is { } original)
        {
            surfaceFields.Children.Add(Text($"原图   {original.Name}   {original.Width} × {original.Height}", Soft, 11));
            if (!tintOnly) surfaceFields.Children.Add(Btn("恢复原图", "只重连底色，保留其他通道、节点和设置", () =>
            {
                try
                {
                    graph.RestoreAlbedo(SurfaceGraph.FromSlot(source, slot).Nodes[0].Rgb, FreePosition());
                    selected = graph.Nodes.First(n => n.Id == graph.Output);
                    solo = null;
                    Update();
                    FitGraph();
                }
                catch (InvalidDataException ex) { Error(ex.Message); }
            }));
        }
        var texture = Group("纹理设置", false);
        Vector2 tiling = graph.Tiling ?? prior?.Tiling ?? Vector2.One;
        Vector2 offset = graph.Offset ?? prior?.Offset ?? Vector2.Zero;
        Property(texture, "平铺 U", Number(tiling.X, v => { graph.Tiling = new(v, tiling.Y); Update(); }, .01f, 16));
        Property(texture, "平铺 V", Number(tiling.Y, v => { graph.Tiling = new(tiling.X, v); Update(); }, .01f, 16));
        Property(texture, "偏移 U", Number(offset.X, v => { graph.Offset = new(v, offset.Y); Update(); }, -1, 1));
        Property(texture, "偏移 V", Number(offset.Y, v => { graph.Offset = new(offset.X, v); Update(); }, -1, 1));
        if (prior?.Normal != null || graph.NormalInput != 0)
        {
            Property(texture, "法线强度", Number(graph.NormalStrength ?? prior?.NormalStrength ?? 1, v => { graph.NormalStrength = v; Update(); }, 0, 3));
            if (prior?.Normal != null) texture.Children.Add(Text("法线   " + prior.Normal.Name, Soft, 11));
        }
        if (prior?.Orm != null) texture.Children.Add(Text("ORM   " + prior.Orm.Name, Soft, 11));
        AnimationSettings(prior);
        AdvancedSettings(prior);
        ShaderReport();
        if (target == null && !singleSlot)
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
        ?? (!source.Graphs.TryGetValue(i, out var prior) || prior.TintSource != null && prior.AlphaInput == 0
            ? source.Slots.GetValueOrDefault(i)?.Albedo : null);

    MaterialSlot BuildSlot(int i, bool dragging = false)
    {
        var prior = source.Slots.GetValueOrDefault(i)?.Clone() ?? new MaterialSlot();
        prior.Tint ??= source.Tint;
        prior.Albedo = OriginalTexture(i);
        var graph = graphs[i];
        var result = graph.BuildSlot(prior, dragging ? Math.Min(graph.BakeSize, 128) : graph.BakeSize);
        if (graph.TintSource is { } tint)
        {
            // Editing a legacy slot's roughness or UV should not quantize its inherited HDR tint.
            var originalTint = SurfaceGraph.FromSlot(source, i).Nodes[0].Rgb;
            if (tint.Rgb == originalTint)
                result.Tint = source.Slots.GetValueOrDefault(i)?.Tint;
        }
        return result;
    }

    // Text history stores identifiers only. Never copy image data into every slider checkpoint.
    readonly List<TextureMap> images = [];
    sealed record ImageRef(int Slot, int Node, int Index);
    sealed record State(Dictionary<int, SurfaceGraph> Changes, Vector4 Tint, float Metallic, float Roughness,
        List<ImageRef> Textures);
    protected override string Snapshot()
    {
        var changes = changed.ToDictionary(i => i, i => graphs[i].Copy());
        var textures = new List<ImageRef>();
        void Retain(int index,int nodeId,TextureMap map)
        {
            int id = images.FindIndex(image => ReferenceEquals(image, map));
            if (id < 0) { id = images.Count; images.Add(map); }
            textures.Add(new(index, nodeId, id));
        }
        foreach (var (index, draft) in changes)
        {
            if(draft.Finish?.Height is {} height)
            {
                Retain(index,0,height);
                draft.Finish=draft.Finish with {Height=null};
            }
            foreach (var node in draft.Nodes)
            {
                if (node.Texture is not { } map) continue;
                Retain(index,node.Id,map);
                node.Texture=null;
            }
        }
        return Pack(new State(changes, source.Tint, source.Metallic, source.Roughness, textures));
    }
    protected override void Restore(string state)
    {
        graphs.Clear();
        changed.Clear();
        var restored = Unpack<State>(state);
        foreach (var reference in restored.Textures)
        {
            var restoredGraph=restored.Changes[reference.Slot];
            if(reference.Node==0)restoredGraph.Finish=restoredGraph.Finish! with {Height=images[reference.Index]};
            else restoredGraph.Nodes.Single(n => n.Id == reference.Node).Texture = images[reference.Index];
        }
        source = source with { Tint = restored.Tint, Metallic = restored.Metallic, Roughness = restored.Roughness };
        foreach (var (i, draft) in restored.Changes)
        {
            graphs[i] = draft;
            changed.Add(i);
        }
        Switch(slot);
    }

    internal MaterialAsset Build()
    {
        var result = source with { Slots = new(source.Slots), Graphs = new(source.Graphs), OriginalAlbedo = new(source.OriginalAlbedo) };
        // Never bake an unedited legacy slot merely because it was previewed.
        foreach (int i in changed)
        {
            try
            {
                result.Slots[i] = BuildSlot(i);
                result.Graphs[i] = graphs[i].Copy();
                if (OriginalTexture(i) is { } original && !ReferenceEquals(original, result.Slots[i].Albedo)) result.OriginalAlbedo[i] = original;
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
        ExerciseSurfaceEditing();
    }

    void ExerciseSurfaceEditing()
    {
        var sample = new MaterialSlot { AlphaMode = MaterialAlphaMode.Mask, AlphaCutoff = .4f };
        if (MaterialPreview.PixelOpacity(sample, .5f, .7f) != 0 || MaterialPreview.PixelOpacity(sample, .5f, .8f) != 1)
            throw new InvalidOperationException("透明裁剪未使用贴图透明度。");
        sample.AlphaMode = MaterialAlphaMode.Blend;
        if (MaterialPreview.PixelOpacity(sample, .5f, .8f) != .4f)
            throw new InvalidOperationException("混合模式未叠乘颜色和贴图透明度。");

        var brick = graph.Nodes.First(n => n.Kind == SurfaceNodeKind.Bricks);
        var before = thumbnails[brick.Id];
        var first = graph.Nodes.First(n => n.Kind == SurfaceNodeKind.Color);
        first.Rgb ^= 0x0000FF;
        Update();
        if (thumbnails[brick.Id] != before) throw new InvalidOperationException("无关分支的预览被重新烘焙。");
        SelectNodes([brick, graph.Nodes.Single(n => n.Id == brick.A)]);
        MakeComment();
        var count = graph.Nodes.Count;
        Duplicate();
        var copied = Selection();
        if (graph.Nodes.Count != count + 2 || graph.Comments.Count != 2 ||
            copied.Single(n => n.Kind == SurfaceNodeKind.Bricks).A != copied.Single(n => n.Kind == SurfaceNodeKind.Scalar).Id)
            throw new InvalidOperationException("批量复制未保留注释和组内连线。");
        ShiftSelection(new Vector2(28, 36));
        Remove();
        if (graph.Nodes.Count != count || graph.Comments.Count != 1) throw new InvalidOperationException("批量删除遗留注释。");
        Add(SurfaceNodeKind.Texture);
        selected!.Texture = new("透明", 1, 1, [1, 2, 3, 4]);
        selected.SampleAlpha = true;
        Connect(selected, Port.Alpha);
        var snapshot = Snapshot();
        Restore(snapshot);
        if (BuildSlot(slot).Albedo?.Bgra[3] != 4 || graph.Comments.Count != 1)
            throw new InvalidOperationException("撤销快照丢失采样纹理或注释。");
        int previous = graph.Output;
        InsertAtInput(null, Port.BaseColor, new Point(400, 160), SurfaceNodeKind.Invert);
        if (selected == null || selected.A != previous || graph.Output != selected.Id)
            throw new InvalidOperationException("插入节点时未保持原始输入。");
        InsertAtInput(null, Port.Emission, new Point(400, 300), SurfaceNodeKind.Scalar);
        if (selected == null || selected.Id != graph.EmissionInput)
            throw new InvalidOperationException("悬空输入未连接新建的标量。");
        SelectNodes(graph.Nodes);
        var clip = CopyNodes();
        var text = NodeHeader + Pack(new Transfer(clip.Nodes, clip.Comments));
        if (DecodeClip(text)?.Nodes.Length != graph.Nodes.Count || DecodeClip(NodeHeader + "{}") != null)
            throw new InvalidOperationException("节点剪贴板未保留全部节点或未拒绝空数据。");
        graph.Validate();
        var state = Snapshot();
        ReplaceGraph(SurfaceGraph.Create());
        AddCoat("砂尘", 0xB39573, 0, .93f);
        if (graph.Layers.Count != 1 || graph.Nodes.Select(n => n.Position).Distinct().Count() != graph.Nodes.Count)
            throw new InvalidOperationException("添加材质层后没有正确整理节点。");
        graph.CaptureVariant("原始");
        Restore(Snapshot());
        if (graph.Variants.Count != 1 || graph.Layers.Count != 1)
            throw new InvalidOperationException("快照丢失材质层或参数变体。");
        var exportRoot = Directory.CreateTempSubdirectory("CuiGuangPBR-");
        try
        {
            var material = Build();
            System.Threading.Tasks.Task.Run(() => WriteMaps(exportRoot.FullName, material, slot, 16, 0, true, false, .1f, default))
                .GetAwaiter().GetResult();
            if (exportRoot.GetFiles("*.png").Length != 8 || exportRoot.GetFiles("*.json").Length != 1 ||
                ReadImage(exportRoot.GetFiles("*_ORM.png").Single().FullName).Width != 16)
                throw new InvalidOperationException("PBR 贴图组的数量或尺寸不正确。");
            var path = Path.Combine(exportRoot.FullName, "wave.cgfunc");
            SaveFunction(path, new("波形","sin(time)"));
            var destination = SurfaceGraph.Create();
            destination.Functions.Add(new("波形","cos(time)"));
            var imported = ImportFunction(path, destination);
            if (imported.Name == "波形" || imported.Expression != "sin(time)" || ImportFunction(path, destination) != imported ||
                destination.Functions.Count != 2) throw new InvalidOperationException("材质函数跨图导入失败。");
            File.WriteAllText(path, Pack(new SurfaceFunction("无效","a;return b")));
            try { ImportFunction(path, destination); throw new InvalidOperationException("接受了无效的材质函数。"); }
            catch (InvalidDataException) { }
        }
        finally
        {
            foreach (var file in exportRoot.GetFiles()) file.Delete();
            exportRoot.Delete();
        }
        preview.InspectTiling(3);
        if (!preview.IsFlat || preview.Repeat != 3) throw new InvalidOperationException("未启用平铺预览。");
        preview.InspectTiling(1);
        preview.ToggleSurface();
        ReplaceGraph(MaterialTemplates().Single(t => t.Title == "潮汐波面").Graph);
        if (BuildSlot(slot).Shader is not { Dynamic: true, HasVertex: true } || selected?.FunctionName != "波形")
            throw new InvalidOperationException("动态材质没有生成顶点与表面程序。");
        ToggleFold();
        if (!selected.Collapsed || cards[selected].Height >= CardHeight)
            throw new InvalidOperationException("未折叠函数节点。");
        minimapShown = true;
        DrawMinimap();
        if (minimap.Source == null) throw new InvalidOperationException("未生成材质图小地图。");
        minimapShown = null;
        var original = selected.FunctionName;
        selected.FunctionName = "缺失";
        Rebuild(true);
        if (errorNode != selected.Id) throw new InvalidOperationException("函数错误未定位到调用节点。");
        selected.FunctionName = original;
        Restore(state);
        Checkpoint();
    }
}
