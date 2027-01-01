using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Editor;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;
using AlphaMode = SharpGLTF.Schema2.AlphaMode;
using ToonKind = CuiGuang.Core.ToonMaterialKind;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    bool adjustingMaterial;
    string? skyFile;
    ModelMaterial CurrentMaterial => model.Materials[activeSlot];

    void EnginePanel()
    {
        if (stage == Stage.Weight) return;
        string preset = view.Pipeline.Preset switch
        {
            Core.RenderPipelinePreset.Toon => "二次元",
            Core.RenderPipelinePreset.BuiltIn => "内置",
            _ => view.Pipeline.Preset.ToString()
        };
        var mode = new ComboBox
        {
            ItemsSource = new[] { "引擎渲染 · "+preset, "基础色", "世界法线", "简易显示" },
            Margin = new(2), Height = 30, SelectedIndex = view.EngineEnabled ? (int)view.Shading : 3,
            ToolTip = view.RenderError ?? $"项目管线 {preset} · {(view.Pipeline.Path==Core.RenderPath.Deferred?"延迟":"前向")}渲染"
        };
        mode.SelectionChanged += (_,_) =>
        {
            if (mode.SelectedIndex < 0) return;
            view.EngineEnabled = mode.SelectedIndex != 3;
            view.Shading = view.EngineEnabled ? (Core.SceneViewMode)mode.SelectedIndex : Core.SceneViewMode.Lit;
            Refresh();
            view.Focus();
        };
        actions.Children.Add(mode);
        if (!view.EngineEnabled || view.Shading != Core.SceneViewMode.Lit) return;
        Duo(actions,Wrap("阴影",()=>{view.Shadows=!view.Shadows;view.RequestFrame();RefreshPanel();},view.Shadows),
            Command("高画质","",()=>{view.HighQuality=!view.HighQuality;view.RequestFrame();RefreshPanel();},
                view.HighQuality,"硬件渲染时提高采样分辨率。大型模型可关闭以提高交互速度。"));
        var value=Text(view.Exposure.ToString("0.00"),Blue,12);
        value.Width=36;
        value.TextAlignment=TextAlignment.Right;
        var exposure = new Slider { Minimum=-3, Maximum=3, Value=view.Exposure, IsMoveToPointEnabled=true,
            Height=24, Margin=new(4,0,0,0), ToolTip="曝光补偿 (EV)" };
        exposure.ValueChanged+=(_,_) =>
        {
            view.Exposure=(float)exposure.Value;
            value.Text=view.Exposure.ToString("0.00");
            view.RequestFrame();
        };
        actions.Children.Add(Docked(Text("曝光",Soft),value,exposure).Margin(4,3));
    }

    void SkyPanel()
    {
        bool on = view.Sky.Visibility == Visibility.Visible;
        Duo(actions, Command("天空球", "sun", () =>
        {
            view.Sky.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            RefreshPanel();
        }, on, skyFile ?? "显示内置天空球"), Wrap("换全景…", () =>
        {
            var dialog = new OpenFileDialog { InitialDirectory = assets, Title = "选择经纬全景图",
                Filter = "天空全景图|*.hdr;*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff" };
            if (dialog.ShowDialog(this) != true) return;
            SetSky(dialog.FileName);
        }));
        if (skyFile != null) actions.Children.Add(Wrap("恢复内置天空", () => SetSky(null)));
    }

    void SetSky(string? file)
    {
        view.Sky.SetPanorama(file);
        skyFile = file;
        view.Sky.Visibility = Visibility.Visible;
        RefreshPanel();
        Tell("天空球仅用于工作台预览，不会写入模型。");
    }

    void NewSlot(ModelMaterial material)
    {
        bool assign = view.Face >= 0;
        Edit(() =>
        {
            activeSlot = model.AddMaterial(material.AsEngine());
            if (assign) AssignSelection();
        }, assign ? "已新建材质并分配给当前选区。" : "已新建材质。可分配给整模，或先点选网格再选此槽。");
    }

    void AssignSelection()
    {
        foreach(int f in FaceSelection()) model.FaceMaterials[f]=activeSlot;
    }

    void ApplySlot(bool whole)
    {
        if (model.FaceCount == 0 || !whole && view.Face < 0) throw new InvalidOperationException("请先选择面或部件。");
        Edit(() => { if(whole) model.AssignMaterial(activeSlot); else AssignSelection(); },
            whole ? "已应用到全部网格。" : "已更新选区材质。");
    }

    void ChangeMaterial(ModelMaterial next)
    {
        if (next == CurrentMaterial) { view.RefreshMaterials(); return; }
        next = CurrentMaterial.ApplyEdits(next).AsEngine();
        Edit(() => model.Materials[activeSlot] = next, "已更新材质 · " + next.Name, materialOnly: true);
    }

    // During a gesture the document, save state and undo stack stay unchanged.
    void PreviewMaterial(ModelMaterial preview)
    {
        var old = CurrentMaterial;
        try { model.Materials[activeSlot] = old.ApplyEdits(preview); view.RefreshMaterials(); }
        finally { model.Materials[activeSlot] = old; }
    }

    void MaterialSlider(string label, float value, Func<float,ModelMaterial> change, float max = 1,
        float min = 0,Panel? panel = null)
    {
        var number = Text(value.ToString("0.00"), Blue);
        var slider = new Slider { Maximum = max, Minimum=min, Value = value, Height = 23, SmallChange = .01,
            LargeChange = .1, IsMoveToPointEnabled = true, Focusable = false };
        (panel??inspector).Children.Add(Docked(Text(label,Soft).Margin(0,0,9,0), number.Margin(9,0,0,0), slider).Margin(4,4));
        slider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_,_) => adjustingMaterial = true));
        slider.ValueChanged += (_,_) =>
        {
            number.Text = slider.Value.ToString("0.00");
            if (adjustingMaterial) PreviewMaterial(change((float)slider.Value));
            else Guard(() => ChangeMaterial(change((float)slider.Value)));
        };
        slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_,e) =>
        {
            adjustingMaterial = false;
            if (e.Canceled) { view.RefreshMaterials(); RefreshPanel(); }
            else Guard(() => ChangeMaterial(change((float)slider.Value)));
        }));
    }

    void PickMaterialColor(string initial, Func<string,ModelMaterial> recolor)
    {
        try
        {
            adjustingMaterial = true;
            if (ColorPicker.Pick(this, initial, false, value => PreviewMaterial(recolor(value))) is {} chosen)
                ChangeMaterial(recolor(chosen));
        }
        finally { adjustingMaterial = false; view.RefreshMaterials(); }
    }

    void ToonPanel(ModelMaterial m)
    {
        var defaults = Core.ToonSettings.Default;
        var toon = m.Toon ?? defaults;
        ModelMaterial Update(Core.ToonSettings settings) => m with { Toon = settings == defaults ? null : settings };
        static string Label(ToonKind kind) => kind switch
        {
            ToonKind.Skin => "皮肤", ToonKind.Face => "面部", ToonKind.Hair => "头发",
            ToonKind.Cloth => "布料", ToonKind.Metal => "金属", _ => "通用"
        };
        Section(inspector, "二次元着色");
        var kinds = Enum.GetValues<ToonKind>();
        var type = new ComboBox
        {
            ItemsSource = kinds.Select(k => k == ToonKind.Auto ? "自动 · " + Label(defaults.Resolve(m.Name)) : Label(k)),
            SelectedIndex = Array.IndexOf(kinds, toon.Kind), Height = 30, Margin = new(2),
            ToolTip = "自动模式根据当前材质名称选择类型。手动指定后，改名会保留所选类型。"
        };
        type.SelectionChanged += (_,_) =>
        {
            if (type.SelectedIndex >= 0)
                Guard(() => ChangeMaterial(Update(toon with { Kind = kinds[type.SelectedIndex] })));
        };
        var reset = Command("重置", "", () => ChangeMaterial(m with { Toon = null }), tip:"恢复此材质的自动类型、明暗和高光");
        reset.IsEnabled = m.Toon != null;
        inspector.Children.Add(Docked(Text("类型",Soft).Margin(4,0,9,0),reset,type));
        MaterialSlider("阴影位置",toon.Step,v => Update(toon with { Step = v }));
        MaterialSlider("边界羽化",toon.Feather,v => Update(toon with { Feather = v }));
        MaterialSlider("高光强度",toon.Highlight,v => Update(toon with { Highlight = v }));

        void Shade(string title, string? color, string initial, Func<string?,ModelMaterial> change)
        {
            var choose = Wrap("自动", () => PickMaterialColor(color ?? initial, value => change(value)));
            if (color != null)
                choose.Content = Row(Chip(ModelMaterial.ParseColor(color),14),Text(color,Fg,12).Margin(6,0,0,0));
            choose.ToolTip = "点击自定义阴影色。自动时随材质类型和底色变化。";
            var clear = Tool("close", "恢复自动" + title, () => Guard(() => ChangeMaterial(change(null))),23);
            clear.IsEnabled = color != null;
            inspector.Children.Add(Docked(Text(title,Soft).Margin(4,0,9,0),clear,choose));
        }
        Shade("一阶阴影",toon.ShadeColor,"#D8CBE6",value => Update(toon with { ShadeColor = value }));
        Shade("二阶阴影",toon.DeepShadeColor,"#A797BA",value => Update(toon with { DeepShadeColor = value }));
    }

    void TextureField(string label, ModelTexture? map, Func<ModelTexture?,ModelMaterial> change, string tip)
    {
        var choose = Wrap("", () =>
        {
            var dialog = new OpenFileDialog { InitialDirectory = assets, Title = label,
                Filter = "纹理图像|*.png;*.jpg;*.jpeg" };
            if (dialog.ShowDialog(this) == true) ChangeMaterial(change(ModelTexture.Load(dialog.FileName)));
        });
        choose.ToolTip = map?.Name ?? tip;
        choose.Content = Text(map?.Name ?? "选择贴图…", map == null ? Blue : Fg, 12);
        choose.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var clear = Tool("close", "移除此贴图", () => Guard(() => ChangeMaterial(change(null))), 23);
        clear.IsEnabled = map != null;
        var name = Text(label, Soft, 12).Margin(4,0);
        name.Width = 53;
        name.ToolTip = tip;
        inspector.Children.Add(Docked(name, clear, choose));
    }

    static Border Chip(Vector4 color, int size)
    {
        return new Border { Width = size, Height = size, CornerRadius = new(size / 2.0),
            Background = new SolidColorBrush(Color.FromScRgb(1,color.X,color.Y,color.Z)),
            BorderBrush = B("#44000000"), BorderThickness = new(1), VerticalAlignment = VerticalAlignment.Center };
    }

    void MaterialPanel()
    {
        if(!painting)
        {
            actions.Children.Add(Wrap(libraryOpen?"返回材质工具":$"材质库 · {ModelSurfaceLibrary.All.Length} 种",
                ()=>{libraryOpen=!libraryOpen;RefreshPanel();leftScroll.ScrollToTop();},true));
            if(libraryOpen){SurfaceLibraryPanel();SlotPanel(CurrentMaterial);return;}
        }
        actions.Children.Add(Wrap(painting?"退出绘制":"在表面绘制",()=>{painting=!painting;Refresh();},painting));
        Section(actions,"分配范围");
        Duo(actions, Wrap("面", () => ChooseSelection(), !view.PartMode),
            Wrap("部件", () => ChooseSelection(parts:true), view.PartMode));
        var assign = Command("应用选区","", () => ApplySlot(false), view.Face >= 0,
            view.PartMode ? "分配给选中部件" : "分配给选中面");
        assign.IsEnabled = view.Face >= 0;
        Duo(actions,assign,Command("应用整模","", () => ApplySlot(true),tip:"应用到整模，覆盖所有面的材质分配"));
        actions.Children.Add(Note(view.Face < 0 ? "点选面或部件后，新建材质即可单独上色。" :
            $"当前选区使用「{model.Materials[model.FaceMaterials[view.Face]].Name}」。修改材质会影响共用该槽的面。"));
        var m = CurrentMaterial;
        Section(actions, "引擎材质");
        actions.Children.Add(Command("选择材质或实例…", "import", () => ChooseMaterial(false),
            tip: "用 .cgmat 或 .cgmi 替换当前槽，可选择源材质槽"));
        actions.Children.Add(Wrap("从资源新增槽…", () => ChooseMaterial(true)));
        actions.Children.Add(Command("另存为 .cgmat…", "save", SaveMaterial,
            tip: "将当前槽和材质图保存成可在项目中复用的引擎材质"));
        if (m.Source != null && projectRoot != null)
        {
            Duo(actions, Wrap("重读源槽", () => RefreshSource(false)), Command("编辑源文件…", "",
                () => RefreshSource(true), tip:"编辑项目共享材质或实例。保存后重读当前槽，模型撤销不会撤销源文件。"));
            actions.Children.Add(Note($"源槽 {(long)m.Source.Slot + 1} · 模型保存内嵌副本。重读会替换当前槽的本地修改。"));
        }
        if (!painting) QuickFinishes(m);
        SlotPanel(m);
    }

    void QuickFinishes(ModelMaterial m)
    {
        var presets = new UniformGrid { Columns = 2 };
        foreach (var preset in RobotModel.Finishes)
        {
            var button = Wrap("", () =>
            {
                var next = preset with { Name = m.Name, Toon = m.Toon };
                ChangeMaterial(next.AsEngine());
            });
            button.Content = Row(Chip(preset.BaseColor,12),Text(preset.Name,Fg,12).Margin(4,0,0,0));
            button.ToolTip = "点击替换当前材质，或拖至模型表面应用";
            Point? pressed=null;
            button.PreviewMouseLeftButtonDown+=(_,e)=>pressed=e.GetPosition(button);
            button.PreviewMouseMove+=(_,e)=>
            {
                if(e.LeftButton!=MouseButtonState.Pressed || pressed is not {} p || (p-e.GetPosition(button)).Length<6)return;
                pressed=null;button.ReleaseMouseCapture();
                DragDrop.DoDragDrop(button,new DataObject("CuiGuang.SurfacePreset",preset.Name),DragDropEffects.Copy);
            };
            presets.Children.Add(button);
        }
        var quick = new StackPanel();
        quick.Children.Add(presets);
        quick.Children.Add(Command("生成旧漆磨损", "sliders", () => ChangeMaterial(ModelPatina.Weather(m)),
            tip:"用程序生成的磨损覆盖当前基础色贴图，可撤销"));
        actions.Children.Add(new Expander { Header = "快速换色与磨损", Content = quick, Foreground = B(Soft), Margin = new(4,8,4,0) });

        Section(actions, "织物与皮革");
        var fabrics = new UniformGrid { Columns = 2 };
        void Fabric(string label, TextileKind kind)
        {
            fabrics.Children.Add(Wrap(label, () =>
            {
                if(FiberPatterns.Contains(kind)) heightPattern=kind;
                if (m.Paint is { Resolution: > 1024 })
                    _ = BlockUi("正在合成织物贴图…", async () =>
                        ChangeMaterial(await Task.Run(() => ModelTextile.Apply(m, kind))));
                else ChangeMaterial(ModelTextile.Apply(m, kind));
            }));
        }
        Fabric("毛线", TextileKind.Yarn);
        Fabric("针织", TextileKind.Knit);
        Fabric("毛圈绒", TextileKind.Terry);
        Fabric("短绒", TextileKind.Plush);
        Fabric("织布", TextileKind.Weave);
        Fabric("皮革", TextileKind.Leather);
        actions.Children.Add(fabrics);
        actions.Children.Add(Note("保留底色和绘制图层，替换底图、法线、金属粗糙度及纤维散射。"));
        FiberTools();
    }

    void SlotPanel(ModelMaterial m)
    {
        var counts = new int[model.Materials.Count];
        foreach (int index in model.FaceMaterials) counts[index]++;
        Section(inspector,$"材质槽   {model.Materials.Count}");
        var slots = new ListBox { MaxHeight = 100, Background = B(Head), Margin = new(2) };
        for (int i = 0; i < counts.Length; i++)
        {
            var material = model.Materials[i];
            slots.Items.Add(new ListBoxItem { Padding = new(7,6,7,6), ToolTip = material.Name,
                Content = Docked(Chip(material.BaseColor,16), Text($"{counts[i]:N0} 面",Soft,11),
                    Text(material.Name).Margin(8,0)) });
        }
        slots.SelectedIndex = activeSlot;
        slots.Loaded += (_,_) => slots.ScrollIntoView(slots.SelectedItem);
        slots.SelectionChanged += (_,_) =>
        {
            if (slots.SelectedIndex < 0 || !slots.IsLoaded) return;
            activeSlot = slots.SelectedIndex;
            RefreshPanel();
        };
        inspector.Children.Add(slots);
        if(painting){PaintPanel();return;}
        inspector.Children.Add(Command("打开材质编辑器…", "material", () => EditSurface(false), true,
            "使用引擎材质图编辑当前槽。应用后可在模型中撤销，不会写入源文件。"));
        var create = Command(view.Face >= 0 ? "新建并分配" : "新建材质", "plus",
            () => EditSurface(true), tip:"用引擎材质编辑器创建材质，有选区时会自动分配");
        var remove = Command("移除", "trash", () => Edit(() =>
        {
            model.RemoveMaterial(activeSlot);
            activeSlot = 0;
        }, "已移除材质，受影响的面使用首个材质槽。"), tip:"移除材质，使用此槽的面将改用首槽");
        remove.IsEnabled = counts.Length > 1;
        Duo(inspector, create, Wrap("复制当前槽", () => NewSlot(m with { Name = $"材质 {model.Materials.Count+1}" })));
        inspector.Children.Add(remove);
        var name = Field(m.Name);
        void Rename()
        {
            string text = name.Text.Trim();
            if (text.Length is 0 or > 96) throw new InvalidDataException("材质名需要 1 至 96 个字符。");
            ChangeMaterial(m with { Name = text });
        }
        name.KeyDown += (_,e) => { if (e.Key == Key.Enter) { e.Handled = true; Guard(Rename); } };
        inspector.Children.Add(Docked(null, Wrap("改名",Rename), name));

        var graph = m.Engine?.Graphs.GetValueOrDefault(0);
        if(graph!=null)inspector.Children.Add(Note($"材质图 · {graph.Nodes.Count} 个节点{(m.Engine!.Slots[0].Shader != null ? " · 实时着色器" : "")}"));
        SurfaceControls(m);
        if (m.Alpha != AlphaMode.OPAQUE)
            MaterialSlider("不透明度",m.BaseColor.W,v=>m with {BaseColor=m.BaseColor with { W=v }});
        if (view.Pipeline.Preset == Core.RenderPipelinePreset.Toon) ToonPanel(m);
        MaterialSlider("纤维散射",m.FiberScatter,m.WithFiberScatter);
        Section(inspector,"贴图");
        if (graph != null) inspector.Children.Add(Note("替换贴图会断开对应的材质图输出。可在材质编辑器内编辑贴图节点。"));
        TextureField("基础色",m.Albedo,t=>m with {Albedo=t},"RGB 底色，A 不透明度");
        TextureField("法线",m.Normal,t=>m with {Normal=t},"切线空间法线");
        TextureField("金属粗糙",m.MetallicRoughness,t=>m with {MetallicRoughness=t},"G 粗糙度，B 金属度");
        TextureField("遮蔽",m.Occlusion,t=>m with {Occlusion=t},"R 环境遮蔽");
        inspector.Children.Add(Note(view.EngineEnabled
            ? "引擎预览使用项目渲染管线和独立灯光。换入全景图可查看环境反射。"
            : "简易显示仅近似预览材质。切换到引擎渲染可查看法线、金属粗糙及遮蔽贴图。"));
    }
}
