using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    static readonly (string Label, string Shape)[] shapes3D =
    [
        ("立方体", "cube"), ("球体", "sphere"), ("胶囊体", "capsule"),
        ("圆柱体", "cylinder"), ("平面", "plane"), ("四边形", "quad")
    ];

    void CreateShape(string name, GameObject? parent = null) =>
        CreateSceneObject(name == "空对象" ? "empty" : shapes3D.Single(s => s.Label == name).Shape, parent);

    void CreateSceneObject(string shape, GameObject? parent = null)
    {
        if (playing) { Log("请先停止运行，再创建对象"); return; }
        // A UI action may insert a canvas and an event system along with the requested control.
        // Selecting an existing camera, sun or event system must leave redo intact.
        int count = scene.Objects.Count;
        var before = scene.Clone();
        GameObject item;
        try { item = SceneObjectFactory.Create(scene, shape, parent); }
        catch (Exception ex) { Log(ex.GetBaseException().Message); return; }
        filter.Clear();
        if (scene.Objects.Count == count)
        {
            Select(item);
            Log("已选中  ·  " + item.Name);
            return;
        }
        RecordUndo(before, scene.Objects.IndexOf(selected));
        if (parent == null && (shape == "empty" || shapes3D.Any(s => s.Shape == shape)))
        {
            var position = camera.Position + camera.Forward * 4;
            item.Position = shape == "plane" ? new(position.X, 0, position.Z) : position;
        }
        selected = item;
        RevealSelected();
        SetTool(2);
        RefreshAll();
        FrameNewCanvas(item);
        Log("已添加  ·  " + item.Name);
    }

    static MenuItem Submenu(ItemsControl parent, string title)
    {
        var group = new MenuItem { Header = title, InputGestureText = "›" };
        parent.Items.Add(group);
        return group;
    }

    static void MenuCommand(ItemsControl parent, string title, Action execute, string key = "")
    {
        var item = new MenuItem { Header = title, InputGestureText = key };
        item.Click += (_, _) => execute();
        parent.Items.Add(item);
    }

    static void MenuDivider(ItemsControl menu) =>
        menu.Items.Add(new Separator { Background = B("#454950"), Height = 1, Margin = new(4, 4, 4, 4) });

    void ShowCreateMenu(FrameworkElement? anchor) => CreationMenu(anchor: anchor).IsOpen = true;

    // In the hierarchy, right-clicking a row creates children. The toolbar and + menu create
    // root objects, except that UI controls respect the current canvas selection.
    ContextMenu CreationMenu(GameObject? parent = null, FrameworkElement? anchor = null)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = anchor,
            Placement = anchor == null ? PlacementMode.MousePoint : PlacementMode.Bottom
        };
        void Add(ItemsControl group, string label, string shape, string key = "") =>
            MenuCommand(group, label, () => CreateSceneObject(shape, parent), key);
        Add(menu, parent == null ? "创建空对象" : "创建空子对象", "empty", parent == null ? "Ctrl+Shift+N" : "Ctrl+Alt+N");
        if (anchor != null) MenuCommand(menu, "创建空子对象", () => CreateSceneObject("empty", selected), "Ctrl+Alt+N");
        MenuDivider(menu);
        var objects = Submenu(menu, "3D 对象");
        foreach (var (label, shape) in shapes3D) Add(objects, label, shape);
        var sprites = Submenu(Submenu(menu, "2D 对象"), "精灵");
        Add(sprites, "方形", "square");
        Add(sprites, "圆形", "circle");
        Add(sprites, "三角形", "triangle");
        Add(sprites, "六边形", "hexagon");
        var lights = Submenu(menu, "光照");
        Add(lights, "点光源", "light");
        Add(lights, "聚光灯", "spotLight");
        MenuDivider(lights);
        Add(lights, "选择平行光", "sun");
        Add(Submenu(menu, "特效"), "粒子系统", "particles");
        Add(Submenu(menu, "音频"), "音频源", "audio");
        Add(Submenu(menu, "视频"), "视频播放器", "video");
        var ui = Submenu(menu, "UI");
        void Widget(string label, string shape) =>
            MenuCommand(ui, label, () => CreateSceneObject(shape, anchor != null ? selected : parent));
        Widget("文本", "text");
        Widget("TMP 文字", "tmpText");
        Widget("图像", "image");
        Widget("原始图像", "rawImage");
        MenuDivider(ui);
        Widget("按钮", "button");
        Widget("开关", "toggle");
        Widget("滑动条", "slider");
        Widget("输入框", "inputField");
        Widget("面板", "panel");
        MenuDivider(ui);
        Add(ui, "画布", "canvas");
        Add(ui, "摄像机画布", "cameraCanvas");
        Add(ui, "世界空间画布", "worldCanvas");
        Add(ui, "事件系统", "eventSystem");
        Add(menu, "选择主摄像机", "camera");
        if (parent == null) MenuCommand(menu, "导入模型…", () => Import(), "Ctrl+I");
        if (parent != null || anchor != null)
        {
            MenuDivider(menu);
            MenuCommand(menu, "添加组件…", OpenComponentPicker, "Ctrl+Shift+A");
        }
        return menu;
    }
}
