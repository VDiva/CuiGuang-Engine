using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using CuiGuang.Core;
using CuiGuang.Updates;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

internal enum SettingsPage { Project, Preferences, Build, Run, Layers }

// A single set of dialogs is used by the WPF editor and the GPUI viewport host.
internal sealed partial class StudioSettingsWindow : Window
{
    readonly string? root;
    readonly string sceneName;
    readonly string? scenePath;
    readonly SettingsPage page;
    readonly int[] usedLayers;
    readonly Func<string,string,string,Task<string>>? build;
    readonly Func<string,string,string,Task<PublishedUpdate>>? exportDelta;
    readonly DockPanel surface = new();
    readonly TextBlock status = Text("", Soft, 12);
    readonly StackPanel actions = Row();
    readonly TextBox search = new() { Width = 210, Height = 28 };
    readonly ContentControl body = new();
    const string Sidebar = "#232529", Divider = "#3E4248", Success = "#83DEAF", Warning = "#F1BF7D";
    bool building;
    readonly bool includeScripts;
    public string ResultMessage { get; private set; } = "";
    readonly Scene? currentScene;
    internal Scene? PendingLighting { get; private set; }

    public StudioSettingsWindow(string? root, string sceneName, string? scenePath, SettingsPage page,
        Func<string,string,string,Task<string>>? build = null, bool includeScripts = true,
        Func<string,string,string,Task<PublishedUpdate>>? exportDelta = null, int[]? usedLayers = null, Scene? currentScene = null)
    {
        this.root = root;
        this.currentScene = currentScene;
        this.sceneName = sceneName;
        this.scenePath = scenePath;
        this.page = page;
        this.usedLayers = usedLayers ?? [];
        this.build = build;
        this.exportDelta = exportDelta;
        this.includeScripts = root != null && includeScripts;
        bool exporting = page is SettingsPage.Build or SettingsPage.Run;
        Title = page switch
        {
            SettingsPage.Preferences => "首选项", SettingsPage.Project or SettingsPage.Layers => "项目设置",
            SettingsPage.Run => "构建并运行", _ => "构建设置"
        };
        var assembly = GetType().Assembly.GetName().Name;
        foreach (var resource in new[] { "Styles.xaml", "Settings/Controls.xaml" })
            Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"/{assembly};component/{resource}", UriKind.Relative)
            });
        bool project = page is SettingsPage.Project or SettingsPage.Layers;
        Width = project ? Math.Min(892, SystemParameters.WorkArea.Width * .96) : exporting ? 840 : 800;
        Height = Math.Min(project ? 654 : exporting ? 584 : 536, SystemParameters.WorkArea.Height * .94);
        MinWidth = 690;
        MinHeight = 410;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 44, ResizeBorderThickness = new(5), GlassFrameThickness = new(0),
            CornerRadius = new(0), UseAeroCaptionButtons = false
        });
        Background = B(Bg);
        Foreground = B(Fg);
        FontFamily = new("Microsoft YaHei UI");
        FontSize = 12.5;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        var titleIcon = project ? "cube" : exporting ? "game" : "sliders";
        var title = Row(Kit.Icon(titleIcon, Accent, 18), Text(Title, Fg, 14, true).Margin(9,0,12), Line());
        string scope = page == SettingsPage.Preferences ? "本机用户" :
            root == null ? "独立场景" : Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        var close = Tool("close", "关闭  Esc", Close, 34);
        AutomationProperties.SetName(close,"关闭");
        WindowChrome.SetIsHitTestVisibleInChrome(close, true);
        AddBar(Box(Docked(title,close,Text(scope,Soft).Margin(6,0,10)).Margin(16,0,7), "#1B1D21", 44), Dock.Top);
        status.TextWrapping = TextWrapping.Wrap;
        status.MaxHeight = 54;
        status.Cursor = Cursors.Arrow;
        var footer = Docked(null,actions,status.Margin(0,0,12)).Margin(16,12);
        AddBar(new Border { Background = B(Sidebar), BorderThickness = new(0,1,0,0), BorderBrush = B(Edge),
            Child = footer }, Dock.Bottom);
        Content = new Border { BorderThickness = new(1), BorderBrush = B("#515760"), Child = surface };
        Closing += (_,e) => e.Cancel = building;
        PreviewKeyDown += (_,e) =>
        {
            if (building) return;
            if (e.Key == Key.Escape && Keyboard.FocusedElement is not ComboBox { IsDropDownOpen:true })
            {
                e.Handled = true;
                if (search.Text.Length != 0) search.Clear();
                else Close();
            }
            if (!exporting && e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                search.Focus();
                search.SelectAll();
                e.Handled = true;
            }
        };
        if (exporting) CreateBuildView();
        else CreateSettingsView();
        surface.Children.Add(body);
    }

    void AddBar(UIElement element, Dock position)
    {
        DockPanel.SetDock(element,position);
        surface.Children.Add(element);
    }

    void Status(string message, string color = Soft)
    {
        status.Text = message;
        status.Foreground = B(color);
        status.ToolTip = message;
    }

    static Button Command(string text, Action action, bool primary = false, double width = 88)
    {
        var button = Btn(text, "", action, width);
        button.Height = 31;
        button.Background = B(primary ? "#2869A8" : "#3A3E46");
        button.Foreground = B(primary ? "#FFFFFF" : Fg);
        button.FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal;
        button.FontSize = 12.5;
        return button;
    }

    static Border Split(UIElement navigation, UIElement content) =>
        Box(Docked(new Border { Background = B(Sidebar), Width = 196, BorderBrush = B(Edge),
            BorderThickness = new(0,0,1,0), Child = navigation }, null, content));

    static Border Rule() => new() { Height = 1, Background = B(Divider) };

    static TextBlock Note(string message, string color = Soft)
    {
        var label = Text(message, color, 12);
        label.TextWrapping = TextWrapping.Wrap;
        label.LineHeight = 20;
        return label;
    }

    static TextBox Input(object value)
    {
        var box = new TextBox { Text = value.ToString(), Height = 29, Padding = new(8,0,8,0) };
        box.GotKeyboardFocus += (_,_) => box.SelectAll();
        return box;
    }

    static CheckBox Toggle(bool value, string label) => new() { Content = label, IsChecked = value };
}
