using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    sealed record PanelContent(string Name, string Icon, UIElement Body, UIElement Actions);
    sealed record GroupView(DockNode Node, Grid Surface, StackPanel Tabs);
    readonly Dictionary<Pane, PanelContent> panels = [];
    readonly List<GroupView> groups = [];
    readonly List<Border> panelHosts = [];
    readonly Dictionary<Pane, Window> floatingWindows = [];
    DockLayout layout = null!;
    Pane? zoom;
    bool expanded => zoom != null;
    bool closingWorkspace, rebuilding;
    string LayoutFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CuiGuang", "Editor", "workspace.json");

    void SetupDesktop()
    {
        var sceneActions = BuildScreen();
        var plus = Tool("plus", "添加游戏对象", () => { });
        plus.Click += (_, _) => ShowCreateMenu(plus);
        panels[Pane.Scene] = new("场景", "cube", screen, sceneActions);
        panels[Pane.Game] = new("游戏", "game", gameScreen, Row(Text("主摄像机", Soft, 11.5).Margin(8),
            Tool("expand", "最大化游戏视口", () => ToggleZoom(Pane.Game))));
        panels[Pane.Hierarchy] = new("层级", "tree", BuildHierarchyBody(), plus);
        inspectorScroll = Scroll(inspector);
        panels[Pane.Inspector] = new("属性检查器", "sliders", inspectorScroll, Tool("more", "对象操作", ObjectMenu));
        panels[Pane.Project] = new("项目", "folder", BuildProjectBody(), ProjectActions());
        panels[Pane.Console] = new("控制台", "console", Scroll(console),
            Tool("trash", "清空控制台", ClearConsole));
        layout = LoadLayout() ?? DockLayout.Default(Width, Height);
        gameView = layout.Find(Pane.Game)?.Active == Pane.Game && layout.Find(Pane.Scene)?.Active != Pane.Scene;
        desktop.Background = B(Edge);
        desktop.ClipToBounds = true;
        BuildWorkspace();
    }

    DockLayout? LoadLayout()
    {
        if (args.Contains("--check")) return null;
        try { return File.Exists(LayoutFile) ? DockLayout.Parse(File.ReadAllText(LayoutFile)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    void SaveLayout()
    {
        if (args.Contains("--check")) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LayoutFile)!);
            var temp = LayoutFile + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(temp, layout.Encode());
            File.Move(temp, LayoutFile, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            status.Text = "布局保存失败  ·  " + ex.Message;
        }
    }

    void ResetLayout()
    {
        zoom = null;
        layout = DockLayout.Default(ActualWidth, ActualHeight);
        gameView = false;
        BuildWorkspace();
        UpdateToolbar(); SaveLayout();
        Log("已恢复默认布局");
    }

    void Expand() => ToggleZoom(gameView ? Pane.Game : Pane.Scene);

    void ToggleZoom(Pane pane)
    {
        if (floatingWindows.TryGetValue(pane, out var win))
        {
            win.WindowState = win.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }
        zoom = zoom == null ? pane : null;
        ShowPane(pane, true);
    }

    void ShowPane(Pane pane, bool rebuild = false)
    {
        if (activePage != null && pane == Pane.Project && !floatingWindows.ContainsKey(pane))
        {
            drawerOpen = true; UpdateDrawer(); return;
        }
        if (activePage != null && !floatingWindows.ContainsKey(pane)) ActivatePage(null);
        if (pane is Pane.Game or Pane.Scene) gameView = pane == Pane.Game;
        if (floatingWindows.TryGetValue(pane, out var floating))
        {
            if (floating.WindowState == WindowState.Minimized) floating.WindowState = WindowState.Normal;
            floating.Activate();
        }
        else if (layout.Find(pane) is { } node)
        {
            if (zoom != null && zoom != pane) { zoom = null; rebuild = true; }
            if (node.Active != pane) { node.Active = pane; rebuild = true; }
            if (rebuild) BuildWorkspace();
        }
        if (pane is Pane.Scene or Pane.Game)
        {
            UpdateToolbar();
            panels[pane].Body.Focus();
        }
    }

    // Reparent the existing controls. Resizing or moving a tab must not rebuild
    // the asset library, discard inspector changes or recreate the renderer.
    void BuildWorkspace()
    {
        rebuilding = true;
        try
        {
            ReleaseDrawer();
            foreach (var host in panelHosts) host.Child = null;
            panelHosts.Clear(); groups.Clear(); desktop.Children.Clear();
            foreach (var (id, win) in floatingWindows.ToArray())
            {
                win.Content = null;
                if (layout.Windows.Any(w => w.Id == id)) continue;
                floatingWindows.Remove(id);
                win.Close();
            }
            desktop.Children.Add(BuildBranch(zoom is { } pane ? DockNode.Group(pane) : layout.Root));
            desktop.Children.Add(dropCanvas);
            if (IsLoaded) RestoreFloating();
            overlayWidth = -1;
        }
        finally { rebuilding = false; UpdateDrawer(); }
    }

    UIElement BuildBranch(DockNode node)
    {
        if (node.A == null) return BuildGroup(node, false);
        bool stacked = node.Vertical;
        var area = new Grid { ClipToBounds = true };
        var one = BuildBranch(node.A);
        var two = BuildBranch(node.B!);
        var divider = new GridSplitter
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = stacked ? GridResizeDirection.Rows : GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Background = B(Edge), ShowsPreview = true, Focusable = false
        };
        divider.MouseEnter += (_, _) => divider.Background = B("#C7834F");
        divider.MouseLeave += (_, _) => divider.Background = B(Edge);
        double Minimum(DockNode child) => stacked
            ? (child.Tabs.Contains(Pane.Project) ? 175 : 118)
            : (child.Tabs.Contains(Pane.Inspector) ? 246 : 164);
        if (stacked)
        {
            area.RowDefinitions.Add(new() { Height = new(node.Ratio, GridUnitType.Star), MinHeight = Minimum(node.A) });
            area.RowDefinitions.Add(new() { Height = new GridLength(4) });
            area.RowDefinitions.Add(new() { Height = new(1 - node.Ratio, GridUnitType.Star), MinHeight = Minimum(node.B!) });
            Grid.SetRow(divider, 1); Grid.SetRow(two, 2);
        }
        else
        {
            area.ColumnDefinitions.Add(new() { Width = new(node.Ratio, GridUnitType.Star), MinWidth = Minimum(node.A) });
            area.ColumnDefinitions.Add(new() { Width = new GridLength(4) });
            area.ColumnDefinitions.Add(new() { Width = new(1 - node.Ratio, GridUnitType.Star), MinWidth = Minimum(node.B!) });
            Grid.SetColumn(divider, 1); Grid.SetColumn(two, 2);
        }
        area.Children.Add(one); area.Children.Add(two); area.Children.Add(divider);
        divider.DragCompleted += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            double a = stacked ? area.RowDefinitions[0].ActualHeight : area.ColumnDefinitions[0].ActualWidth;
            double b = stacked ? area.RowDefinitions[2].ActualHeight : area.ColumnDefinitions[2].ActualWidth;
            if (a > 0 && b > 0) node.Ratio = a / (a + b);
            SaveLayout();
        });
        return area;
    }

    Grid BuildGroup(DockNode node, bool floating)
    {
        var id = node.Active;
        var spec = panels[id];
        var surface = new Grid { Background = B(Bg), ClipToBounds = true };
        var tabs = Row();
        foreach (var pane in node.Tabs)
        {
            var tab = MakeTab(pane, pane == id);
            tabs.Children.Add(tab);
        }
        var scroller = new ScrollViewer
        {
            Content = tabs, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
        };
        scroller.PreviewMouseWheel += (_, e) =>
        {
            scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset - Math.Sign(e.Delta) * 78);
            e.Handled = true;
        };
        var options = Tool("down", "面板选项", () => PanelMenu(id), 23);
        options.Padding = new(2);
        var actions = new Border { Child = spec.Actions, VerticalAlignment = VerticalAlignment.Center };
        var body = new Border { Child = spec.Body, ClipToBounds = true };
        panelHosts.Add(actions); panelHosts.Add(body);
        var header = Box(Docked(null, Row(actions, options), scroller), Header, 33);
        surface.Children.Add(Below(header, body));
        // When narrow, keep every tab reachable and give the tools a row of their own.
        var toolRow = new Border { Background = B(Header), Visibility = Visibility.Collapsed };
        var toolScroll = new ScrollViewer { Content = toolRow, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        toolScroll.PreviewMouseWheel += (_, e) => { toolScroll.ScrollToHorizontalOffset(toolScroll.HorizontalOffset - Math.Sign(e.Delta) * 62); e.Handled = true; };
        var contents = (DockPanel)surface.Children[0];
        DockPanel.SetDock(toolScroll, Dock.Top);
        contents.Children.Insert(1, toolScroll);
        panelHosts.Add(toolRow);
        void Fit()
        {
            var wideTools = id is Pane.Scene or Pane.Project;
            double needed = (id == Pane.Scene ? 390 : wideTools ? 255 : id == Pane.Game ? 110 : 32) + Math.Min(200, 76 * node.Tabs.Count) + 26;
            bool stacked = id == Pane.Project
                ? surface.ActualWidth < 240 : wideTools && surface.ActualWidth < needed;
            if (stacked && actions.Child != null)
            {
                actions.Child = null;
                toolRow.Child = spec.Actions;
                toolRow.Visibility = Visibility.Visible;
            }
            else if (!stacked && toolRow.Child != null)
            {
                toolRow.Child = null;
                actions.Child = spec.Actions;
                toolRow.Visibility = Visibility.Collapsed;
            }
            if (!wideTools) actions.Visibility = surface.ActualWidth < 155 ? Visibility.Collapsed : Visibility.Visible;
        }
        surface.SizeChanged += (_, _) => { if (surface.IsLoaded) Fit(); };
        surface.Loaded += (_, _) =>
        {
            Fit();
            int index = node.Tabs.IndexOf(id);
            if (tabs.Children.Count > 1 && index >= 0 && index < tabs.Children.Count)
                ((FrameworkElement)tabs.Children[index]).BringIntoView();
        };
        if (!floating) groups.Add(new(node, surface, tabs));
        return surface;
    }

    Border MakeTab(Pane pane, bool current)
    {
        var spec = panels[pane];
        var tab = Box(Caption(spec.Icon, spec.Name, current ? Fg : Soft).Margin(11), current ? Bg : Header, 33);
        tab.BorderThickness = new Thickness(0, 0, 0, 2);
        tab.BorderBrush = B(current ? Accent : "Transparent");
        tab.ToolTip = spec.Name + "    拖动停靠  ·  双击最大化  ·  右键选项";
        tab.Cursor = Cursors.Hand;
        if ((pane is Pane.Scene or Pane.Hierarchy) && !current)
        {
            tab.AllowDrop = true;
            tab.DragEnter += (_, e) =>
            {
                if (CanDropProjectAsset(e) || e.Data.GetDataPresent(DataFormats.FileDrop))
                    Dispatcher.BeginInvoke(() => ShowPane(pane));
            };
        }
        tab.MouseEnter += (_, _) => { if (!current) tab.Background = B("#373B42"); };
        tab.MouseLeave += (_, _) => { if (!current) tab.Background = B(Header); };
        tab.MouseRightButtonUp += (_, e) => { e.Handled = true; PanelMenu(pane); };
        tab.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (e.ClickCount == 2) { ToggleZoom(pane); return; }
            if (tab.CaptureMouse()) dockDrag = new(pane, tab, e.GetPosition(tab));
        };
        tab.MouseMove += (_, e) =>
        {
            if (dockDrag?.Source != tab || !tab.IsMouseCaptured) return;
            if (e.LeftButton != MouseButtonState.Pressed) { EndDockDrag(); return; }
            var pt = e.GetPosition(tab);
            if (zoom == null && (dockDrag.Moving || (pt - dockDrag.Start).Length > 5))
                PreviewDock(tab.PointToScreen(pt));
        };
        tab.LostMouseCapture += (_, _) => { if (dockDrag?.Source == tab) EndDockDrag(); };
        tab.MouseLeftButtonUp += (_, e) =>
        {
            if (dockDrag?.Source != tab) return;
            e.Handled = true;
            var drag = dockDrag;
            var pt = tab.PointToScreen(e.GetPosition(tab));
            EndDockDrag();
            if (drag.Moving) FinishDock(pane, pt);
            else ShowPane(pane);
        };
        return tab;
    }

    void PanelMenu(Pane pane)
    {
        var items = new List<(string, string, Action)>();
        if (layout.Find(pane) is { } group && group.Tabs.Count > 1)
            foreach (var other in group.Tabs.Where(p => p != pane))
                items.Add(("切换到" + panels[other].Name, "", () => ShowPane(other)));
        items.Add((zoom == null ? "最大化面板" : "还原面板", "双击标签", () => ToggleZoom(pane)));
        if (floatingWindows.ContainsKey(pane))
            items.Add(("停靠回主窗口", "", () => ReturnPanel(pane)));
        else if (layout.Root.A != null || layout.Root.Tabs.Count > 1)
            items.Add(("浮动窗口", "", () => FloatPanel(pane, PointToScreen(new Point(ActualWidth / 3, 125)))));
        items.Add(("恢复默认布局", "", ResetLayout));
        Menu(null, items.ToArray());
    }
}
