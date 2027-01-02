using System.Globalization;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using CuiGuang.Rendering;
using static CuiGuang.Editor.Kit;
using Component = CuiGuang.Core.Component;

namespace CuiGuang.Editor;

internal sealed partial class UiPrefabDesigner
{
    readonly List<Button> tabs = [];
    static readonly string[] StateNames = ["常态", "悬停", "按下", "聚焦", "禁用"];
    static readonly string[] ActionNames = ["无动作","重新开始","暂停或继续","加分","切换显示","跳跃","播放声音","播放视频","暂停视频","继续视频","停止视频"];

    FrameworkElement Tabs()
    {
        var bar = new UniformGrid { Columns = 4 };
        foreach (string title in new[] { "布局", "外观", "交互", "动效" })
        {
            int index = tabs.Count;
            var btn = Btn(title, "", () =>
            {
                section = index;
                buttonState = null;
                Refresh();
                details.ScrollToTop();
            });
            tabs.Add(btn);
            bar.Children.Add(btn);
        }
        return Box(bar,Header,33);
    }

    static CheckBox Toggle(string label, bool value, Action<bool> apply)
    {
        var box = new CheckBox { Content = label, IsChecked = value, Foreground = B(Soft),
            VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        box.Click += (_, _) => apply(box.IsChecked == true);
        return box.Margin(5, 3);
    }

    void Group(string title) => properties.Children.Add(Text(title, Accent, 12, true).Margin(0, 10, 0, 6));

    void Hint(string text)
    {
        var label = Text(text, Muted, 11);
        label.TextWrapping = TextWrapping.Wrap;
        properties.Children.Add(label.Margin(0, 4));
    }

    void Field(string name, UIElement field)
    {
        var label = Text(name, Soft, 11.5);
        label.ToolTip = name;
        label.Width = 76;
        properties.Children.Add(Docked(label,null,field).Margin(0, 2));
    }

    ComboBox Choice(string[] options, int selected, Action<int> set)
    {
        var box = new ComboBox { ItemsSource = options, SelectedIndex = selected, MinHeight = 25 };
        box.SelectionChanged += (_, _) =>
        {
            if (!refreshing && box.IsLoaded && box.SelectedIndex >= 0 && box.SelectedIndex != selected)
            {
                selected = box.SelectedIndex;
                set(selected);
            }
        };
        return box;
    }

    TextBox Entry(string value, Action<string> set, bool multiline = false)
    {
        var field = new TextBox { Text = value, MinWidth = 22, MinHeight = multiline ? 55 : 24,
            AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalContentAlignment = VerticalAlignment.Center };
        void Save()
        {
            if (field.Text == value || refreshing || !properties.IsAncestorOf(field)) return;
            try
            {
                set(field.Text);
                value = field.Text;
            }
            catch (Exception error) { field.Text = value; Notice(error.GetBaseException().Message, true); }
        }
        field.LostKeyboardFocus += (_, _) => Save();
        field.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { field.Text = value; overlay.Focus(); e.Handled = true; }
            else if (e.Key == Key.Enter && (!multiline || Keyboard.Modifiers.HasFlag(ModifierKeys.Control)))
            {
                Save();
                overlay.Focus();
                e.Handled = true;
            }
        };
        return field;
    }

