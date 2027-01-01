using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using CuiGuang.Core;
using CuiGuang.Runtime;
using CuiGuang.Updates;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

internal sealed partial class StudioSettingsWindow
{
    void CreateBuildView()
    {
        var sidebar = new StackPanel();
        sidebar.Children.Add(Text("目标平台",Muted,12,true).Margin(16,19,16,12));
        var platforms = new ListBox();
        AutomationProperties.SetName(platforms,"目标平台");
        foreach (var (name, runtime) in new[]
        {
            ("Windows", "x64  ·  Direct3D 11"), ("Web", "WebAssembly"),
            ("Linux", "WebAssembly 桌面启动包"), ("Android", "Gradle 工程"), ("iOS", "Xcode 工程")
        })
        {
            var item = new ListBoxItem { Tag = name, Padding = new(14,6,8,6),
                Content = Below(Text(name,Fg,13,true),Text(runtime,Soft,11.5).Margin(0,3,0,0)) };
            AutomationProperties.SetName(item,name);
            platforms.Items.Add(item);
        }
        sidebar.Children.Add(platforms);
        string platform = "Windows";
        sidebar.Children.Add(Rule().Margin(16,6));
        var summary = new StackPanel { Margin = new(16,10,16,16) };
        sidebar.Children.Add(summary);
        var backend = Note("");
        bool development = false;
        void ShowBackend() => backend.Text = (platform == "Windows" ? ".NET 10 JIT" : ".NET WebAssembly") +
            (development ? "  ·  开发" : "  ·  发布");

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
        bool canExportDelta = includeScripts && exportDelta != null;
        var browse = Command("浏览…",() =>
        {
            var picker = new OpenFolderDialog { Title = "选择输出目录" };
            if (Directory.Exists(destination.Text)) picker.InitialDirectory = destination.Text;
            else if (root != null) picker.InitialDirectory = root;
            if (picker.ShowDialog(this) == true) destination.Text = picker.FolderName;
        },width:80);
        panel.Children.Add(Docked(null,browse,destination.Margin(0,0,8)).Margin(0,10,0,6));
        var formatHint = Note("",Soft);
        panel.Children.Add(formatHint);
        if (root != null)
            panel.Children.Add(Note("场景、脚本和资源会自动加密打包。未引用的文本和配置也会随包发布，请将密钥等私密文件移出 Assets。",Soft));
        var autoOpen = Toggle(page == SettingsPage.Build,canExportDelta ? "完成后打开输出文件夹" : "构建后打开输出文件夹");
        AutomationProperties.SetName(autoOpen,"构建后打开输出文件夹");
        panel.Children.Add(autoOpen.Margin(0,7,0,0));
        HotUpdateView? updates = null;
        var windowsUpdates = new StackPanel();
        panel.Children.Add(windowsUpdates);
        if (includeScripts && root != null)
        {
            try { updates = new HotUpdateView(this,windowsUpdates,root); }
            catch (Exception e)
            {
                windowsUpdates.Children.Add(Note("无法读取热更新配置，本次构建将关闭热更新。" + e.Message,Warning).Margin(0,8,0,0));
            }
        }
        var result = new StackPanel { Visibility = Visibility.Collapsed };
        panel.Children.Add(result);
        var progress = new ProgressBar { Height = 3, IsIndeterminate = true, Visibility = Visibility.Collapsed };
        AddBar(progress,Dock.Bottom);
        panel.Children.Add(Command("发布检查与体积对比",Review,width:172).Margin(0,8,0,4));
        bool trusted = false;
        var buildOnly = Command("构建",() => Start(false),page == SettingsPage.Build,canExportDelta ? 70 : 88);
        var buildAndRun = Command("构建并运行",() => Start(true),page == SettingsPage.Run,112);
        actions.Children.Add(Command("关闭",Close,width:canExportDelta ? 66 : 88).Margin(0,0,12));
        Button? deltaButton = null;
        if (canExportDelta)
        {
            deltaButton = Command("导出热更新增量包",() => Start(false,deltaOnly:true),width:134);
            AutomationProperties.SetName(deltaButton,"导出热更新增量包");
            deltaButton.ToolTip = "与上一版发布目录对比，仅导出变更文件和 latest.json。";
            actions.Children.Add(deltaButton.Margin(0,0,8));
        }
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
            if (deltaButton != null) deltaButton.IsEnabled = valid && updates != null && platform == "Windows";
        };

        void ReadyStatus() => Status(includeScripts ? $"将为 {platform} 编译项目脚本，请仅构建可信项目。" :
            root == null ? $"{platform}   ·   独立场景" : "通过 .cgproject 打开项目后才能编译 C# 脚本。");

