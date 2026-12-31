using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using CuiGuang.Core;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

internal sealed partial class StudioSettingsWindow
{
    void CreateBuildView()
    {
        var sidebar = new StackPanel();
        sidebar.Children.Add(Text("目标平台",Muted,12,true).Margin(16,19,16,12));
        var windows = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M0,2L9,1V10H0Z M10,1L21,0V10H10Z M0,11H9V20L0,19Z M10,11H21V21L10,20Z"),
            Fill = B("#8AC5FF"), VerticalAlignment = VerticalAlignment.Center
        };
        sidebar.Children.Add(Box(Docked(windows,Kit.Icon("check",Success),Text("Windows",Fg,13,true).Margin(12)).Margin(16),Active,46));
        sidebar.Children.Add(Text("x86_64    ·    Direct3D 11",Soft,12).Margin(16,12));
        sidebar.Children.Add(Rule().Margin(16,6));
        var summary = new StackPanel { Margin = new(16,10,16,16) };
        sidebar.Children.Add(summary);

        var panel = new StackPanel { Margin = new(22,18,22,14) };
        body.Content = Split(Scroll(sidebar),Scroll(panel));
        var sceneCount = Text("",Muted,12);
        panel.Children.Add(Docked(null,sceneCount,Text("启动场景",Fg,16,true)));
        var scenes = new ListBox { Height = 144 };
        AutomationProperties.SetName(scenes,"启动场景");
        panel.Children.Add(new Border
        {
            Background = B(Dark), BorderBrush = B("#444951"), BorderThickness = new(1),
            CornerRadius = new(3), Child = scenes, Margin = new(0,12,0,6)
        });
        var hint = Note("");
        panel.Children.Add(hint);
        panel.Children.Add(Rule().Margin(0,15));
        panel.Children.Add(Text("输出目录",Fg,14,true));
        var destination = Input(root != null ? Path.Combine(root,"Build") :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"CuiGuangBuilds"));
        AutomationProperties.SetName(destination,"输出目录");
        var browse = Command("浏览…",() =>
        {
            var picker = new OpenFolderDialog { Title = "选择导出位置，将在目录内新建游戏文件夹" };
            if (Directory.Exists(destination.Text)) picker.InitialDirectory = destination.Text;
            else if (root != null) picker.InitialDirectory = root;
            if (picker.ShowDialog(this) == true) destination.Text = picker.FolderName;
        },width:80);
        panel.Children.Add(Docked(null,browse,destination.Margin(0,0,8)).Margin(0,10,0,6));
        panel.Children.Add(Note("每次构建都会新建游戏文件夹，保留之前的版本。",Muted));
        var autoOpen = Toggle(page == SettingsPage.Build,"构建后打开输出文件夹");
        panel.Children.Add(autoOpen.Margin(0,7,0,0));
        var result = new StackPanel { Visibility = Visibility.Collapsed };
        panel.Children.Add(result);
        var progress = new ProgressBar { Height = 3, IsIndeterminate = true, Visibility = Visibility.Collapsed };
        AddBar(progress,Dock.Bottom);
        bool trusted = false;
        var buildOnly = Command("构建",() => Start(false),page == SettingsPage.Build);
        var buildAndRun = Command("构建并运行",() => Start(true),page == SettingsPage.Run,112);
        actions.Children.Add(Command("关闭",Close).Margin(0,0,12));
        actions.Children.Add(buildOnly.Margin(0,0,8));
        actions.Children.Add(buildAndRun);
        scenes.SelectionChanged += (_,_) =>
        {
            bool valid = scenes.SelectedItem is ListBoxItem { Tag: string };
            bool snapshot = scenes.SelectedIndex == 0;
            hint.Text = !valid ? "默认启动场景已移走，请重新选择。" :
                snapshot ? "使用当前编辑状态，包括尚未保存的改动。" : "使用磁盘上的场景文件。未保存的改动不会写入此场景。";
            hint.Foreground = B(valid ? Soft : Warning);
            buildOnly.IsEnabled = buildAndRun.IsEnabled = valid;
        };

        void Refresh()
        {
            summary.Children.Clear();
            scenes.Items.Clear();
            summary.Children.Add(Text("游戏信息",Muted,12,true));
            var settings = ProjectSettings.Load(root);
            var files = ProjectSettings.Scenes(root);
            sceneCount.Text = files.Length == 0 ? "场景快照" : $"随包包含 {files.Length} 个项目场景";
            string title = settings.ProductName == "" ? "跟随场景名称" : settings.ProductName;
            summary.Children.Add(Text(title,Fg,13,true).Margin(0,9,0,4));
            summary.Children.Add(Text("版本  " + settings.Version,Soft,12));
            summary.Children.Add(Note(settings.Fullscreen ? "全屏启动" : $"窗口  {settings.Width} × {settings.Height}").Margin(0,6,0,11));
            if (root != null)
            {
                var options = Btn(Caption("sliders","项目设置…",Accent),"调整游戏名称、窗口和画质",() =>
                {
                    try
                    {
                        var project = new StudioSettingsWindow(root,sceneName,scenePath,SettingsPage.Project) { Owner = this };
                        if (project.ShowDialog() == true) Refresh();
                    }
                    catch (Exception e) { Status(e.Message, Warning); }
                });
                options.Background = B(Header);
                options.Height = 31;
                summary.Children.Add(options);
            }
            void SceneOption(string text, string? path, UIElement? tag, string tooltip)
            {
                var row = new ListBoxItem
                {
                    Content = Docked(Kit.Icon("scene",path == null ? Warning : Soft,15),tag,
                        Text(text,path == null ? Warning : Fg).Margin(10,0)),
                    Tag = path, ToolTip = tooltip, Height = 36, Padding = new(11,0,14,0)
                };
                AutomationProperties.SetName(row,text);
                scenes.Items.Add(row);
            }
            SceneOption(sceneName,"",Text("当前场景",Accent,12),string.IsNullOrEmpty(scenePath) ? "未保存的场景" : scenePath);
            int index = 0;
            foreach (var file in files)
            {
                if (file.Equals(settings.StartScene,StringComparison.OrdinalIgnoreCase)) index = scenes.Items.Count;
                SceneOption(file,file,Text("磁盘",Muted,12),file);
            }
            if (index == 0 && settings.StartScene.Length != 0)
            {
                index = scenes.Items.Count;
                SceneOption(settings.StartScene,null,Text("缺失",Warning),settings.StartScene);
            }
            scenes.SelectedIndex = index;
            scenes.ScrollIntoView(scenes.SelectedItem);
            Status(includeScripts ? "将编译项目脚本，请仅构建可信项目。" :
                root == null ? "Windows x64   ·   独立场景" : "通过 .cgproject 打开项目后才能编译 C# 脚本。");
        }
        Refresh();

        async void Start(bool run)
        {
            if (building || scenes.SelectedItem is not ListBoxItem { Tag: string choice } || build == null) return;
            try
            {
                string folder = destination.Text.Trim();
                if (!Path.IsPathFullyQualified(folder)) throw new IOException("请填写完整的输出目录，或点击「浏览」。");
                folder = Path.GetFullPath(folder);
                if (File.Exists(folder)) throw new IOException("输出位置是文件，请选择目录。");
                if (root != null && (Path.TrimEndingDirectorySeparator(folder)+Path.DirectorySeparatorChar)
                    .StartsWith(Path.Combine(root,"Assets")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("请选择项目 Assets 以外的目录。");
                if (includeScripts && !trusted)
                {
                    if (MessageBox.Show(this,"构建会编译并加载项目的 C# 脚本。请确认此项目来自可信来源。\n\n" + root,
                        "确认构建项目",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                    trusted = true;
                }
                building = true;
                result.Visibility = Visibility.Collapsed;
                actions.IsEnabled = body.IsEnabled = false;
                progress.Visibility = Visibility.Visible;
                Status("正在编译脚本、检查资源并生成 Windows 游戏…",Accent);
                var output = await build(folder,choice);
                ResultMessage = "已构建游戏  ·  " + output;
                Status("构建成功，请分发整个游戏文件夹。",Success);
                result.Children.Clear();
                void Open(bool play)
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = play ? Path.Combine(output,"Game.exe") : output,
                            WorkingDirectory = output, UseShellExecute = !play
                        });
                    }
                    catch (Exception e) { Status("已构建，但未能打开" + (play ? "游戏" : "目录") + "。" + e.Message,Warning); }
                }
                result.Children.Add(Docked(null,Command("打开目录",() => Open(false)),
                    Note(output,Success).Margin(0,0,10)).Margin(0,8,0,0));
                result.Visibility = Visibility.Visible;
                result.BringIntoView();
                if (autoOpen.IsChecked == true) Open(false);
                if (run) Open(true);
            }
            catch (Exception e) { Status(e.GetBaseException().Message,Warning); }
            finally
            {
                progress.Visibility = Visibility.Collapsed;
                actions.IsEnabled = body.IsEnabled = true;
                building = false;
            }
        }
    }
}
