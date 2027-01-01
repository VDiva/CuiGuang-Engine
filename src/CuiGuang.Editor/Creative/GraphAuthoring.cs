using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class GraphPanel
{
    bool variantsVisible;
    float motionPeriod = 2;
    void SafeEdit(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException
            or System.Text.Json.JsonException or ArgumentException) { Error(e.Message); }
    }

    void AuthoringMenu()
    {
        var add = Btn("图层 ▾", "叠加材质、管理变体、整理节点和导出贴图", () => { });
        Tools.Children.Add(add);
        add.Click += (_, _) => Menu(add,
            ("添加铜锈层", "云纹遮罩", () => AddCoat("铜锈", 0x397C70, .14f, .8f)),
            ("添加砂尘层", "云纹遮罩", () => AddCoat("砂尘", 0xB39573, 0, .93f)),
            ("添加亮漆层", "云纹遮罩", () => AddCoat("亮漆", 0x192939, .16f, .065f)),
            ("用选中节点作遮罩", "新建涂层", () => AddCoat("涂层", 0xA85138, .24f, .36f, selected?.Id ?? -1)),
            ("材质变体", $"{graph.Variants.Count} 组", () =>
            {
                variantsVisible = !variantsVisible;
                Rebuild();
                details.ScrollToTop();
            }),
            ("整理连线与节点", "自动布局", ArrangeNodes),
            ("清理未使用节点", "保留参数和图层", CleanGraph),
            ("导出 PBR 贴图组…", "PNG", () => SafeEdit(() =>
            {
                var material = Build();
                if (!graph.TintOutput && !material.Graphs.ContainsKey(slot))
                {
                    material.Graphs[slot] = graph.Copy();
                    material.Slots[slot] = BuildSlot(slot);
                }
                ExportMaps(material, slot);
            })));
    }

    void UseRecipe(SurfaceGraph next, int focus)
    {
        graph = graphs[slot] = next;
        selected = graph.Nodes.Find(n => n.Id == focus);
        solo = null;
        linking = 0;
        changed.Add(slot);
        Rebuild(true);
        ArrangeNodes();
        details.ScrollToTop();
    }

    void AddCoat(string name, uint color, float metal, float rough, int mask = 0) => SafeEdit(() =>
    {
        var prior = source.Slots.GetValueOrDefault(slot);
        var next = graph.WithLayer(name, color, metal, rough, mask, OriginalTexture(slot),
            prior?.GraphOrmSource is { } saved ? saved.Original : prior?.Orm);
        UseRecipe(next, next.Layers[^1].Opacity);
    });

    void CleanGraph() => SafeEdit(() =>
    {
        int count = graph.RemoveUnused();
        if (count > 0) UseRecipe(graph, graph.Output);
        Status($"已清理 {count} 个未使用的节点，保留收藏、实例参数和材质层。");
    });

    void LayerFields()
    {
        if (variantsVisible || graph.Variants.Count > 0)
        {
            var variants = Group("材质变体", variantsVisible);
            var input = new TextBox { MaxLength = 64, Text = $"变体 {graph.Variants.Count + 1}" };
            var save = Btn("新增", "保存当前实例参数和表面数值，不复制贴图", () => SafeEdit(() =>
            {
                if (graph.Variants.Any(v => v.Name == input.Text.Trim())) { Error("已存在同名变体，请改名或点更新。"); return; }
                graph.CaptureVariant(input.Text);
                Update();
            }));
            variants.Children.Add(Docked(null, save, input));
            variants.Children.Add(Text("记录已命名参数及金属度、粗糙度、发光强度。", Muted, 11).Margin(0,4));
            foreach (var item in graph.Variants)
            {
                var use = Btn(item.Name, "应用变体，可撤销", () =>
                {
                    int missing = graph.ApplyVariant(item);
                    Update();
                    if (missing != 0) Status($"已应用变体，跳过 {missing} 个已删除或已更名的参数。");
                });
                var edit = Btn("更新", "以当前参数替换该变体，可撤销", () => { graph.CaptureVariant(item.Name); Update(); });
                var drop = Tool("close", "删除变体", () => { graph.Variants.Remove(item); Update(); }, 24);
                variants.Children.Add(Docked(null, Row(edit, drop), use).Margin(0, 2));
            }
        }
        if (graph.Layers.Count == 0) return;
        var fields = Group("材质层 · 自上而下");
        foreach (var layer in graph.Layers.AsEnumerable().Reverse())
        {
            int i = graph.Layers.IndexOf(layer);
            var opacity = graph.Nodes.Single(n => n.Id == layer.Opacity);
            var mask = graph.Nodes.Single(n => n.Id == layer.Mask);
            var coat = graph.Nodes.Single(n => n.Id == layer.Color);
            var tint = graph.Nodes.Find(n => n.Id == coat.B && n.Kind == SurfaceNodeKind.Color);
            var options = Btn("操作 ▾", "调整图层次序、替换遮罩或移除图层", () => { });
            void Move(int destination) => SafeEdit(() =>
            {
                if (destination >= graph.Layers.Count) return;
                var next = graph.ReorderLayer(i, destination);
                UseRecipe(next, destination == -1 ? next.Output : opacity.Id);
            });
            options.Click += (_, _) =>
            {
                var menu = new List<(string,string,Action)>
                {
                    ("定位覆盖量", "", () => JumpTo(opacity)),
                    ("定位遮罩", "", () => JumpTo(graph.Nodes.Find(n => n.Id == mask.A) ?? mask)),
                    ("使用选中节点作遮罩", "", () =>
                    {
                        if (selected == null) { Error("请先选中一个遮罩节点。"); return; }
                        if (ConnectionError(selected.Id, mask, Port.A) is { } reason) { Error(reason); return; }
                        SetSource(mask, Port.A, selected.Id);
                    })
                };
                if (i + 1 < graph.Layers.Count) menu.Add(("上移一层", "", () => Move(i+1)));
                if (i > 0) menu.Add(("下移一层", "", () => Move(i-1)));
                menu.Add(("移除该层", "可撤销", () => Move(-1)));
                Menu(options, menu.ToArray());
            };
            var left = Row(Text(layer.Name, Fg, 12, true).Margin(0,0,6));
            if (tint != null)
            {
                var picker = ColorEntry($"#{tint.Rgb:X6}", false, hex => SetColor(tint, hex), hex => PreviewColor(tint, hex));
                picker.Width = 108;
                left.Children.Add(picker);
            }
            fields.Children.Add(Docked(null, options, left).Margin(0,3));
            Property(fields, "覆盖量", LiveNumber(opacity.Value, v => opacity.Value = v, 0, 1, control: opacity.Control));
        }
    }

    void ParameterSettings(StackPanel fields, SurfaceNode node)
    {
        var range = node.Control ?? new();
        void Set(SurfaceControl next)
        {
            if (!next.Valid) { Rebuild(); Error("最小值必须小于最大值，步长应在范围内。"); return; }
            node.Control = next;
            if (node.Kind == SurfaceNodeKind.Scalar) node.Value = next.Snap(node.Value);
            Update();
        }
        if (node.Parameter != null)
        {
            var category = Entry(range.Group, v => Set(range with { Group = v.Trim() }));
            category.MaxLength = 32;
            Property(fields, "参数分类", category);
            if (node.Kind == SurfaceNodeKind.Scalar)
            {
                var min = Number(range.Min, v => Set(range with { Min = v }), 0, 16);
                var max = Number(range.Max, v => Set(range with { Max = v }), 0, 16);
                var step = Number(range.Step, v => Set(range with { Step = v }), 0, 16);
                min.Width = max.Width = step.Width = 49;
                min.ToolTip = "最小值"; max.ToolTip = "最大值"; step.ToolTip = "步长，0 为连续";
                Property(fields, "范围 / 步长", Row(min, max.Margin(2), step.Margin(2)));
            }
        }
        var animate = Btn("往返 ▾", "在当前节点后插入动画与可调目标值", () => { });
        void Animate(bool linear,bool keyed=false) => SafeEdit(() =>
        {
            var next = graph.WithMotion(node.Id, motionPeriod, linear, OriginalTexture(slot));
            if(keyed)
            {
                var nodeTrack=next.Nodes[graph.Nodes.Count+1];
                nodeTrack.Kind=SurfaceNodeKind.KeyTrack;
                nodeTrack.Expression=null;
                nodeTrack.Track=SurfaceTrack.Linear(motionPeriod);
                next.Validate();
            }
            UseRecipe(next, next.Nodes[graph.Nodes.Count+(keyed?1:0)].Id);
            OpenEnginePreview();
        });
        animate.Click += (_, _) => Menu(animate,
            ("关键帧时间轴","线性插值",()=>Animate(true,true)),
            ("平滑往返", "余弦", () => Animate(false)), ("匀速往返", "线性", () => Animate(true)));
        Property(fields, "动画周期 秒", Number(motionPeriod, v => motionPeriod = v, .05f, 600), animate);
    }

    static void SaveFunction(string path, SurfaceFunction f)
    {
        if (string.IsNullOrWhiteSpace(f.Name) || f.Name.Length > 64) throw new InvalidDataException("函数名应在 1 到 64 字内。");
        _ = new SurfaceFormula(f.Expression);
        File.WriteAllText(path, Pack(f));
    }

    static SurfaceFunction ImportFunction(string path, SurfaceGraph destination)
    {
        if (new FileInfo(path).Length > 16384) throw new InvalidDataException("函数文件过大。");
        var f = Unpack<SurfaceFunction>(File.ReadAllText(path));
        if (f == null || string.IsNullOrWhiteSpace(f.Name) || f.Name.Length > 64) throw new InvalidDataException("无效的函数名。");
        _ = new SurfaceFormula(f.Expression);
        if (destination.Functions.Contains(f)) return f;
        if (destination.Functions.Count >= 64) throw new InvalidDataException("每槽最多 64 个函数。");
        string root = f.Name[..Math.Min(f.Name.Length, 60)];
        for (int n = 2; destination.Functions.Any(item => item.Name == f.Name); n++)
        {
            f = f with { Name = root + " " + n };
            if (destination.Functions.Contains(f)) return f;
        }
        destination.Functions.Add(f);
        return f;
    }

    void FunctionFiles(StackPanel group, SurfaceNode node, SurfaceFunction? shared, string expression)
    {
        const string filter = "淬光材质函数|*.cgfunc";
        var export = Btn("导出函数…", "单独保存数学表达式，供其他材质复用", () => SafeEdit(() =>
        {
            _ = new SurfaceFormula(expression);
            var save = new SaveFileDialog { Filter=filter, DefaultExt=".cgfunc", FileName="材质函数" };
            if (save.ShowDialog(Window.GetWindow(this)) != true) return;
            var label = shared?.Name ?? Path.GetFileNameWithoutExtension(save.FileName);
            SaveFunction(save.FileName, new(label, expression));
        }));
        var import = Btn("载入函数…", "保留输入，替换当前节点的公式。同名异式将自动改名", () => SafeEdit(() =>
        {
            var open = new OpenFileDialog { Filter=filter };
            if (open.ShowDialog(Window.GetWindow(this)) != true) return;
            var f = ImportFunction(open.FileName, graph);
            node.Kind = SurfaceNodeKind.Function;
            node.FunctionName = f.Name;
            node.Expression = null;
            Update();
        }));
        group.Children.Add(Row(import, export.Margin(4)));
    }

    void AdvancedSettings(MaterialSlot? prior)
    {
        var pane = Group("高级表面", false);
        var surface = graph.Surface ?? prior?.Surface ?? new();
        void Set(SurfaceSettings settings)
        {
            graph.Surface = settings;
            Update();
            OpenEnginePreview();
        }
        Property(pane, "表面类型", Choice(["跟随模型","标准","水体","岩石","木材","植被","瓷砖","灯具","远景"], 1 + (int)surface.Model,
            i => Set(surface with { Model = (SurfaceModel)(i - 1) })));
        Property(pane, "渲染面", Choice(["跟随模型","单面","双面"], (graph.DoubleSided ?? prior?.DoubleSided) switch { true=>2,false=>1,_=>0 },
            i => { graph.DoubleSided = i switch { 1 => false, 2 => true, _ => null }; Update(); }));
        var scale = surface.GrainScale ?? SurfaceSettings.DefaultScale(surface.Model);
        Property(pane, "颗粒强度", Number(surface.GrainStrength ?? SurfaceSettings.DefaultGrain(surface.Model),
            v => Set(surface with { GrainStrength = v }), 0, 1));
        Property(pane, "颗粒横向", Number(scale.X, v => Set(surface with { GrainScale = new(v, scale.Y) }), .01f, 256));
        Property(pane, "颗粒纵向", Number(scale.Y, v => Set(surface with { GrainScale = new(scale.X, v) }), .01f, 256));
        Property(pane, "反射强度", Number(surface.Reflection ?? 0, v => Set(surface with { Reflection = v }), 0, 1));
        var transmit = surface.Transmission ?? SurfaceSettings.DefaultTransmission(surface.Model);
        Property(pane, "透光 R", Number(transmit.X, v => Set(surface with { Transmission = new(v, transmit.Y, transmit.Z) }), 0, 8));
        Property(pane, "透光 G", Number(transmit.Y, v => Set(surface with { Transmission = new(transmit.X, v, transmit.Z) }), 0, 8));
        Property(pane, "透光 B", Number(transmit.Z, v => Set(surface with { Transmission = new(transmit.X, transmit.Y, v) }), 0, 8));
        if (surface.Model == SurfaceModel.Lamp)
            Property(pane, "灯光半径", Number(surface.LampRadius ?? 1, v => Set(surface with { LampRadius = v }), 0, 100));
        Property(pane, "潮湿水线", Number(surface.WetLine ?? 0, v => Set(surface with { WetLine = v })),
            Btn(surface.WetLine.HasValue ? "清除" : "启用", "世界高度，单位为米",
                () => Set(surface with { WetLine = surface.WetLine.HasValue ? null : 0 })));
        pane.Children.Add(Btn("恢复模型默认值", "清空高级表面参数", () => Set(new())));
        var finish=graph.Finish??prior?.Finish??new MaterialFinish();
        var coatings=Group("涂层、织物与视差",false);
        void Change(MaterialFinish next)
        {
            next.Validate();graph.Finish=next;Update();OpenEnginePreview();
        }
        Property(coatings,"清漆",Number(finish.ClearCoat,v=>Change(finish with {ClearCoat=v}),0,1));
        Property(coatings,"漆面粗糙",Number(finish.CoatRoughness,v=>Change(finish with {CoatRoughness=v}),.06f,1));
        Property(coatings,"各向异性",Number(finish.Anisotropy,v=>Change(finish with {Anisotropy=v}),-.95f,.95f));
        Property(coatings,"织物光泽",Number(finish.Sheen,v=>Change(finish with {Sheen=v}),0,1));
        Property(coatings,"纤维散射",Number(finish.FiberScatter,v=>Change(finish with {FiberScatter=v}),0,1));
        Property(coatings,"次表面",Number(finish.Subsurface,v=>Change(finish with {Subsurface=v}),0,1));
        Property(coatings,"积雪",Number(finish.Snow,v=>Change(finish with {Snow=v}),0,1));
        Property(coatings,"湿润",Number(finish.Wetness,v=>Change(finish with {Wetness=v}),0,1));
        Property(coatings,"视差深度",Number(finish.HeightScale,v=>Change(finish with {HeightScale=v}),0,.1f));
        Property(coatings,"高度图",Btn(finish.Height?.Name??"选择高度图…","无图时使用 ORM 遮蔽数据；场景中的分层材质组件优先",()=>SafeEdit(()=>{
            var dialog=new OpenFileDialog{Filter="高度贴图|*.png;*.jpg;*.bmp;*.tif;*.tiff"};
            if(dialog.ShowDialog(Window.GetWindow(this))==true)Change(finish with {Height=ReadImage(dialog.FileName),HeightScale=Math.Max(.025f,finish.HeightScale)});
        })));
        coatings.Children.Add(Btn("重置涂层","关闭所有额外涂层并移除高度图",()=>Change(new())));
    }
}