        platforms.SelectionChanged += (_,_) =>
        {
            if (platforms.SelectedItem is not ListBoxItem { Tag: string selected }) return;
            platform = selected;
            ShowBackend();
            bool windows = platform == "Windows";
            windowsUpdates.Visibility = windows ? Visibility.Visible : Visibility.Collapsed;
            if (deltaButton != null)
            {
                deltaButton.Visibility = windowsUpdates.Visibility;
                deltaButton.IsEnabled = windows && updates != null && scenes.SelectedItem is ListBoxItem { Tag: string };
            }
            buildAndRun.Width = windows ? 112 : 142;
            buildAndRun.Content = windows ? "构建并运行" : "构建并打开目录";
            formatHint.Text = platform switch
            {
                "Web" => "生成 WebAssembly 网页和 game.cgdata。请在 localhost 预览或通过 HTTPS 部署。",
                "Linux" => "生成包含本地 WebAssembly 播放器的 Linux 桌面启动包。",
                "Android" => "生成内置 WebAssembly 播放器的 Gradle 工程。请在 Android Studio 中构建、签名和安装。",
                "iOS" => "生成内置 WebAssembly 播放器的 Xcode 工程。请在 macOS 上使用 Xcode 设置签名并构建。",
                _ => "每次构建都会新建游戏目录。请将 Game.exe 和 Game_Data 等文件一起分发。" +
                    (canExportDelta ? "单独导出增量包只生成发布目录。" : "")
            };
            if (!windows) formatHint.Text += " 此目标不发布 Windows 热更新包。";
            result.Visibility = Visibility.Collapsed;
            ReadyStatus();
        };
        platforms.SelectedIndex = 0;

