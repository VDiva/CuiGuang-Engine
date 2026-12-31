using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    readonly List<Action> numberRefresh = [];
    readonly HashSet<string> closedSections = [];
    Button componentButton = null!;
    ScrollViewer inspectorScroll = null!;
    CheckBox? persistentToggle;
    bool? InspectedPersistence => playing && selected.Parent == null && SelectedObjects.Count == 1 &&
        (lockedObject == null || lockedObject == selected) ? selected.Persistent : null;

    void ShowMediaPreview(ProjectAsset item)
    {
        ShowPane(Pane.Inspector);
        if (inspectorScroll.Content is MediaPreview { Tag: ProjectAsset current } && current == item) return;
        CloseMediaPreview();
        var preview = new MediaPreview(item.Path) { Tag = item };
        // A hidden document or a dock change can remove the inspector without
        // changing the selected file. Restore its object controls when that happens.
        preview.IsVisibleChanged += (_, e) =>
        {
            if (!(bool)e.NewValue) Dispatcher.InvokeAsync(() =>
            {
                if (inspectorScroll.Content == preview) CloseMediaPreview();
            });
        };
        inspectorScroll.Content = preview;
        inspectorScroll.ScrollToTop();
    }

    void CloseMediaPreview()
    {
        if (inspectorScroll.Content is not MediaPreview preview) return;
        preview.Dispose();
        inspectorScroll.Content = inspector;
    }

    static (string key, string color) ObjectIcon(GameObject o) => o.Source switch
    {
        World.Camera => ("camera", "#90BFE5"),
        World.Light => ("sun", "#FFBC66"),
        _ when o.Get<CanvasComponent>() != null => ("panels", "#8FC5F9"),
        _ when o.Get<HudComponent>() != null => ("frame", "#8FC5F9"),
        _ when o.Get<UiControllerComponent>() != null => ("tree", "#98CF9C"),
        _ when o.Get<PointLightComponent>() != null || o.Get<SpotLightComponent>() != null => ("lamp", "#E4A270"),
        _ when o.Get<ParticlesComponent>() != null => ("sun", "#E4A270"),
        _ when o.Name.Contains("灯") => ("lamp", "#E4A270"),
        _ when o.Name.Contains("枫") || o.Name.Contains("松") => ("leaf", "#82C59E"),
        _ when o.Meshes.FirstOrDefault()?.Material.Kind == 1 => ("water", "#66BBD3"),
        _ => ("cube", "#A7B9D1")
    };

    void Select(GameObject obj)
    {
        EditorSelectionChanged(obj);
        selected = obj; overlayWidth = -1; RevealSelected(); RebuildHierarchy(); RebuildInspector();
    }
    static string Format(float f) => f.ToString("0.####", CultureInfo.InvariantCulture);
    static void Commit(TextBox field, Action<string> action)
    {
        string last = field.Text;
        field.GotKeyboardFocus += (_, _) => { last = field.Text; field.Dispatcher.BeginInvoke(() => field.SelectAll()); };
        field.LostKeyboardFocus += (_, _) => { if (field.Text != last) action(field.Text.Trim()); };
        field.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Keyboard.ClearFocus(); }
        };
    }
    void SyncNumbers() { foreach (var update in numberRefresh) update(); }

    int? InspectedLayer
    {
        get
        {
            if (lockedObject != null) return lockedObject.Layer;
            return SelectedObjects.Count > 1 && SelectedObjects.Any(o => o.Layer != selected.Layer) ? null : selected.Layer;
        }
    }

    void SetInspectedLayer(int layer)
    {
        if (InspectedLayer == layer) return;
        Remember();
        if (lockedObject != null) lockedObject.Layer = layer;
        else foreach (var target in SelectedObjects) target.Layer = layer;
        SyncNumbers();
    }

    string LayerTitle(int layer) =>
        physicsLayers.GetName(layer) is { Length: > 0 } name ? name : $"未命名层 {layer}";

    ContextMenu LayerMenu(FrameworkElement? anchor = null)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        var current = InspectedLayer;
        var used = scene.Objects.Select(o => o.Layer).ToHashSet();
        var others = new MenuItem { Header = "其他未命名层", InputGestureText = "›" };
        foreach (int layer in Enumerable.Range(0, PhysicsLayers.Count))
        {
            bool visible = used.Contains(layer) || physicsLayers.GetName(layer).Length != 0;
            MenuCommand(visible ? menu : others, LayerTitle(layer), () => SetInspectedLayer(layer), layer == current ? "✓" : "");
        }
        if (others.HasItems) menu.Items.Add(others);
        if (project != null && !playing)
        {
            MenuDivider(menu);
            MenuCommand(menu, "添加层…", () => OpenSettings(SettingsPage.Layers));
        }
        return menu;
    }

    void InspectLayer()
    {
        var label = Text("");
        var button = Btn(Docked(null, Icon("down", Soft, 13), label), "在项目设置中配置层名称和碰撞矩阵", () => { });
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Background = B(Header);
        button.Height = 24;
        System.Windows.Automation.AutomationProperties.SetName(button, "物理层");
        button.Click += (_, _) => LayerMenu(button).IsOpen = true;
        void Refresh() => label.Text = InspectedLayer is int layer ? LayerTitle(layer) : "—";
        Refresh();
        numberRefresh.Add(Refresh);
        inspector.Children.Add(Docked(Text("物理层", Soft).Margin(0, 0, 8), null, button).Margin(12, 0, 12, 4));
    }

    static bool UiOnly(GameObject obj) => obj.Meshes.Count == 0 && obj.Get<RectTransformComponent>() != null;
    static bool UiRoot(GameObject obj) => obj.Parent?.Get<RectTransformComponent>() == null &&
        obj.Components.Any(c => c is CanvasComponent);

    void InspectTransform(GameObject obj, StackPanel? body = null)
    {
        static Vector3 Position(GameObject item) => UiOnly(item) && !UiRoot(item)
            ? new(item.Get<RectTransformComponent>()!.AnchoredPosition,item.Position.Z) : item.Position;
        static void SetPosition(GameObject item, Vector3 value)
        {
            if (UiOnly(item) && !UiRoot(item))
            {
                item.Get<RectTransformComponent>()!.AnchoredPosition = new(value.X,value.Y);
                item.Position = item.Position with { Z = value.Z };
            }
            else item.Position = value;
        }
        body ??= Section("move", obj.Parent == null ? "变换" : "局部变换", "Transform", () =>
        {
            Remember(); obj.Position = Vector3.Zero; obj.Rotation = Vector3.Zero; obj.Scale = Vector3.One; RebuildInspector();
        });
        void Values(string label, Func<Vector3> get, Action<Vector3> set)
        {
            var cells = new UniformGrid { Rows = 1, Columns = 3 };
            for (int a = 0; a < 3; a++)
            {
                int i = a;
                var field = new TextBox { Text = Format(get()[i]), Padding = new(3, 0, 1, 0), FontSize = 11.8, Height = 24 };
                float displayed = get()[i];
                numberRefresh.Add(() =>
                {
                    float next = get()[i];
                    if (next == displayed) return;
                    displayed = next;
                    field.Text = Format(next);
                });
                Commit(field, s =>
                {
                    if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && float.IsFinite(v) && Math.Abs(v) <= 1000000)
                    {
                        if (label == "缩放" && MathF.Abs(v) < .000001f) v = .000001f;
                        var vec = get(); if (vec[i] != v) { Remember(); vec[i] = v; set(vec);
                            if (lockedObject == null)
                                foreach (var peer in SelectedObjects.Where(x => x != obj))
                                {
                                    var values = label == "位置" ? Position(peer) : label == "旋转" ? peer.Rotation : peer.Scale;
                                    values[i] = v;
                                    if (label == "位置") SetPosition(peer, values);
                                    else if (label == "旋转") peer.Rotation = values;
                                    else peer.Scale = values;
                                }
                         }
                    }
                    field.Text = Format(displayed = get()[i]);
                });
                cells.Children.Add(Docked(Text("XYZ"[i].ToString(), axisColors[i], 11, true).Margin(5, 0, 4), null, field));
            }
            var title = Text(label, Soft); title.Width = 43;
            body.Children.Add(Docked(title, null, cells).Margin(0, 3));
        }
        Values("位置", () => Position(obj), v => SetPosition(obj,v));
        Values("旋转", () => obj.Rotation, v => obj.Rotation = v);
        Values("缩放", () => obj.Scale, v => obj.Scale = v);
    }

    void RebuildInspector()
    {
        CloseMediaPreview();
        sceneUIDirty = gameUIDirty = true;
        inspector.Children.Clear(); numberRefresh.Clear();
        if (lockedObject != null && !scene.Objects.Contains(lockedObject)) lockedObject = null;
        var obj = lockedObject ?? selected;
        var (key, color) = ObjectIcon(obj);
        var name = new TextBox { Text = obj.Name, FontWeight = FontWeights.SemiBold, Height = 27, FontSize = 13 };
        Commit(name, s =>
        {
            if (string.IsNullOrWhiteSpace(s)) { name.Text = obj.Name; return; }
            Remember(); obj.Name = s; RebuildHierarchy();
        });
        var tick = Tick(obj.Enabled, () => ShowObject(obj));
        var row = Docked(Icon(key, color, 23).Margin(0, 0, 9), null, Docked(tick.Margin(0, 0, 7), null, name));
        inspector.Children.Add(row.Margin(12, 9, 12, 4));
        inspector.Children.Add(Docked(Text("类型", Soft).Margin(0, 0, 14), Btn(lockedObject == null ? "锁定" : "已锁定", "切换检查器锁定", () => { lockedObject = lockedObject == null ? obj : null; RebuildInspector(); }),
            Text(lockedObject == null && SelectedObjects.Count > 1 ? $"已选 {SelectedObjects.Count} 个对象" : obj == Light ? "平行光" : obj == MainCamera ? "摄像机" : "游戏对象", Fg)).Margin(12, 0, 12, 4));
        InspectLayer();
        persistentToggle = null;
        if (InspectedPersistence is bool keep)
        {
            var toggle = persistentToggle = new CheckBox
            {
                Content = "跨场景常驻", IsChecked = keep, Foreground = B(Fg),
                ToolTip = "切换场景时保留此对象和所有子级，仅本次运行有效。"
            };
            toggle.Click += (_, _) =>
            {
                if (toggle != persistentToggle || obj != selected || InspectedPersistence == null || !scene.Objects.Contains(obj)) return;
                obj.Persistent = toggle.IsChecked == true;
                RevealSelected();
                RebuildHierarchy();
            };
            inspector.Children.Add(toggle.Margin(12, 2, 12, 6));
        }
        if (obj.Parent != null)
        {
            var parent = Btn(Caption("tree", obj.Parent.Name, Soft), "选择父对象", () => Select(obj.Parent));
            inspector.Children.Add(Docked(Text("父级", Soft).Margin(0, 0, 14), null, parent).Margin(12, 0, 12, 4));
        }
        if (!UiOnly(obj) || UiLayout.IsWorldRoot(obj)) InspectTransform(obj);
        if (obj == Light)
        {
            var lit = Section("sun", "平行光", "Light");
            Property(lit, "光源类型", Text("方向光"));
            Range(lit, "强度", scene.SunIntensity, 0, 3, v => scene.SunIntensity = v);
            Property(lit, "投射阴影", Tick(scene.Shadows, () => { Remember(); scene.Shadows = !scene.Shadows; UpdateToolbar(); RebuildInspector(); }));
        }
        else if (obj == MainCamera)
        {
            var cam = Section("camera", "主摄像机", "Camera");
            Property(cam, "投影方式", Text("透视")); Property(cam, "垂直视场角", Text("52°"));
            cam.Children.Add(Btn("匹配当前场景视角", "Ctrl+Shift+F", AlignCamera).Margin(0, 4));
        }
        else if (obj.Meshes.Count > 0)
        {
            var mesh = Section("cube", "网格渲染器", "Mesh Renderer");
            Property(mesh, "网格", Text(obj.Source == "" ? "程序化模型" : obj.Source == "model" ? "导入模型" : obj.Source));
            Property(mesh, "三角形", Text(obj.Meshes.Sum(m => m.Indices.Length / 3).ToString("N0")));
            Property(mesh, "材质槽", Text(string.Join("  /  ", obj.Meshes.Select(m => m.Material.Name).Distinct()), Fg, 11.5));
            var mat = Section("material", "材质", "PBR", () => { Remember(); obj.Roughness = obj.Metallic = -1; obj.Tint = Vector4.One; RebuildInspector(); });
            var panel = new Border
            {
                Height = 20,
                CornerRadius = new(3),
                BorderThickness = new(1),
                BorderBrush = B("#62656B"),
                Background = new SolidColorBrush(Color.FromRgb((byte)(255 * obj.Tint.X), (byte)(255 * obj.Tint.Y), (byte)(255 * obj.Tint.Z)))
            };
            var text = new TextBox { Text = $"#{(byte)(255 * obj.Tint.X):X2}{(byte)(255 * obj.Tint.Y):X2}{(byte)(255 * obj.Tint.Z):X2}", Width = 74, Height = 24 };
            Commit(text, s =>
            {
                if (s.Length == 7 && s.StartsWith('#') && uint.TryParse(s[1..], NumberStyles.HexNumber, null, out var c))
                {
                    Remember(); obj.Tint = new(((c >> 16) & 255) / 255f, ((c >> 8) & 255) / 255f, (c & 255) / 255f, 1);
                }
                RebuildInspector();
            });
            panel.Cursor = Cursors.Hand;
            panel.ToolTip = "单击选取颜色，或输入 #RRGGBB";
            panel.MouseLeftButtonDown += (_, _) => PickColor(panel, obj);
            Property(mat, "颜色叠加", Docked(null, text.Margin(7, 0, 0), panel));
            var m = obj.Meshes[0].Material;
            Range(mat, "金属度", obj.Metallic < 0 ? m.Metallic : obj.Metallic, 0, 1, v => obj.Metallic = v);
            Range(mat, "粗糙度", obj.Roughness < 0 ? m.Roughness : obj.Roughness, 0, 1, v => obj.Roughness = v);
            if (obj.Meshes.Count > 1)
                mat.Children.Add(Text(obj.Metallic < 0 && obj.Roughness < 0 ? "显示首个材质值，调整后覆盖所有材质" : "调整会覆盖所有材质，重置恢复原值", Muted, 10.5).Margin(0, 5));
        }
        if (obj != Light && !UiOnly(obj))
        {
            var lighting = Section("sun", "场景光照", "Lighting");
            Range(lighting, "阳光强度", scene.SunIntensity, 0, 3, v => scene.SunIntensity = v);
            Property(lighting, "实时阴影", Tick(scene.Shadows, () => { Remember(); scene.Shadows = !scene.Shadows; UpdateToolbar(); RebuildInspector(); }));
        }
        GraphicsInspector(obj);
        ShowAssetLinks(obj);
        foreach (var c in obj.Components)
            if (c is not (LocalLightComponent or EnvironmentComponent or LodGroupComponent)) InspectFields(obj, c);
        Button add = componentButton = Btn(Caption("plus", "添加组件"), "添加物理、动画、界面或行为  Ctrl+Shift+A", () => { });
        add.Click += (_, _) => ComponentMenu(add, obj);
        add.Background = B(Header); add.BorderBrush = B("#484848"); add.BorderThickness = new(1);
        inspector.Children.Add(add.Margin(14, 10));
    }

    void Attach(Component component) => RegisterComponent(selected, component);

    void PickColor(FrameworkElement anchor, GameObject obj)
    {
        var p = new Popup { Placement = PlacementMode.Bottom, PlacementTarget = anchor, StaysOpen = false, AllowsTransparency = true };
        var colors = new UniformGrid { Columns = 6 };
        foreach (var c in new[]{"FFFFFF","CECED2","888A8E","5B5961","3C4149","1D2229",
            "FFCFAD","FF9E6B","FF644D","F03222","B95630","782B2A",
            "FFF1A1","FFD164","F9B545","DBD26B","78BC93","40BDA2",
            "A4DAFC","64BAE9","488BCA","576DD6","B381E1","E889A7"})
        {
            var btn = Btn(new Border { Width = 22, Height = 22, Background = B("#" + c), CornerRadius = new(3) }, c, () =>
            {
                var v = (SolidColorBrush)B("#" + c);
                Remember(); obj.Tint = new(v.Color.R / 255f, v.Color.G / 255f, v.Color.B / 255f, 1);
                p.IsOpen = false; RebuildInspector();
            }, 27);
            btn.Padding = new(1); colors.Children.Add(btn);
        }
        p.Child = Box(colors.Margin(6), Dark); p.IsOpen = true;
    }

    static Button Tick(bool on, Action action)
    {
        var b = Btn(on ? Icon("check", "#202328", 13) : new Grid(), "启用 / 关闭", action, 15);
        b.Height = 15; b.HorizontalAlignment = HorizontalAlignment.Left; b.Padding = new(0);
        b.Background = B(on ? Accent : Dark); b.BorderBrush = B(on ? Accent : "#50555D"); b.BorderThickness = new(1);
        return b;
    }
    StackPanel Section(string icon, string title, string english, Action? reset = null)
    {
        var body = new StackPanel().Margin(12, 4, 12, 6);
        var btn = Btn("", "展开 / 收起", () => { });
        btn.HorizontalContentAlignment = HorizontalAlignment.Left;
        void Refresh()
        {
            bool closed = closedSections.Contains(title);
            btn.Content = Row(Icon(closed ? "right" : "down", Soft, 13), Icon(icon, Soft, 16).Margin(6),
                Text(title, Fg, 12, true), Text(english, Muted, 10.5).Margin(8, 0, 0));
            body.Visibility = closed ? Visibility.Collapsed : Visibility.Visible;
        }
        btn.Click += (_, _) => { if (!closedSections.Add(title)) closedSections.Remove(title); Refresh(); };
        Refresh();
        var restore = reset == null ? null : Tool("rotate", "重置" + title, reset, 28);
        inspector.Children.Add(Box(Docked(null, restore, btn), Header, 28));
        inspector.Children.Add(body);
        return body;
    }

    static void Property(StackPanel parent, string name, FrameworkElement control)
    {
        var title = Text(name, Soft); title.Width = 74;
        var content = Docked(title, null, control);
        content.MinHeight = 24;
        parent.Children.Add(content.Margin(0, 2));
    }

    void Range(StackPanel parent, string label, float v, float min, float max, Action<float> change)
    {
        var field = new TextBox { Text = v.ToString("F2", CultureInfo.InvariantCulture), Width = 48, Height = 23 };
        var slider = new Slider { Minimum = min, Maximum = max, Value = v };
        bool editing = false;
        slider.PreviewMouseDown += (_, _) => { if (!editing) Remember(); editing = true; };
        slider.LostMouseCapture += (_, _) => editing = false;
        slider.ValueChanged += (_, e) =>
        {
            if (!editing) Remember();
            change((float)e.NewValue);
            field.Text = e.NewValue.ToString("F2", CultureInfo.InvariantCulture);
        };
        Commit(field, s =>
        {
            if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && float.IsFinite(x))
                slider.Value = Math.Clamp(x, min, max);
            field.Text = slider.Value.ToString("F2", CultureInfo.InvariantCulture);
        });
        Property(parent, label, Docked(null, field, slider.Margin(0, 0, 10)));
    }
}