    static float Parse(string text)
    {
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float n) ||
            !float.IsFinite(n) || Math.Abs(n) > 1_000_000) throw new ArgumentException("请输入有效数值。");
        return n;
    }

    TextBox Number(float n, Action<float> set) =>
        Entry(n.ToString("0.###", CultureInfo.InvariantCulture), text => set(Parse(text)));

    void Pair(string name, Vector2 v, Action<Vector2> set)
    {
        var row = new UniformGrid { Columns = 2 };
        row.Children.Add(Number(v.X, n => Edit(() => set(v with { X = n }))).Margin(0,0,2));
        row.Children.Add(Number(v.Y, n => Edit(() => set(v with { Y = n }))).Margin(2,0,0));
        Field(name,row);
    }

    void ColorField(string title, string value, Action<string> set)
    {
        static string Validate(string text)
        {
            string hex = text.Trim().TrimStart('#');
            if (hex.Length is not (6 or 8) || !hex.All(char.IsAsciiHexDigit)) throw new ArgumentException(UiTextInspector.ColorHint);
            return "#" + hex.ToUpperInvariant();
        }
        var preview = new Border { Width = 24, Height = 20, CornerRadius = new(3), ToolTip = UiTextInspector.ColorHint };
        try { preview.Background = B(Validate(value)); } catch (ArgumentException) { }
        Field(title,Docked(preview.Margin(0,0,5),null,Entry(value,text =>
        {
            var hex = Validate(text);
            Edit(() => set(hex));
        })));
    }

    void Inspector()
    {
        for (int i = 0; i < tabs.Count; i++) Highlight(tabs[i], i == section);
        properties.Children.Clear();
        var node = Current;
        Field("名称",Entry(node.Name,name =>
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("请填写控件名称。");
            Edit(() => node.Name = name.Trim());
        }));
        properties.Children.Add(Toggle("启用节点",node.Enabled,b => Edit(() => node.Enabled = b)));
        if (selection.Count > 1) Hint("属性编辑仅作用于最后选中的控件。移位、对齐和删除作用于全部所选控件。");
        var elements = node.Components.OfType<HudComponent>().ToArray();
        if (section == 0) LayoutFields(node);
        else if (section == 1)
        {
            if (elements.Length == 0) Hint("请选中文字、图片或按钮。");
            foreach (var hud in elements) Appearance(hud);
        }
        else if (section == 2) Interaction(node, elements);
        else WindowAnimation();
    }

    void LayoutFields(GameObject node)
    {
        if (node.Get<CanvasComponent>() is { } canvas)
        {
            Group("画布");
            Field("渲染模式",Choice(["屏幕覆盖","摄像机","世界空间"], (int)canvas.RenderMode,
                i => Edit(() => UiLayout.SetRenderMode(node,canvas,(CuiGuang.Core.RenderMode)i))));
            if (canvas.RenderMode == CuiGuang.Core.RenderMode.WorldSpace) Hint("此处正视世界画布，实际空间位置和遮挡请在场景检查。");
            else
            {
                Field("缩放模式",Choice(["固定像素","随屏幕缩放"],canvas.ScaleMode,i => Edit(() => canvas.ScaleMode = i)));
                if (canvas.ScaleMode == 1)
                {
                    Pair("参考分辨率",canvas.ReferenceResolution,v => canvas.ReferenceResolution = Vector2.Max(Vector2.One,v));
                    Field("匹配",Choice(["宽高混合","扩展","收缩"],canvas.ScreenMatchMode,i => Edit(() => canvas.ScreenMatchMode = i)));
                    if (canvas.ScreenMatchMode == 0)
                        Field("高度权重",Number(canvas.MatchWidthOrHeight,n => Edit(() => canvas.MatchWidthOrHeight = Math.Clamp(n,0,1))));
                }
                else Field("缩放系数", Number(canvas.ScaleFactor,n => Edit(() => canvas.ScaleFactor = Math.Clamp(n,.01f,100))));
            }
            if (canvas.RenderMode == CuiGuang.Core.RenderMode.ScreenSpaceCamera)
                Field("平面距离",Number(canvas.PlaneDistance,n => Edit(() => canvas.PlaneDistance = Math.Max(.01f,n))));
            Field("绘制次序",Number(canvas.SortingOrder,n => Edit(() => canvas.SortingOrder = (int)n)));
        }
        if (node.Get<RectTransformComponent>() is { } rect)
        {
            if (UiLayout.CanEditAnchors(node))
            {
                Group("锚点预设");
                var grid = new UniformGrid { Columns = 4, Rows = 4 };
                string[] symbols = ["↖","↑","↗","↔ 上","←","·","→","↔ 中","↙","↓","↘","↔ 下","↕ 左","↕ 中","↕ 右","⤢"];
                for (int i = 0; i < 16; i++)
                {
                    int x = i%4, y = i/4 == 3 ? 3 : 2-i/4;
                    var btn = Btn(symbols[i], "保持外观，按 Alt 点击对齐或拉伸", () => Edit(() =>
                        UiLayout.ApplyAnchorPreset(node,x,y,width,height,Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))));
                    Highlight(btn, rect.AnchorMin == new Vector2(x==3?0:x*.5f, y==3?0:y*.5f) &&
                        rect.AnchorMax == new Vector2(x==3?1:x*.5f, y==3?1:y*.5f));
                    grid.Children.Add(btn.Margin(1,1));
                }
                properties.Children.Add(grid);
                Hint("点击保持外观，按 Alt 点击贴边或拉伸。");
                Pair("位置 X / Y",rect.AnchoredPosition,v => rect.AnchoredPosition = v);
                Pair("尺寸增量",rect.SizeDelta,v => rect.SizeDelta = v);
                Pair("最小锚点",rect.AnchorMin,v => rect.AnchorMin = v);
                Pair("最大锚点",rect.AnchorMax,v => rect.AnchorMax = v);
                Pair("轴心",rect.Pivot,v => rect.Pivot = v);
                Field("旋转 Z",Number(node.Rotation.Z, n => Edit(() => node.Rotation = node.Rotation with { Z=n })));
                Pair("缩放 X / Y",new(node.Scale.X,node.Scale.Y),v => node.Scale = new(v,node.Scale.Z));
            }
            else if (UiLayout.IsWorldRoot(node)) Pair("画布尺寸",rect.SizeDelta,v => rect.SizeDelta = Vector2.Max(Vector2.One,v));
            else if (node != Root) Hint("父级布局组管理位置与尺寸。添加布局元素后可设置首选尺寸或忽略布局。");
        }
        string[] kinds = ["CanvasGroup","HorizontalLayoutGroup","VerticalLayoutGroup","GridLayoutGroup","ContentSizeFitter","LayoutElement","ScrollView"];
        string[] names = ["画布组","水平布局","垂直布局","网格布局","尺寸适配器","布局元素","滚动列表"];
        foreach (var item in node.Components.OfType<UiControllerComponent>())
        {
            int i = Array.IndexOf(kinds,item.Kind.ToString());
            if (i < 0) continue;
            Group(names[i]);
            foreach (var prop in typeof(UiControllerComponent).GetProperties())
            {
                if (!SceneObjectFactory.ShowUIProperty(item,prop.Name,true,node) || !prop.CanWrite) continue;
                if (prop.GetValue(item) is {} value)
                    ValueField(Describe(prop.Name),value,v => prop.SetValue(item,v));
            }
            properties.Children.Add(Btn("移除" + names[i],"",() => Edit(() => node.Components.Remove(item))));
        }
        Group("添加布局组件");
        properties.Children.Add(Choice(["选择组件…",..names],0,i =>
        {
            if (i > 0) Edit(() => SceneObjectFactory.AddUIComponent(node,SceneObjectFactory.CreateUIComponent(kinds[i-1])));
        }));
    }

    static string Describe(string name) => name switch
    {
        "Enabled"=>"启用", "Spacing"=>"间距", "CellSize"=>"单元尺寸", "Columns"=>"列数", "Rows"=>"行数",
        "ChildAlignment"=>"子项对齐", "ReverseArrangement"=>"反向排列", "ChildControlWidth"=>"控制宽度",
        "ChildControlHeight"=>"控制高度", "ChildForceExpandWidth"=>"扩展宽度", "ChildForceExpandHeight"=>"扩展高度",
        "ContentSize"=>"内容尺寸", "ScrollOffset"=>"滚动偏移", "ScrollSensitivity"=>"滚动速度",
        "Horizontal"=>"水平滚动", "Vertical"=>"垂直滚动", "MinWidth"=>"最小宽度", "MinHeight"=>"最小高度",
        "PreferredWidth"=>"首选宽度", "PreferredHeight"=>"首选高度", "FlexibleWidth"=>"弹性宽度", "FlexibleHeight"=>"弹性高度",
        "HorizontalFit"=>"水平适配", "VerticalFit"=>"垂直适配", "IgnoreLayout"=>"忽略布局", "StartAxis"=>"填充方向",
        "StartCorner"=>"起始角", "Alpha"=>"透明度", "Interactable"=>"可交互", "BlocksRaycasts"=>"阻止穿透",
        "Min"=>"最小值", "Max"=>"最大值", "Value"=>"当前值", "Direction"=>"方向", "WholeNumbers"=>"仅整数",
        "Fill"=>"填充比例", "PreserveAspect"=>"保留比例", "Checked"=>"已选中", "CharacterLimit"=>"字数上限",
        "ReadOnly"=>"只读", _=>name
    };

    void ValueField(string title, object value, Action<object> set)
    {
        switch (value)
        {
            case float f: Field(title,Number(f,n => Edit(() => set(n)))); break;
            case int i: Field(title,Entry(i.ToString(),s =>
            {
                if (!int.TryParse(s,out int result)) throw new ArgumentException("请输入整数。");
                Edit(() => set(result));
            })); break;
            case bool b: properties.Children.Add(Toggle(title,b,n => Edit(() => set(n)))); break;
            case Vector2 v: Pair(title,v,x => set(x)); break;
            case Vector4 v:
                Pair("左 / 右",new(v.X,v.Y),p => set(v with { X=p.X,Y=p.Y }));
                Pair("上 / 下",new(v.Z,v.W),p => set(v with { Z=p.X,W=p.Y })); break;
            case Enum item:
                var options = Enum.GetValues(item.GetType());
                Field(title,Choice(Enum.GetNames(item.GetType()).Select(UiTextInspector.Option).ToArray(),
                    Array.IndexOf(options,item),i => Edit(() => set(options.GetValue(i)!))));
                break;
            case string text: Field(title,Entry(text,s => Edit(() => set(s)))); break;
        }
    }

    void Appearance(HudComponent hud)
    {
        Group("基本外观");
        ValueField("显示组件",hud.Enabled,b => hud.Enabled = (bool)b);
        ColorField("颜色",hud.Color,c => hud.Color = c);
        if (hud.Widget?.Kind is not (UiKind.Image or UiKind.RawImage or UiKind.Slider))
        {
            Field("文案",Entry(hud.Text,s => Edit(() => hud.Text = s.ReplaceLineEndings("\n")),true));
            Field("字号",Number(hud.FontSize,n => Edit(() => hud.FontSize = Math.Clamp(n,1,256))));
        }
        if (hud.Widget is {} widget)
        {
            if (widget.Kind is UiKind.Image or UiKind.RawImage)
            {
                Field("图像", new Studio.FileReference(project, "图像",
                    widget.PictureName ?? (widget.Picture != null ? "内嵌图像" : null),
                    [".png", ".jpg", ".jpeg", ".bmp"], path => Edit(() =>
                {
                    if (path == null) UiPictureAsset.Assign(widget, "", null);
                    else if (project != null && Studio.FileReference.InProject(project, path))
                        UiPictureAsset.Assign(widget, project.Root, Path.GetRelativePath(project.AssetRoot, path));
                    else UiPictureAsset.AssignFile(widget, path);
                }), message => Notice(message, true), embedded: true, hint: "图像将保存在预制体中"));
            }
            foreach (string name in SceneObjectFactory.WidgetProperties(widget.Kind))
            {
                var prop = typeof(UiWidget).GetProperty(name)!;
                var field = SceneComponentField.DescribeWidget(name);
                if (name == "Direction")
                    Field("方向",Choice(["左至右","右至左","下至上","上至下"],widget.Direction,n => Edit(() => widget.Direction = n)));
                else ValueField(field?.Caption ?? Describe(name),prop.GetValue(widget)!,v =>
                {
                    prop.SetValue(widget,v);
                    widget.Fill = Math.Clamp(widget.Fill,0,1);
                    widget.CharacterLimit = Math.Max(0,widget.CharacterLimit);
                    widget.Max = Math.Max(widget.Min,widget.Max);
                    widget.Value = Math.Clamp(widget.WholeNumbers ? MathF.Round(widget.Value) : widget.Value,widget.Min,widget.Max);
                });
                if (field?.Hint is { } hint) Hint(hint);
            }
        }
        if (hud.Kind == HudKind.Button)
        {
            Group("按钮状态");
            var palette = hud.ButtonStyle ?? new UiButtonStyle();
            properties.Children.Add(Toggle("独立状态颜色",hud.ButtonStyle != null,
                b => Edit(() => hud.ButtonStyle = b ? palette : null)));
            if (hud.ButtonStyle != null)
            {
                Field("预览状态",Choice(StateNames, (int)(buttonState ?? UiVisualState.Normal),
                    i => { buttonState = (UiVisualState)i; Redraw(); }));
                foreach (var state in Enum.GetValues<UiVisualState>())
                    ColorField(StateNames[(int)state],palette.Background(state), c =>
                    {
                        buttonState = state;
                        hud.ButtonStyle = state switch
                        {
                            UiVisualState.Hover => palette with { Hover=c }, UiVisualState.Pressed => palette with { Pressed=c },
                            UiVisualState.Focused => palette with { Focused=c }, UiVisualState.Disabled => palette with { Disabled=c },
                            _ => palette with { Normal=c }
                        };
                    });
            }
        }
        if (!hud.HasCanvasText()) return;
        var style = hud.TextStyle();
        foreach (var f in UiTextInspector.Fields)
        {
            if (!f.Visible(style)) continue;
            if (f.Header != null) Group(f.Header);
            if (f.Name == "FontFile")
            {
                if (project == null) continue;
                Field(f.Caption, new Studio.FileReference(project, f.Caption, style.FontFile, [".ttf", ".otf"],
                    path => Edit(() => hud.Typography = UiTextInspector.Embed(style, project.Root,
                        path == null ? null : Path.GetRelativePath(project.AssetRoot, path))),
                    message => Notice(message, true), hint: UiTextInspector.FontHint));
                continue;
            }
            void Set(object v) => hud.Typography = UiTextInspector.Change(style,f,v);
            if (f.Name.EndsWith("Color",StringComparison.Ordinal)) ColorField(f.Caption,(string)f.Property.GetValue(style)!,c => Set(c));
            else ValueField(f.Caption, f.Property.GetValue(style)!, Set);
        }
    }

    void WindowAnimation()
    {
        Group("窗口过渡");
        if (Root.Get<CanvasComponent>() is not {} canvas ||
            !Root.Children.Any(n => n.Name is "View" or "Bg"))
        {
            Hint("窗口动效使用根画布下的 View 内容区和 Bg 背景。画布组控制淡入淡出。");
            return;
        }
        Hint("按实际窗口逻辑预览，播放期间不运行游戏脚本。");
        var m = canvas.WindowMotion ?? new UiWindowMotion();
        Field("缓动",Choice(["弹性","平滑","线性"], (int)m.Ease,i => Edit(() => canvas.WindowMotion = m with { Ease=(UiWindowEase)i })));
        Field("入场秒数",Number(m.OpenSeconds,n => Edit(() => canvas.WindowMotion = m with { OpenSeconds=Math.Clamp(n,0,10) })));
        Field("退场秒数",Number(m.CloseSeconds,n => Edit(() => canvas.WindowMotion = m with { CloseSeconds=Math.Clamp(n,0,10) })));
        Field("入场缩放",Number(m.StartScale,n => Edit(() => canvas.WindowMotion = m with { StartScale=Math.Clamp(n,.01f,5) })));
        Field("退场缩放",Number(m.EndScale,n => Edit(() => canvas.WindowMotion = m with { EndScale=Math.Clamp(n,.01f,5) })));
        properties.Children.Add(Row(Btn("播放入场","",() => PlayMotion(true)),Btn("播放退场","",() => PlayMotion(false))).Margin(0,8));
        properties.Children.Add(Btn("恢复默认动效","",() => Edit(() => canvas.WindowMotion = null)));
    }
}