        void Refresh()
        {
            summary.Children.Clear();
            scenes.Items.Clear();
            summary.Children.Add(Text("游戏信息",Muted,12,true));
            var settings = ProjectSettings.Load(root);
            updates?.RefreshVersion(settings.Version);
            var files = ProjectSettings.Scenes(root);
            sceneCount.Text = files.Length == 0 ? "场景快照" : $"随包包含 {files.Length} 个项目场景";
            string title = settings.ProductName == "" ? "跟随场景名称" : settings.ProductName;
            var identity = Below(Text(title,Fg,13,true),Text("版本  " + settings.Version,Soft,12).Margin(0,4,0,0));
            identity.ToolTip = title + "  ·  " + settings.Version;
            FrameworkElement? badge = null;
            try
            {
                if (ProjectIcon.Png(root,settings.DefaultIcon,80) is { } png)
                    badge = new Image { Source = IconPicker.Bitmap(png), Width = 36, Height = 36 }.Margin(0,0,9,0);
            }
            catch (Exception ex) { badge = Text("!",Warning,16,true).Margin(0,0,9,0); badge.ToolTip = ex.Message; }
            summary.Children.Add(Docked(badge,null,identity).Margin(0,8,0,4));
            development = settings.DevelopmentBuild;
            ShowBackend();
            if (includeScripts)
            {
                summary.Children.Add(backend);
                summary.Children.Add(Note("代码混淆  " + (development ? "开发构建已跳过" : settings.ObfuscateScripts ? "开启" : "关闭")));
            }
            summary.Children.Add(Note(settings.Fullscreen ? "全屏启动" : $"窗口  {settings.Width} × {settings.Height}").Margin(0,1,0,8));
            if (root != null)
            {
                var options = Btn(Caption("sliders","项目设置…",Accent),"调整游戏名称、窗口和画质",() =>
                {
                    try
                    {
                        var project = new StudioSettingsWindow(root,sceneName,scenePath,SettingsPage.Project,
                            usedLayers:usedLayers) { Owner = this };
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
            ReadyStatus();
        }
        Refresh();

        async void Review()
        {
            if (building || scenes.SelectedItem is not ListBoxItem { Tag: string choice }) return;
            if (currentScene == null) { Status("请停止运行后检查场景。",Warning); return; }
            try
            {
                building=true;
                body.IsEnabled=actions.IsEnabled=false;
                progress.Visibility=Visibility.Visible;
                Status("正在检查各场景与发布资源…");
                var copy=currentScene.Clone();
                string target=platform;
                var report=await Task.Run(()=>ReleaseReview.Scan(ProjectSettings.ResolveScene(root,choice,copy),root,target));
                ShowReport(report);
                Status($"检查完成，{report.Diagnostics.Length} 条提示。");
            }
            catch(Exception e) { Status(e.GetBaseException().Message,Warning); }
            finally
            {
                building=false;
                body.IsEnabled=actions.IsEnabled=true;
                progress.Visibility=Visibility.Collapsed;
            }
        }

        async void Start(bool run, bool deltaOnly = false)
        {
            if (building || scenes.SelectedItem is not ListBoxItem { Tag: string choice }) return;
            string target = platform;
            bool windows = target == "Windows";
            if (deltaOnly && !windows) return;
            if (deltaOnly ? exportDelta == null || updates == null : build == null) return;
            ResultMessage = "";
            result.Visibility = Visibility.Collapsed;
            try
            {
                string folder = destination.Text.Trim();
                if (!Path.IsPathFullyQualified(folder)) throw new IOException("请填写完整的输出目录，或点击「浏览」。");
                folder = Path.GetFullPath(folder);
                if (File.Exists(folder)) throw new IOException("输出位置是文件，请选择目录。");
                if (root != null && (Path.TrimEndingDirectorySeparator(folder)+Path.DirectorySeparatorChar)
                    .StartsWith(Path.Combine(root,"Assets")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("请选择项目 Assets 以外的目录。");
                var baseline = windows ? updates?.Validate(deltaOnly) : null;
                if (includeScripts && !trusted)
                {
                    if (MessageBox.Show(this,"构建会编译并加载项目的 C# 脚本。请确认此项目来自可信来源。\n\n" + root,
                        "确认构建项目",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                    trusted = true;
                }
                building = true;
                if (windows) updates?.Save();
                actions.IsEnabled = body.IsEnabled = false;
                progress.Visibility = Visibility.Visible;
                string? output = null;
                PublishedUpdate? release = null;
                if (deltaOnly)
                {
                    if (baseline == null) throw new InvalidDataException("请选择包含 latest.json 的上一版发布目录。");
                    Status("正在对比上一版并导出热更新增量包…",Accent);
                    release = await exportDelta!(folder,choice,baseline);
                    ResultMessage = $"已导出热更新增量包  ·  {release.Changed} 个变更文件  ·  {release.Directory}";
                    Status($"增量包已导出，变更文件 {release.Changed} 个。",Success);
                }
                else
                {
                    Status($"正在编译脚本、检查资源并生成 {target} 构建…",Accent);
                    output = await build!(folder,choice,target);
                    if (windows && updates?.Enabled == true && root != null)
                    {
                        Status("正在校验游戏文件并生成签名发布目录…",Accent);
                        try { release = await Task.Run(() => UpdatePublisher.Publish(root,output,baseline)); }
                        catch (Exception e)
                        {
                            ResultMessage = "热更新发布失败，请勿分发本次构建。" + e.GetBaseException().Message;
                            Status(ResultMessage,Warning);
                            return;
                        }
                    }
                    ResultMessage = $"已构建 {target}  ·  " + output + (release == null ? "" : "    热更新发布目录  ·  " + release.Directory);
                    Status(!windows ? $"{target} 构建已生成。" : release == null ? "构建成功，请分发整个游戏文件夹。" :
                        "构建成功。请先上传 files，再上传 latest.json。",Success);
                }
                result.Children.Clear();
                if(output!=null && root!=null)
                {
                    try
                    {
                        if(ReleaseReview.LastBuild(root,target) is {} summarySize)
                        {
                            var change=summarySize.Previous is long old ? $"    较上版 {(summarySize.Bytes-old)/1048576d:+0.00;-0.00;0.00} MiB" : "";
                            result.Children.Add(Note($"完整输出目录    {summarySize.Bytes/1048576d:N2} MiB{change}",Soft));
                        }
                    }
                    catch (Exception e) { result.Children.Add(Note("体积统计不可用 · "+e.Message,Warning)); }
                }
                void Open(string directory, bool play = false)
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = play ? Path.Combine(directory,"Game.exe") : directory,
                            WorkingDirectory = directory, UseShellExecute = !play
                        });
                    }
                    catch (Exception e) { Status("未能打开" + (play ? "游戏" : "目录") + "。" + e.Message,Warning); }
                }
                if (output != null)
                    result.Children.Add(Docked(null,Command(release == null ? "打开目录" : "游戏目录",() => Open(output)),
                        Note(output,Success).Margin(0,0,10)).Margin(0,8,0,0));
                if (release != null)
                {
                    result.Children.Add(Docked(null,Command("发布目录",() => Open(release.Directory)),
                        Note(release.Directory,Success).Margin(0,0,10)).Margin(0,6,0,0));
                    result.Children.Add(Note($"发布序号 {release.Revision}    ·    共 {release.Files} 个文件，本次生成 {release.Changed} 个。",Soft).Margin(0,6,0,0));
                    result.Children.Add(Note("先上传 files 并保留已有文件，再上传 latest.json。",Success));
                }
                result.Visibility = Visibility.Visible;
                result.BringIntoView();
                if (autoOpen.IsChecked == true || run && !windows) Open(output ?? release!.Directory);
                if (run && windows && output != null) Open(output,true);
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
