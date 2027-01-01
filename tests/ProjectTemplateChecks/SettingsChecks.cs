using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.Editor;

static class SettingsChecks
{
    public static void Run(string root, string output)
    {
        Directory.CreateDirectory(output);
        var file = Path.Combine(root,"Library","test-prefs.json");
        var prefs = new EditorPreferences
        {
            AutoBackup=false, RotateStep=30, InvertY=true, McpEnabled=false, SoftwareModelPreview=true,
            ScriptEditor=Path.Combine(root,"已移走的 IDE","Code.exe")
        };
        prefs.Save(file);
        Require(EditorPreferences.Load(out var notice,file) == prefs && notice == null,
            "personal settings round trip preserves missing IDE and other preferences");
        File.WriteAllText(file,"{}");
        var legacy = EditorPreferences.Load(out _,file);
        Require(!legacy.SoftwareModelPreview, "legacy settings retain hardware previews");
        Require(legacy.McpEnabled,"MCP default for existing profiles");
        Require(legacy.ScriptEditor=="","existing profiles default to automatic IDE detection");
        File.WriteAllText(file,"{ bad");
        Require(EditorPreferences.Load(out var warning,file) == new EditorPreferences() && warning != null,
            "invalid preferences fall back without overwriting");
        ExceptionDispatchInfo? failure = null;
        // Exercise the same dispatcher and resource lifetime as a bridge without a WPF Application.
        foreach (var (page,explicitProject) in new[] {
            (SettingsPage.Project,false), (SettingsPage.Project,true), (SettingsPage.Layers,false),
            (SettingsPage.Preferences,false), (SettingsPage.Build,false),
            (SettingsPage.Run,false), (SettingsPage.Build,true) })
        {
            var thread = new Thread(() =>
            {
                try
                {
                    string? scene = null, target = null;
                    var window = new StudioSettingsWindow(root,"Main",null,page,(folder,choice,platform) =>
                    {
                        target=platform;
                        scene=choice;
                        return Task.FromResult(folder);
                    },includeScripts:explicitProject,exportDelta:(_,choice,_) =>
                    {
                        scene=choice;
                        throw new InvalidOperationException("Unexpected delta export");
                    },usedLayers:page==SettingsPage.Layers ? [8] : null,currentScene:World.Create())
                    {
                        ShowActivated=false, ShowInTaskbar=false, WindowStartupLocation=WindowStartupLocation.Manual,
                        Left=SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth-1, Top=0
                    };
                    T Find<T>(string name) where T : FrameworkElement => Walk(window).OfType<T>()
                        .Single(el => AutomationProperties.GetName(el)==name);
                    void Click(string text) => Walk(window).OfType<Button>().Single(b => Equals(b.Content,text))
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    void SelectSection(string name)
                    {
                        Find<ListBoxItem>(name).IsSelected=true;
                        window.UpdateLayout();
                    }
                    void ShowAllLayers(bool show)
                    {
                        Find<CheckBox>("显示全部层").IsChecked=show;
                        window.UpdateLayout();
                    }
                    CheckBox[] Cells() => Walk(window).OfType<CheckBox>()
                        .Where(box=>box.IsVisible && AutomationProperties.GetName(box).StartsWith("层碰撞 ",StringComparison.Ordinal))
                        .ToArray();
                    async Task Build()
                    {
                        var button = Walk(window).OfType<Button>().Single(b => Equals(b.Content,"构建"));
                        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        // The mock exporter completes synchronously, but the post-build inventory is asynchronous.
                        for (int i=0; i<1000 && !button.IsEnabled; i++) await Task.Delay(10);
                        Require(button.IsEnabled,"build finished and re-enabled controls");
                    }
                    window.ContentRendered += async (_,_) =>
                    {
                        try
                        {
                            void Capture(string fileName)
                            {
                                window.UpdateLayout();
                                using var stream = File.Create(Path.Combine(output,fileName));
                                var bitmap = new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32);
                                bitmap.Render(window);
                                var encoder = new PngBitmapEncoder();
                                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                                encoder.Save(stream);
                            }
                            if (page == SettingsPage.Layers)
                            {
                                Require(Find<ListBoxItem>("层管理").IsSelected && Find<TextBox>("层名称 1").IsVisible &&
                                    Find<TextBox>("层名称 1").Text=="玩家","open layer management directly from inspector");
                                SelectSection("碰撞矩阵");
                                Require(Cells().Length==36 && Find<CheckBox>("层碰撞 8,31").IsVisible,
                                    "occupied unnamed layer participates in the compact matrix");
                                Find<CheckBox>("层碰撞 1,2").RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount)
                                    { RoutedEvent=Mouse.MouseEnterEvent });
                                Capture("LayerMatrixCompact.png");
                                Click("取消");
                                return;
                            }
                            if (page == SettingsPage.Project && explicitProject)
                            {
                                var icon = Find<StudioSettingsWindow.IconPicker>("游戏图标");
                                Require(icon.Value == "Assets/Icons/图标.png" &&
                                    Find<Border>("图标预览").Child is Image { Source: BitmapSource { PixelWidth: 128 } },
                                    "reopen game icon and render the saved project asset");
                                Capture("PlayerIdentity.png");
                                Click("清除");
                                Require(icon.Value == "", "clear game icon");
                                Find<TextBox>("搜索设置").Text = "IL2CPP";
                                window.UpdateLayout();
                                Require(Find<TextBlock>("脚本后端").IsVisible, "find actual script backend via IL2CPP");
                                SelectSection("脚本编译");
                                Require(Find<TextBox>("脚本宏定义").Text == "DEMO;DLC" &&
                                    Find<CheckBox>("开发构建").IsChecked == true,"reopen script settings");
                                SelectSection("输入映射");
                                Require(Find<TextBox>("按键 Jump").Text=="F,JoystickButton0" &&
                                    Find<TextBox>("触屏文字 Jump").Text=="起跳","reopen jump and touch mappings");
                                SelectSection("音频混音");
                                Require(Find<TextBox>("音乐").Text=="0","reopen muted music");
                                Require(Find<CheckBox>("三维物理").IsChecked==false,"reopen with BepuPhysics disabled");
                                Find<ListBoxItem>("渲染管线").IsSelected=true;
                                Require(Find<ComboBox>("管线预设").SelectedIndex==(int)RenderPipelinePreset.URP &&
                                    Find<ComboBox>("渲染路径").SelectedIndex==(int)RenderPath.Deferred &&
                                    Find<CheckBox>("后处理").IsChecked==false, "reopen pipeline keeps manual overrides");
                                Require(Equals(Find<ComboBox>("动态分辨率").SelectedItem,"90 FPS") &&
                                    Find<ComboBox>("最低渲染比例") is { IsEnabled:true, SelectedItem:"75%" },
                                    "reopen GPU budget and minimum scale");
                                Find<TextBox>("搜索设置").Text="碰撞矩阵";
                                window.UpdateLayout();
                                Require(Find<CheckBox>("层碰撞 1,2") is { IsVisible:true, IsChecked:false } &&
                                    Find<CheckBox>("层碰撞 31,31").IsChecked==false, "reopen saved collision matrix through search");
                                Click("恢复默认值");
                                window.UpdateLayout();
                                Require(Find<CheckBox>("三维物理").IsChecked==true,"restore BepuPhysics by default");
                                Require(Find<TextBox>("应用标识").Text == "" && Find<TextBox>("构建号").Text == "1" &&
                                    Find<CheckBox>("单实例").IsChecked == false && Find<CheckBox>("后台运行").IsChecked == true &&
                                    Find<CheckBox>("开发构建").IsChecked == false && Find<TextBox>("脚本宏定义").Text == "",
                                    "restore player and compilation defaults");
                                Require(Find<ComboBox>("管线预设").SelectedIndex==(int)RenderPipelinePreset.BuiltIn &&
                                    Find<ComboBox>("渲染路径").SelectedIndex==(int)RenderPath.Forward &&
                                    Find<CheckBox>("后处理").IsChecked==true, "reset to built-in pipeline");
                                Require(Find<ComboBox>("动态分辨率").SelectedIndex==0 &&
                                    !Find<ComboBox>("最低渲染比例").IsEnabled,"reset dynamic resolution");
                                SelectSection("层管理");
                                Require(Find<TextBox>("层名称 1").Text=="" && Find<TextBox>("层名称 31").Text=="",
                                    "reset layer names");
                                SelectSection("碰撞矩阵");
                                Require(Cells().Length==1 && Find<CheckBox>("层碰撞 0,0").IsChecked==true,
                                    "reset leaves the default layer visible");
                                ShowAllLayers(true);
                                Require(Cells().Length==528 && Cells().All(box=>box.IsChecked==true),"reset all layer pairs");
                                Click("取消");
                                Require(ProjectSettings.Load(root).PhysicsLayers.DisabledCollisions.Length==2,"cancel keeps saved layer pairs");
                                Require(ProjectSettings.Load(root).RenderPipeline.Preset==RenderPipelinePreset.URP,"cancel keeps saved preset");
                                return;
                            }
                            Capture(explicitProject ? "BuildProject.png" : page+".png");
                            if (page == SettingsPage.Project)
                            {
                                SelectSection("物理模拟");
                                var bepu = Find<CheckBox>("三维物理");
                                Require(bepu.IsVisible && bepu.IsChecked==true,"BepuPhysics checked on new projects");
                                Capture("Physics.png");
                                bepu.IsChecked=false;
                                SelectSection("光照烘焙");
                                Require(Find<ComboBox>("探针网格").SelectedIndex==2 && Find<TextBox>("最长秒数").Text=="120",
                                    "baking defaults and probe grid");
                                Capture("LightBake.png");
                                SelectSection("插件管理");
                                Click("检查依赖");
                                Capture("Packages.png");
                                SelectSection("输入映射");
                                Capture("Bindings.png");
                                SelectSection("音频混音");
                                Capture("AudioMixer.png");
                                SelectSection("玩家设置");
                                Find<TextBox>("产品名称").Text="山海";
                                Find<ComboBox>("默认启动场景").SelectedIndex=1;
                                var icon = Find<StudioSettingsWindow.IconPicker>("游戏图标");
                                var external = Path.Combine(Path.GetDirectoryName(root)!,"图标.png");
                                var png = new PngBitmapEncoder();
                                png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(2,1,96,96,PixelFormats.Bgra32,
                                    null,new byte[] { 222,160,40,255, 20,88,14,255 },8)));
                                using (var file = File.Create(external)) png.Save(file);
                                icon.SelectFile(external);
                                Require(icon.Value == "Assets/Icons/图标.png" && !File.Exists(Path.Combine(root,icon.Value)),
                                    "outside artwork is pending until Save");
                                SelectSection("发布与运行");
                                Find<TextBox>("应用标识").Text="com.studio.game";
                                Find<TextBox>("构建号").Text="38";
                                Find<CheckBox>("单实例").IsChecked=true;
                                Find<CheckBox>("后台运行").IsChecked=false;
                                Capture("Publishing.png");
                                SelectSection("脚本编译");
                                Find<TextBox>("脚本宏定义").Text="DEMO; DLC; DEMO";
                                Find<CheckBox>("开发构建").IsChecked=true;
                                Capture("Compilation.png");
                                SelectSection("输入映射");
                                Find<TextBox>("按键 Jump").Text="F,JoystickButton0";
                                Find<TextBox>("触屏文字 Jump").Text="起跳";
                                Capture("InputOptions.png");
                                SelectSection("音频混音");
                                Find<TextBox>("音乐").Text="0";
                                Capture("AudioMix.png");
                                var path=Find<ComboBox>("渲染路径");
                                var preset=Find<ComboBox>("管线预设");
                                Find<ListBoxItem>("渲染管线").IsSelected=true;
                                Require(path.IsVisible && path.SelectedIndex==0 && preset.IsVisible && preset.Items.Count==4 &&
                                    Equals(preset.SelectedItem,"内置渲染管线"),"default built-in forward pipeline");
                                foreach (var choice in new[]{ RenderPipelinePreset.HDRP, RenderPipelinePreset.Toon, RenderPipelinePreset.URP })
                                {
                                    Find<CheckBox>("天气效果").IsChecked=false;
                                    Find<CheckBox>("分块光照").IsChecked=false;
                                    preset.SelectedIndex=(int)choice;
                                    var defaults=RenderPipelineAsset.ForPreset(choice);
                                    Require(path.SelectedIndex==(int)defaults.Path &&
                                        Find<CheckBox>("水面反射").IsChecked==defaults.WaterReflections &&
                                        Find<CheckBox>("后处理").IsChecked==defaults.PostProcessing &&
                                        Find<CheckBox>("天气效果").IsChecked==defaults.Weather &&
                                        Find<CheckBox>("分块光照").IsChecked==defaults.LightTiles, $"apply pipeline preset {choice}");
                                    if (choice==RenderPipelinePreset.HDRP) Capture("RenderPipeline.png");
                                }
                                path.SelectedIndex=1;
                                var budget = Find<ComboBox>("动态分辨率");
                                var minimumScale = Find<ComboBox>("最低渲染比例");
                                Require(budget.SelectedIndex==0 && !minimumScale.IsEnabled,"default fixed resolution");
                                budget.SelectedItem="90 FPS";
                                Require(minimumScale.IsEnabled,"enable dynamic resolution floor");
                                minimumScale.SelectedItem="85%";
                                Find<ComboBox>("渲染比例").SelectedItem="75%";
                                Require(Equals(minimumScale.SelectedItem,"75%"),"limit minimum to manual scale");
                                Find<ComboBox>("渲染比例").SelectedItem="100%";
                                Find<CheckBox>("水面反射").IsChecked=false;
                                Find<CheckBox>("后处理").IsChecked=false;
                                SelectSection("层管理");
                                var names = new Dictionary<int,string>
                                {
                                    [1]="玩家", [2]="友方子弹", [3]="敌人", [4]="墙体", [5]="道具", [31]="触发区"
                                };
                                foreach (var (id,name) in names) Find<TextBox>($"层名称 {id}").Text=name;
                                Capture("LayerNames.png");
                                SelectSection("碰撞矩阵");
                                var cells=Cells();
                                Require(cells.Length==28 && !cells.Any(box=>AutomationProperties.GetName(box)=="层碰撞 2,1") &&
                                    Find<CheckBox>("层碰撞 1,2").IsVisible, "seven layers show one triangle including diagonal");
                                Click("全部禁用");
                                ShowAllLayers(true);
                                Require(Cells().Length==528 && Cells().Count(box=>box.IsChecked==false)==28 &&
                                    Find<CheckBox>("层碰撞 6,6").IsChecked==true, "disable only visible layer pairs");
                                ShowAllLayers(false);
                                Click("全部允许");
                                Require(Cells().Length==28 && Cells().All(box=>box.IsChecked==true),"enable visible layer pairs");
                                Find<CheckBox>("层碰撞 1,2").IsChecked=false;
                                Find<CheckBox>("层碰撞 31,31").IsChecked=false;
                                Click("添加层…");
                                window.UpdateLayout();
                                Require(Find<ListBoxItem>("层管理").IsSelected && Find<TextBox>("层名称 2").Text=="友方子弹",
                                    "add layer opens layer management without losing edits");
                                Find<TextBox>("层名称 31").Clear();
                                SelectSection("碰撞矩阵");
                                Require(Find<CheckBox>("层碰撞 31,31").IsChecked==false,"keep unnamed layer with disabled collisions visible");
                                SelectSection("层管理");
                                Find<TextBox>("层名称 31").Text=names[31];
                                SelectSection("碰撞矩阵");
                                var pair=Find<CheckBox>("层碰撞 1,2");
                                Require(pair.IsChecked==false && Find<CheckBox>("层碰撞 31,31").IsChecked==false,
                                    "retain matrix edits after changing layer names");
                                pair.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount) { RoutedEvent=Mouse.MouseEnterEvent });
                                Require(Find<TextBlock>("当前层组合").Text=="玩家   ↔   友方子弹" &&
                                    Find<TextBlock>("层碰撞状态").Text=="已禁用碰撞","hover identifies both layers and their collision state");
                                Capture("LayerMatrix.png");
                                ShowAllLayers(true);
                                Find<CheckBox>("层碰撞 31,31").BringIntoView();
                                Capture("LayerMatrixEnd.png");
                                Find<TextBox>("搜索设置").Text="窗口宽度";
                                var width=Find<TextBox>("窗口宽度");
                                Require(width.IsVisible && !path.IsVisible,"settings search across categories");
                                width.Text="1";
                                Click("保存");
                                Require(window.IsVisible && ProjectSettings.Load(root)==new ProjectSettings() &&
                                    !File.Exists(Path.Combine(root,icon.Value)),"reject invalid width without importing artwork");
                                width.Text="1234";
                                Click("保存");
                                Require(ProjectSettings.Load(root) is { Width:1234, ProductName:"山海", StartScene:"Assets/Scenes/Main.cgs",
                                    ApplicationIdentifier:"com.studio.game", BuildNumber:38, ForceSingleInstance:true, RunInBackground:false,
                                    ScriptingDefineSymbols:"DEMO;DLC", DevelopmentBuild:true, DefaultIcon:"Assets/Icons/图标.png" } &&
                                    File.ReadAllBytes(Path.Combine(root,icon.Value)).SequenceEqual(File.ReadAllBytes(external)),
                                    "save project settings and selected startup scene");
                                Require(ProjectSettings.Load(root).RenderPipeline is { Preset:RenderPipelinePreset.URP, Path:RenderPath.Deferred,
                                    DynamicResolution: {TargetFps:90, MinimumScale:.75f},
                                    WaterReflections:false, Weather:true, PostProcessing:false, LightTiles:true },
                                    "save render path and independent pipeline features");
                                var layers=ProjectSettings.Load(root).PhysicsLayers;
                                Require(names.All(entry=>layers.GetName(entry.Key)==entry.Value) &&
                                    layers.DisabledCollisions.SequenceEqual([new PhysicsLayers.Pair(1,2),new(31,31)]),
                                    "save layer names and unique pairs");
                            }
                            else if (page == SettingsPage.Preferences)
                            {
                                Find<TextBox>("搜索设置").Text="MCP";
                                Capture("Mcp.png");
                                var access = Find<CheckBox>("本机访问");
                                Require(access.IsVisible && access.IsEnabled != EditorPreferences.McpDisabledByEnvironment,
                                    "MCP access switch and environment override");
                                var json = Find<Button>("复制 MCP 配置").ToolTip as string;
                                var toml = Find<Button>("复制 Codex 配置").ToolTip as string;
                                Require(json?.Contains("mcpServers") == true && json.Contains("--mcp") &&
                                    toml?.Contains("[mcp_servers.cuiguang]") == true && toml.Contains("--mcp"),
                                    "MCP client configuration formats");
                                var search=Find<TextBox>("搜索设置");
                                foreach (var query in new[] { "vscode", "Rider", "IDE" })
                                {
                                    search.Text=query;
                                    window.UpdateLayout();
                                    Require(Find<ListBox>("外部 IDE").IsVisible && !access.IsVisible,
                                        "find script editor by "+query);
                                }
                                search.Clear();
                                SelectSection("脚本编辑器");
                                var editors=Find<ListBox>("外部 IDE");
                                var paths=editors.Items.Cast<ListBoxItem>().Select(item=>item.Tag as string).ToArray();
                                Require(paths.Length>0 && paths[0]=="" &&
                                    paths.Skip(1).All(path=>path!=null && Path.IsPathFullyQualified(path) &&
                                        Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase)) &&
                                    paths.Distinct(StringComparer.OrdinalIgnoreCase).Count()==paths.Length,
                                    "automatic IDE followed by unique executable paths");
                                editors.SelectedIndex=0;
                                Capture("ScriptEditor.png");
                                int choice=paths.Length>1 ? 1 : 0;
                                editors.SelectedIndex=choice;
                                Click("重新检测");
                                window.UpdateLayout();
                                Require(Find<ListBox>("外部 IDE").SelectedItem is ListBoxItem selected &&
                                    Equals(selected.Tag,paths[choice]),"rescan keeps the selected IDE");
                                Click("恢复默认值");
                                window.UpdateLayout();
                                Require(Find<ListBox>("外部 IDE").SelectedIndex==0,"reset to automatic IDE detection");
                                Require(Find<TextBox>("备份间隔（秒）").Text=="90","reset preference draft");
                                Click("取消");
                            }
                            else if (explicitProject)
                            {
                                var button=Find<Button>("导出热更新增量包");
                                var targets=Find<ListBox>("目标平台");
                                targets.SelectedIndex=1;
                                Require(!button.IsVisible && !button.IsEnabled && !Find<CheckBox>("游戏启动时检查热更新").IsVisible,
                                    "non-Windows builds hide Windows publishing controls");
                                targets.SelectedIndex=0;
                                Require(button.IsVisible && button.IsEnabled,"standalone export available in project build settings");
                                Click("导出热更新增量包");
                                window.UpdateLayout();
                                var baseline=Find<TextBox>("基线发布目录");
                                Require(Find<CheckBox>("游戏启动时检查热更新").IsChecked==true &&
                                    Find<ComboBox>("发布方式").SelectedIndex==1 && baseline.IsVisible,
                                    "standalone button enables updates and exposes the baseline");
                                Find<TextBox>("发布目录 URL").Text="http://127.0.0.1:8080/";
                                Click("导出热更新增量包");
                                Require(scene==null && window.ResultMessage.Length==0 &&
                                    !File.Exists(Path.Combine(root,"ProjectSettings","Updates.json")),
                                    "missing baseline neither exports nor saves settings");
                            }
                            else
                            {
                                Require(!Walk(window).OfType<Button>().Any(b=>Equals(b.Content,"导出热更新增量包")),
                                    "standalone export hidden outside an explicit project");
                                var choices=Find<ListBox>("启动场景");
                                Require(choices.SelectedIndex==1,"build preselects project default");
                                if (page==SettingsPage.Run) choices.SelectedIndex=0;
                                var folder=Find<TextBox>("输出目录");
                                folder.Text=Path.Combine(root,"Assets","Bad");
                                Click("构建");
                                Require(scene==null,"reject output under Assets");
                                folder.Text=Path.Combine(root,"Build");
                                Walk(window).OfType<CheckBox>().Single().IsChecked=false;
                                await Build();
                                Require(scene==(page==SettingsPage.Run ? "" : "Assets/Scenes/Main.cgs") && window.ResultMessage.Length>0,
                                    "build callback receives selected scene");
                                Require(target=="Windows","Windows remains the default target");
                                var targets=Find<ListBox>("目标平台");
                                foreach (var name in new[] {"Web","Linux","Android","iOS"})
                                {
                                    targets.SelectedIndex++;
                                    await Build();
                                    Require(target==name && window.ResultMessage.Contains(name),"build target " + name);
                                }
                            }
                        }
                        catch (Exception e) { failure=ExceptionDispatchInfo.Capture(e); }
                        finally { if (window.IsVisible) window.Close(); }
                    };
                    window.ShowDialog();
                }
                catch (Exception e) { failure=ExceptionDispatchInfo.Capture(e); }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            failure?.Throw();
        }
    }

    static void Require(bool ok,string test)
    {
        if (!ok) throw new InvalidOperationException(test);
        Console.WriteLine("PASS "+test);
    }

    static IEnumerable<DependencyObject> Walk(DependencyObject parent)
    {
        yield return parent;
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var child in Walk(VisualTreeHelper.GetChild(parent,i))) yield return child;
    }
}
