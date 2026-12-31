using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    sealed class Document(string extension, string title, EditorPage page, ProjectAsset? asset, GameObject? owner)
    {
        public readonly string Extension = extension;
        public readonly string Title = title;
        public readonly EditorPage Page = page;
        public GameObject? Owner = owner;
        public ProjectAsset? Asset = asset;
        public Window? Floating;
        public FrameworkElement Frame = null!;
        public readonly TextBlock Label = Text("");
        public readonly TextBlock Caption = Text("", Soft, 12);
        public bool Writable = true;
        public object? Builtin;
        public Action? Place;
        public string Name => Asset == null ? Title : Path.GetFileNameWithoutExtension(Asset.Path);
    }

    readonly List<Document> documents = [];
    readonly StackPanel documentTabs = Row();
    readonly Grid documentSurface = new();
    readonly Border firstPage = new(), secondPage = new(), drawerBody = new(), drawerActions = new();
    readonly GridSplitter pageDivider = new() { Width = 5, Background = B(Edge), HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly System.Windows.Threading.DispatcherTimer documentTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    readonly TextBlock homeLabel = Text("");
    Document? activePage, partner;
    UIElement sceneTools = null!, tabHeader = null!;
    Grid documentArea = null!;
    RowDefinition drawerSize = null!;
    bool drawerOpen;
    double drawerHeight = 210;

    void InstallDocuments(DockPanel root, UIElement toolbar)
    {
        sceneTools = toolbar;
        var scroller = new ScrollViewer { Content = documentTabs, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false };
        scroller.PreviewMouseWheel += (_, e) => { scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset - Math.Sign(e.Delta) * 140); e.Handled = true; };
        var tools = Row(Btn(Caption("folder", "项目"), "显示项目资源  Ctrl+空格", ToggleDrawer),
            Tool("plus", "新建资源", AddAssetMenu), Tool("save", "全部保存", () => SaveDocuments(true)),
            Tool("down", "所有标签页", () => Menu(null, documents.Select(d => (d.Label.Text, d.Extension, (Action)(() => ActivatePage(d)))).ToArray())));
        tabHeader = Box(Docked(null, tools, scroller), Dark, 35);
        DockPanel.SetDock(tabHeader, Dock.Top);
        root.Children.Insert(1, tabHeader);
        var stack = new Grid();
        stack.Children.Add(desktop);
        documentArea = new Grid { Background = B(Bg) };
        documentArea.RowDefinitions.Add(new() { MinHeight = 230 });
        documentArea.RowDefinitions.Add(new() { Height = GridLength.Auto });
        documentArea.RowDefinitions.Add(drawerSize = new() { Height = new(0) });
        documentArea.Children.Add(documentSurface);
        var resize = new GridSplitter { Height = 5, Background = B(Edge), HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center, ResizeDirection = GridResizeDirection.Rows };
        var drawer = Below(Box(Docked(Caption("folder", "项目", Accent).Margin(10), drawerActions, new Border()), Header, 32), drawerBody);
        drawer.ClipToBounds = true;
        Grid.SetRow(resize, 1); Grid.SetRow(drawer, 2);
        documentArea.Children.Add(resize); documentArea.Children.Add(drawer);
        stack.Children.Add(documentArea); root.Children.Add(stack);
        documentTimer.Tick += (_, _) => UpdateDocumentNames();
        LayoutPages();
    }

    void ToggleDrawer()
    {
        if (activePage == null || floatingWindows.ContainsKey(Pane.Project)) { ShowPane(Pane.Project); return; }
        if (drawerOpen) drawerHeight = Math.Max(150, drawerSize.ActualHeight);
        drawerOpen = !drawerOpen;
        UpdateDrawer();
    }

    void ReleaseDrawer()
    {
        drawerActions.Child = null;
        drawerBody.Child = null;
    }

    void UpdateDrawer()
    {
        if (documentArea == null) return;
        bool show = activePage != null && drawerOpen && !floatingWindows.ContainsKey(Pane.Project);
        drawerSize.MinHeight = show ? 135 : 0;
        drawerSize.Height = new GridLength(show ? Math.Min(drawerHeight, Math.Max(140, ActualHeight * .42)) : 0);
        documentArea.Children[1].Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || drawerBody.Child != null) return;
        var spec = panels[Pane.Project];
        foreach (var host in panelHosts)
            if (host.Child == spec.Body || host.Child == spec.Actions) host.Child = null;
        drawerActions.Child = spec.Actions;
        drawerBody.Child = spec.Body;
    }

    void UpdateDocumentNames()
    {
        homeLabel.Text = SceneLabel;
        foreach (var d in documents)
        {
            var file = project?.Find(d.Asset?.Id);
            bool missing = d.Asset != null && file == null;
            bool changed = file != null && (file.Modified != d.Asset!.Modified || file.Size != d.Asset.Size);
            if (file != null && !changed) d.Asset = file;
            string text = d.Name + (d.Page.Dirty() ? " *" : "") + (missing ? " · 已移走" : changed ? " · 外部修改" : "");
            d.Label.Text = text;
            d.Caption.Text = (AssetKindOf(d.Extension)?.Label ?? d.Title) + "   /   " + text;
            d.Label.ToolTip = file?.Path ?? d.Asset?.Path ?? d.Title;
            if (d.Floating != null) d.Floating.Title = d.Caption.Text;
        }
    }

    void LayoutPages()
    {
        bool editing = activePage != null;
        firstPage.Child = secondPage.Child = null;
        documentSurface.Children.Clear();
        documentSurface.ColumnDefinitions.Clear();
        documentArea.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        desktop.Visibility = sceneTools.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        if (!editing && drawerBody.Child != null) { ReleaseDrawer(); BuildWorkspace(); }
        UpdateDrawer();
        if (editing)
        {
            firstPage.Child = activePage!.Frame;
            documentSurface.Children.Add(firstPage);
            if (partner != null)
            {
                documentSurface.ColumnDefinitions.Add(new() { MinWidth = 260 });
                documentSurface.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                documentSurface.ColumnDefinitions.Add(new() { MinWidth = 260 });
                Grid.SetColumn(pageDivider, 1); Grid.SetColumn(secondPage, 2);
                secondPage.Child = partner.Frame;
                documentSurface.Children.Add(pageDivider);
                documentSurface.Children.Add(secondPage);
            }
        }
        RefreshDocumentTabs();
    }

    void RefreshDocumentTabs()
    {
        tabHeader.Visibility = documents.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (documents.Count == 0) documentTimer.Stop(); else documentTimer.Start();
        UpdateDocumentNames();
        documentTabs.Children.Clear();
        void Tab(Document? d)
        {
            bool current = d == activePage;
            var label = d?.Label ?? homeLabel;
            if (label.Parent is Panel old) old.Children.Remove(label);
            label.MaxWidth = 168;
            label.Foreground = B(current ? Accent : Fg);
            var main = Btn(Row(Icon(d == null ? "scene" : d.Floating != null ? "expand" : AssetKindOf(d.Extension)?.Icon ?? "frame",
                current ? Accent : Soft), label.Margin(7,0,1)), d == null ? "返回场景" : "", () => ActivatePage(d));
            var row = Row(main);
            if (d == null)
            {
                main.AllowDrop = true;
                main.DragEnter += (_, e) =>
                {
                    if (CanDropProjectAsset(e)) Dispatcher.InvokeAsync(() => ActivatePage(null));
                };
            }
            if (d != null)
            {
                row.Children.Add(Tool("close", "关闭标签  Ctrl+W", () => ClosePage(d), 24));
                row.ContextMenu = AssetMenu(("在旁边打开", "", () => SplitPage(d)), (d.Floating == null ? "浮动窗口" : "停靠", "", () => FloatPage(d)),
                    ("关闭其他标签", "", () => ClosePages(documents.Where(x => x != d))), ("关闭全部资源", "", () => ClosePages(documents)));
                Point start = default;
                main.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(main);
                main.PreviewMouseMove += (_, e) =>
                {
                    if (e.LeftButton != MouseButtonState.Pressed || !main.IsMouseCaptured || (e.GetPosition(main) - start).Length < 8) return;
                    main.ReleaseMouseCapture();
                    DragDrop.DoDragDrop(main, new DataObject("CuiGuang.Document", d), DragDropEffects.Move);
                };
                row.AllowDrop = true;
                row.Drop += (_, e) =>
                {
                    if (e.Data.GetData("CuiGuang.Document") is not Document source || !documents.Contains(source)) return;
                    int at = documents.IndexOf(d);
                    documents.Remove(source); documents.Insert(at, source);
                    RefreshDocumentTabs(); e.Handled = true;
                };
                row.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) ClosePage(d); };
            }
            var tab = Box(row, current ? Header : Dark, 34);
            tab.BorderThickness = new(0, 0, 1, 2);
            tab.BorderBrush = B(current ? Accent : Edge);
            documentTabs.Children.Add(tab);
            if (current) Dispatcher.InvokeAsync(() => tab.BringIntoView());
        }
        Tab(null);
        foreach (var d in documents) Tab(d);
    }

    void ActivatePage(Document? page)
    {
        if (page?.Floating is Window window) { window.WindowState = WindowState.Normal; window.Activate(); return; }
        if (page == activePage && partner == null) return;
        partner = null; activePage = page;
        LayoutPages();
        if (page == null && screen.IsVisible) screen.Focus();
    }

    void SplitPage(Document d)
    {
        if (d.Floating != null) FloatPage(d);
        var other = activePage != d ? activePage : documents.LastOrDefault(x => x != d && x.Floating == null);
        if (other == null) { Log("请先打开两个资源标签后再分屏。"); return; }
        activePage = other; partner = d;
        LayoutPages();
    }

    void FloatPage(Document d)
    {
        if (d.Floating != null) { d.Floating.Close(); return; }
        if (activePage == d) activePage = partner;
        if (partner == d || partner == activePage) partner = null;
        LayoutPages();
        var win = ExtensionWindow(d.Name, d.Frame, 1180, 760);
        d.Floating = win;
        win.PreviewKeyDown += (_, e) => DocumentKeys(d, e);
        win.Closed += (_, _) =>
        {
            d.Floating = null; win.Content = null;
            if (!closingWorkspace && documents.Contains(d)) ActivatePage(d);
        };
        win.Show(); RefreshDocumentTabs();
    }
}
