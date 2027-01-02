using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

internal sealed partial class StudioSettingsWindow
{
    sealed record Section(string Title, StackPanel View, List<(string Keywords, UIElement Row)> Fields);

    void CreateSettingsView()
    {
        bool personal = page == SettingsPage.Preferences;
        if (!personal && root == null)
        {
            body.Content = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                Children = { Caption("folder", "当前场景没有关联项目", Accent),
                    Note("请先从「文件」菜单新建项目，或打开已有的 .cgproject 文件。").Margin(0,12) }
            };
            actions.Children.Add(Command("关闭",Close,true));
            return;
        }

        var nav = new ListBox();
        var form = new StackPanel { Margin = new(24,19,24,19) };
        var scroll = Scroll(form);
        LayerEditor? layerEditor = null;
        int layersIndex = 0;
        void SizeLayerPanel()
        {
            if (layerEditor != null)
                layerEditor.Names.Height = layerEditor.Matrix.Height = Math.Max(232, scroll.ActualHeight - 126);
        }
        scroll.SizeChanged += (_,_) => SizeLayerPanel();
        var sections = new List<Section>();
        var empty = Note("没有匹配的设置。请试试其他关键词。");
        var heading = Text(personal ? "编辑器" : "项目", Muted, 12, true).Margin(16,18,10,10);
        var searchPanel = Search(search, "搜索设置   Ctrl+F", true);
        search.Clear();
        search.Width = double.NaN;
        AutomationProperties.SetName(search, "搜索设置");
        var side = Below(searchPanel.Margin(12,14,12,0),Below(heading,nav));
        body.Content = Split(side, scroll);

        void Filter()
        {
            string query = search.Text.Trim();
            bool found = false;
            for (int i = 0; i < sections.Count; i++)
            {
                var section = sections[i];
                bool group = query == "" ? nav.SelectedIndex == i : section.Title.Contains(query,StringComparison.OrdinalIgnoreCase);
                bool show = group;
                foreach (var (keywords,row) in section.Fields)
                {
                    bool match = group || query != "" && keywords.Contains(query,StringComparison.OrdinalIgnoreCase);
                    row.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
                    show |= match;
                }
                section.View.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                found |= show;
            }
            empty.Visibility = found ? Visibility.Collapsed : Visibility.Visible;
            scroll.ScrollToTop();
        }
        void SectionTitle(string title, string icon, string description)
        {
            var panel = new StackPanel { Margin = new(0,0,0,18) };
            panel.Children.Add(Text(title,Fg,18,true));
            panel.Children.Add(Note(description).Margin(0,6,0,15));
            panel.Children.Add(Rule().Margin(0,0,0,10));
            form.Children.Add(panel);
            sections.Add(new(title,panel,[]));
            var item = new ListBoxItem { Padding = new(12,7,12,7), Content = Row(Kit.Icon(icon,Soft,16), Text(title).Margin(10,0,0)) };
            AutomationProperties.SetName(item,title);
            nav.Items.Add(item);
        }
        T Field<T>(string name, T input, string details = "", string keywords = "") where T : FrameworkElement
        {
            var label = Text(name);
            label.Width = 148;
            var row = new StackPanel { Margin = new(0,6,0,6) };
            AutomationProperties.SetName(input,name);
            row.Children.Add(Docked(label,null,input));
            if (details.Length > 0) row.Children.Add(Note(details,Muted).Margin(148,4,0,0));
            string words = $"{name} {details} {keywords} {(input as CheckBox)?.Content} {(input as TextBlock)?.Text}";
            sections[^1].Fields.Add((words,row));
            sections[^1].View.Children.Add(row);
            return input;
        }

        Action EditProject(ProjectSettings settings)
        {
            SectionTitle("玩家设置","game","设置玩家看到的图标、名称和版本，以及游戏启动时加载的场景。");
            var icon = Field("游戏图标",new IconPicker(this,root!,settings.DefaultIcon),
                "支持 PNG、JPG 和 ICO。建议使用 1024 × 1024 的方形图片。","游戏头像 默认图标 Default Icon");
            var product = Field("产品名称",Input(settings.ProductName),"留空时，游戏窗口使用当前场景名称。");
            var company = Field("公司名称",Input(settings.CompanyName));
            var version = Field("版本号",Input(settings.Version));
            var scenes = ProjectSettings.Scenes(root);
            var choices = new List<string> { "当前打开的场景" };
            choices.AddRange(scenes);
            int selected = settings.StartScene == "" ? 0 :
                choices.FindIndex(x => x.Equals(settings.StartScene,StringComparison.OrdinalIgnoreCase));
            if (selected < 0)
            {
                selected = choices.Count;
                choices.Add("已移走  ·  " + settings.StartScene);
            }
            var start = Field("默认启动场景",new ComboBox { ItemsSource = choices, SelectedIndex = selected },
                "可在构建时临时更换。项目中的其他运行场景也会打包。");
            SectionTitle("发布与运行","cube","移动端使用应用标识和构建号。下方的运行选项适用于 Windows 游戏。");
            var identifier = Field("应用标识",Input(settings.ApplicationIdentifier),
                "例如 com.studio.game，作为 Android 包名和 iOS Bundle ID。留空沿用模板。");
            var number = Field("构建号",Input(settings.BuildNumber),"Android versionCode 和 iOS CFBundleVersion。发布新包时请递增。");
            var background = Field("后台运行",Toggle(settings.RunInBackground,"失去焦点时继续运行"),
                "最小化时单机游戏暂停。联机房间会保持连接。");
            var single = Field("单实例",Toggle(settings.ForceSingleInstance,"仅允许启动一个游戏实例"),
                "按应用标识区分游戏。标识留空时，按安装目录区分。");
            var log = Field("玩家日志",Toggle(settings.UsePlayerLog,"将游戏日志写入本机临时目录"),
                @"%TEMP%\CuiGuangPlayer-进程号.log");
            SectionTitle("分辨率与显示","panels","设置 Windows 游戏的初始窗口和全屏快捷键。");
            var width = Field("窗口宽度",Input(settings.Width),"580 – 7680");
            var height = Field("窗口高度",Input(settings.Height),"390 – 4320");
            var fullscreen = Field("启动模式",Toggle(settings.Fullscreen,"全屏启动"));
            var resize = Field("窗口大小",Toggle(settings.Resizable,"允许玩家调整窗口大小"));
            var switchMode = Field("切换全屏",Toggle(settings.AllowFullscreenSwitch,"允许按 F11 切换全屏和窗口模式"));
            SectionTitle("脚本编译","code","C# 脚本在编辑器中编译。目标平台决定脚本的运行方式。");
            Field("脚本后端",Note("Windows    .NET 10  ·  JIT\nWeb、Linux、Android、iOS    .NET WebAssembly",Fg),
                "项目脚本以 Scripts.dll 加载。当前不支持 Unity IL2CPP 和 Native AOT。","Scripting Backend");
            var development = Field("开发构建",Toggle(settings.DevelopmentBuild,"关闭脚本优化并内嵌调试符号"),
                "同时定义 DEBUG 和 DEVELOPMENT_BUILD。正式发布时建议关闭，调试信息可能包含本机路径。");
            var obfuscate = Field("代码混淆",Toggle(settings.ObfuscateScripts,"混淆正式构建和热更新中的 C# 脚本"),
                "重命名脚本内部成员，保留 JSON 字段名和场景脚本绑定。编辑器预览和开发构建会跳过混淆。","脚本混淆 Obfuscate Scripts");
            obfuscate.IsEnabled = !settings.DevelopmentBuild;
            development.Checked += (_,_) => obfuscate.IsEnabled = false;
            development.Unchecked += (_,_) => obfuscate.IsEnabled = true;
            var defines = Field("脚本宏定义",Input(settings.ScriptingDefineSymbols),
                "用英文分号分隔，例如 DEMO;LOCAL_SAVE。预览与导出共用这些 #if 条件。","Scripting Define Symbols 条件编译");
            var allowUnsafe = Field("不安全代码",Toggle(settings.AllowUnsafeCode,"允许在项目脚本中使用 unsafe"),
                "仅在需要指针等操作时开启。");
            SectionTitle("图形质量","sun","这些选项只影响导出的游戏，场景编辑器的预览保持不变。");
            int[] heights = [720,1080,1440,2160], rates = [0,30,60,120];
            var render = Field("最大渲染分辨率",new ComboBox
            {
                ItemsSource = new[] { "1280 × 720", "1920 × 1080", "2560 × 1440", "3840 × 2160" },
                SelectedIndex = Array.IndexOf(heights,settings.RenderHeight)
            },"按窗口比例缩放。软件渲染最高为 800 × 450。");
            var rate = Field("目标帧率",new ComboBox
            {
                ItemsSource = new[] { "跟随显示器刷新率", "30 FPS", "60 FPS", "120 FPS" },
                SelectedIndex = Array.IndexOf(rates,settings.FrameRate)
            });
            var shadows = Field("实时阴影",Toggle(settings.Shadows,"允许渲染场景中的阴影"));
            SectionTitle("渲染管线","camera","Windows 编辑器和播放器共用。切换预设会重置下方选项，之后可单独调整。");
            var pipeline = settings.RenderPipeline;
            var preset = Field("管线预设", ProjectRendering.PresetPicker(pipeline.Preset),
                "URP 侧重性能，HDRP 侧重画质，二次元采用分层着色与描边。");
            var path = Field("渲染路径",new ComboBox
            {
                ItemsSource = new[] { "前向渲染（Forward）", "延迟渲染（Deferred）" },
                SelectedIndex = (int)pipeline.Path
            },"前向渲染占用显存较少。延迟渲染可减少重复的光照计算。");
            var performance = Field("帧率与画质", new ComboBox
            {
                ItemsSource = new[] { "画质优先", "均衡", "性能优先", "高画质 · 目标 60 FPS" },
                SelectedIndex = (int)pipeline.PerformanceMode
            }, "高画质档采用单采样，建议搭配 100% 渲染比例和后处理。实际帧率取决于硬件和场景，帧率上限由「目标帧率」单独设置。均衡和性能档也使用单采样，性能档简化阴影与水面反射。高清导出使用画质优先。");
            float[] scales = new[] { 1f,.85f,.75f,2f/3f,.5f,pipeline.RenderScale }.Distinct().OrderDescending().ToArray();
            var scale = Field("渲染比例", new ComboBox
            {
                ItemsSource = scales.Select(f => $"{f*100:0.#}%").ToArray(),
                SelectedIndex = Array.IndexOf(scales,pipeline.RenderScale)
            }, "降低场景内部渲染分辨率，再放大到窗口尺寸。界面、像素精确相机与高清导出保持原分辨率。");
            int[] budgets = [0, 30, 60, 90, 120];
            var resolutionBudget = Field("动态分辨率", new ComboBox
            {
                ItemsSource = new[] { "关闭", "30 FPS", "60 FPS", "90 FPS", "120 FPS" },
                SelectedIndex = Array.IndexOf(budgets,pipeline.DynamicResolution?.TargetFps ?? 0)
            }, "Studio 游戏视图和 Windows 播放器根据 GPU 耗时自动调整三维渲染比例。此选项不改变帧率上限。");
            var adaptiveBudget = Field("帧预算调节",Toggle(pipeline.DynamicResolution?.AdaptiveBudget == true,
                "根据近期 GPU 耗时的第 90 百分位数预留余量，加入 80% 等中间档。关闭时沿用原调档策略。"));
            adaptiveBudget.IsEnabled = resolutionBudget.SelectedIndex > 0;
            float minimum = pipeline.DynamicResolution?.MinimumScale ?? Math.Min(.75f, pipeline.RenderScale);
            float[] minimums = scales.Append(minimum).Distinct().OrderDescending().ToArray();
            var lowerScale = Field("最低渲染比例", new ComboBox
            {
                ItemsSource = minimums.Select(f => $"{f*100:0.#}%").ToArray(),
                SelectedIndex = Array.IndexOf(minimums,minimum),
                IsEnabled = resolutionBudget.SelectedIndex > 0
            }, "以渲染比例为上限，GPU 负载恢复后逐档回升。");
            void UpdateMinimum()
            {
                lowerScale.IsEnabled = resolutionBudget.SelectedIndex > 0;
                adaptiveBudget.IsEnabled = lowerScale.IsEnabled;
                if (scale.SelectedIndex >= 0 && lowerScale.SelectedIndex >= 0 &&
                    minimums[lowerScale.SelectedIndex] > scales[scale.SelectedIndex])
                    lowerScale.SelectedIndex = Array.IndexOf(minimums, scales[scale.SelectedIndex]);
            }
            resolutionBudget.SelectionChanged += (_,_) => UpdateMinimum();
            scale.SelectionChanged += (_,_) => UpdateMinimum();
            var reflections = Field("水面反射",Toggle(pipeline.WaterReflections,"绘制水面上的场景倒影"));
            var weather = Field("天气效果",Toggle(pipeline.Weather,"启用场景中的雨雪等效果"));
            var post = Field("后处理",Toggle(pipeline.PostProcessing,"启用环境光遮蔽、泛光和景深等效果"));
            var tiles = Field("分块光照",Toggle(pipeline.LightTiles,"按屏幕分块筛选局部光源"));
            var filtering = Field("材质过滤", new ComboBox
            {
                ItemsSource = new[] { "三线性", "4× 各向异性", "8× 各向异性", "16× 各向异性" },
                SelectedIndex = (int)pipeline.Filtering
            }, "倾斜视角下保留更多纹理细节。不影响精灵和界面。");
            var cutouts = Field("平滑裁剪",Toggle(pipeline.SmoothCutouts,"在 4× MSAA 下平滑树叶、围栏等裁剪边缘"));
            var hdrFx = Field("HDR 粒子",Toggle(pipeline.HdrParticles,"世界粒子参与曝光、泛光和调色"));
            var temporalScale = Field("时序超分辨率",Toggle(pipeline.TemporalUpscale,"在 High60 缩放时用输出分辨率累积历史。需要 HDR 粒子和时域抗锯齿。"));
            var mapStreaming = Field("材质贴图分级上传",Toggle(pipeline.StreamMaterialMips,"先显示低精度贴图，再按物体屏幕尺寸分帧上传。高清静帧使用原图。"));
            var adaptiveShadows = Field("局部阴影自适应",Toggle(pipeline.AdaptiveLocalShadows,"远处小光源以较低分辨率更新阴影，靠近后恢复。"));
            var temporalReflections = Field("时序反射",Toggle(pipeline.TemporalReflections,"在 High60 时域抗锯齿下稳定湿润表面的屏幕空间反射。会增加显存和带宽开销。"));
            var contact = Field("接触阴影",Toggle(pipeline.ContactShadows,"对近处表面沿主光方向检查遮挡"));
            var adaptive = Field("自适应光照",Toggle(pipeline.AdaptiveShading,"延迟渲染 4× MSAA 时，同一表面共享光照，边缘保留逐采样光照"));
            var specular = Field("高光抗锯齿",Toggle(pipeline.SpecularAA,"减轻曲面、法线贴图和细小金属高光随镜头移动时的闪烁"));
            preset.SelectionChanged += (_,_) =>
            {
                if (preset.SelectedIndex < 0) return;
                pipeline = RenderPipelineAsset.ForPreset((RenderPipelinePreset)preset.SelectedIndex);
                path.SelectedIndex = (int)pipeline.Path;
                reflections.IsChecked = pipeline.WaterReflections;
                weather.IsChecked = pipeline.Weather;
                post.IsChecked = pipeline.PostProcessing;
                tiles.IsChecked = pipeline.LightTiles;
                filtering.SelectedIndex = (int)pipeline.Filtering;
                cutouts.IsChecked = pipeline.SmoothCutouts;
                hdrFx.IsChecked = pipeline.HdrParticles;
                temporalScale.IsChecked = pipeline.TemporalUpscale;
                mapStreaming.IsChecked = pipeline.StreamMaterialMips;
                adaptiveShadows.IsChecked = pipeline.AdaptiveLocalShadows;
                temporalReflections.IsChecked = pipeline.TemporalReflections;
                contact.IsChecked = pipeline.ContactShadows;
                adaptive.IsChecked = pipeline.AdaptiveShading;
                specular.IsChecked = pipeline.SpecularAA;
            };
            void ToolSection(string title,string glyph,string help,string keywords,FrameworkElement view)
            {
                SectionTitle(title,glyph,help);
                sections[^1].Fields.Add((keywords,view));
                sections[^1].View.Children.Add(view);
            }
            ToolSection("光照烘焙","sun","为 Windows 渲染器生成静态阴影和探针。物体、遮挡或光源变化后需重新烘焙。","反射探针 静态照明 阴影 Lightmap",LightingPanel());
            ToolSection("插件管理","cube","仅安装可信插件。安装、禁用和卸载立即生效，关闭设置后按 F6 重新编译。","扩展 依赖 模板 项目插件",PluginPanel());
            SectionTitle("物理模拟","sliders","项目运行预览和导出的游戏共用此配置，下一次运行时生效。");
            var bepu = Field("三维物理",Toggle(settings.UseBepu3D,"使用 BepuPhysics"),
                "支持刚体旋转、摩擦和连续碰撞检测。启用后，碰撞结果和旧回放可能发生变化。");
            layersIndex = sections.Count;
            void Navigate(int index)
            {
                search.Clear();
                nav.SelectedIndex = index;
            }
            var layers = layerEditor = new LayerEditor(settings.PhysicsLayers, usedLayers,
                () => Navigate(layersIndex), () => Navigate(layersIndex + 1));
            SizeLayerPanel();
            void LayerSection(string title, string icon, string description, string keywords, FrameworkElement view)
            {
                SectionTitle(title,icon,description);
                sections[^1].View.Margin = new(0);
                sections[^1].Fields.Add((keywords,view));
                sections[^1].View.Children.Add(view);
            }
            LayerSection("层管理","list","在空行输入名称即可添加层。按 Enter 继续添加，改名会保留物体的层编号和碰撞规则。",
                "物理层 层级 层名称 添加层 图层 Layers",layers.Names);
            LayerSection("碰撞矩阵","grid","每对层只显示一次。勾选允许碰撞和触发，对角线控制同层碰撞。2D 和 3D 共用，下次运行生效。",
                "物理层 层级碰撞矩阵 层碰撞矩阵 碰撞层 触发器 2D 3D Layer Collision Matrix",layers.Matrix);
            SectionTitle("输入映射","game","用 Input.GetButtonDown(动作名) 读取。游戏内保存过的个人改键优先于项目默认值。");
            var controlsPanel = new StackPanel();
            sections[^1].Fields.Add(("键盘 鼠标 手柄 触屏 摇杆 改键 KeyCode cginput",controlsPanel));
            sections[^1].View.Children.Add(controlsPanel);
            var controls = InputOptionsView(controlsPanel,settings.Input);
            SectionTitle("音频混音","sliders","预览和游戏共用音量设置，重新运行后生效。");
            var audioPanel = new StackPanel();
            sections[^1].Fields.Add(("主音量 音乐 音效 语音 分组 总线 cgaudio",audioPanel));
            sections[^1].View.Children.Add(audioPanel);
            var mixer = MixerOptionsView(audioPanel,settings.AudioMix);
            return () =>
            {
                int index = start.SelectedIndex;
                if (index < 0 || index > scenes.Length) throw new InvalidDataException("请重新选择默认启动场景。");
                var latest = settings with
                {
                    ProductName = product.Text.Trim(), CompanyName = company.Text.Trim(), Version = version.Text.Trim(),
                    Input = controls(), AudioMix = mixer(),
                    ApplicationIdentifier = identifier.Text.Trim(), BuildNumber = Integer(number,"构建号"),
                    DefaultIcon = icon.Value, ForceSingleInstance = single.IsChecked == true, UsePlayerLog = log.IsChecked == true,
                    RunInBackground = background.IsChecked == true, AllowFullscreenSwitch = switchMode.IsChecked == true,
                    DevelopmentBuild = development.IsChecked == true, AllowUnsafeCode = allowUnsafe.IsChecked == true,
                    ObfuscateScripts = obfuscate.IsChecked == true,
                    ScriptingDefineSymbols = defines.Text.Trim(),
                    StartScene = index == 0 ? "" : scenes[index-1],
                    Width = Integer(width,"窗口宽度"), Height = Integer(height,"窗口高度"),
                    Fullscreen = fullscreen.IsChecked == true, Resizable = resize.IsChecked == true,
                    RenderHeight = heights[render.SelectedIndex], FrameRate = rates[rate.SelectedIndex],
                    Shadows = shadows.IsChecked == true,
                    RenderPipeline = pipeline with
                    {
                        Path = (RenderPath)path.SelectedIndex, WaterReflections = reflections.IsChecked == true,
                        PerformanceMode = (RenderPerformance)performance.SelectedIndex,
                        RenderScale = scales[scale.SelectedIndex],
                        TemporalUpscale = temporalScale.IsChecked == true,
                        StreamMaterialMips = mapStreaming.IsChecked == true,
                        AdaptiveLocalShadows = adaptiveShadows.IsChecked == true,
                        TemporalReflections = temporalReflections.IsChecked == true,
                        DynamicResolution = resolutionBudget.SelectedIndex > 0
                            ? new(budgets[resolutionBudget.SelectedIndex],minimums[lowerScale.SelectedIndex])
                                { AdaptiveBudget = adaptiveBudget.IsChecked == true } : null,
                        Weather = weather.IsChecked == true, PostProcessing = post.IsChecked == true,
                        LightTiles = tiles.IsChecked == true,
                        Filtering = (MaterialFiltering)filtering.SelectedIndex, SmoothCutouts = cutouts.IsChecked == true,
                        HdrParticles = hdrFx.IsChecked == true, ContactShadows = contact.IsChecked == true,
                        AdaptiveShading = adaptive.IsChecked == true, SpecularAA = specular.IsChecked == true
                    },
                    UseBepu3D = bepu.IsChecked == true, PhysicsLayers = layers.Read()
                };
                latest.Validate();
                latest = latest with { ScriptingDefineSymbols = string.Join(';',latest.DefineSymbols()) };
                icon.Save(latest);
                if (GameCompiler.ScriptOptions.From(settings) != GameCompiler.ScriptOptions.From(latest))
                    ScriptIde.RefreshProject(root!);
            };
        }
        Action EditPreferences(EditorPreferences prefs)
        {
            SectionTitle("常规","sliders","在这台电脑上使用的所有项目都会共享这些首选项。");
            var automatic = Field("场景备份",Toggle(prefs.AutoBackup,"自动备份未保存的修改"));
            var interval = Field("备份间隔（秒）",Input(prefs.BackupSeconds),
                "30 – 3600 秒。最近 10 份备份保存在项目的 Library/Backups 目录。");
            var clear = Field("控制台",Toggle(prefs.ClearOnPlay,"进入运行模式时清空日志"));
            var preview = Field("模型预览",Toggle(prefs.SoftwareModelPreview,"使用软件渲染（WARP）"),
                "显卡驱动不稳定时可开启。重启 Studio 后生效，仅影响资源面板的模型和动画预览，可能增加 CPU 占用。");
            SectionTitle("脚本编辑器","code","双击 C# 脚本、打开工程或定位编译错误时，使用所选的 IDE。");
            var editors = new ScriptEditorPicker(prefs.ScriptEditor);
            sections[^1].Fields.Add(("外部工具 外部编辑器 IDE C# 脚本 代码 工程 VS Code VSCode Visual Studio Rider JetBrains Cursor VSCodium",editors));
            sections[^1].View.Children.Add(editors);
            SectionTitle("场景视图","camera","调整场景相机和网格。这些设置不会改变游戏相机。");
            var grid = Field("网格",Toggle(prefs.Grid,"默认显示场景网格"));
            var sensitivity = Field("视角灵敏度",Input(prefs.LookSensitivity),"右键拖动时的转速倍数，范围为 0.1 – 4。");
            var invert = Field("视角方向",Toggle(prefs.InvertY,"反转垂直视角"));
            SectionTitle("网格与吸附","grid","设置变换工具的吸附增量。可通过工具栏临时切换吸附。");
            var snap = Field("变换吸附",Toggle(prefs.Snap,"默认启用吸附"));
            var move = Field("移动步长",Input(prefs.MoveStep));
            var rotate = Field("旋转步长（度）",Input(prefs.RotateStep));
            var scale = Field("缩放步长",Input(prefs.ScaleStep));
            SectionTitle("外部 AI 与 MCP","console",
                "外部工具可以修改并保存场景和模型。启动游戏时会运行项目脚本，请仅连接可信客户端并打开可信项目。");
            bool blocked = EditorPreferences.McpDisabledByEnvironment;
            var access = Field("本机访问",Toggle(!blocked && prefs.McpEnabled,"允许本机同一用户通过 MCP 控制场景与模型工作台"),
                blocked ? "CUIGUANG_MCP=0 已禁用本次会话的 MCP。移除环境变量并重启 Studio 后才能开启。" :
                "关闭后所有窗口都会拒绝新请求。开启后，请在其他已运行的 Studio 窗口打开并关闭一次首选项。");
            access.IsEnabled = !blocked;
            void CopyConfig(string label, string title, string? config, string detail)
            {
                var copy = Field(label,Command(title,() =>
                {
                    if (config == null) return;
                    try
                    {
                        Clipboard.SetText(config);
                        Status($"已复制{label}配置。",Success);
                    }
                    catch (Exception e) { Status("无法复制配置。" + e.Message,Warning); }
                },width:152), config == null ? "请在 Rust Studio 的首选项中复制配置。" : detail);
                copy.IsEnabled = config != null;
                copy.HorizontalAlignment = HorizontalAlignment.Left;
                copy.ToolTip = config;
                AutomationProperties.SetName(copy,title);
            }
            CopyConfig("通用 JSON","复制 MCP 配置",McpClientConfig(false),
                "将 cuiguang 合并到客户端的 mcpServers 中，在 Studio 打开场景后即可连接。");
            CopyConfig("Codex","复制 Codex 配置",McpClientConfig(true),
                "将复制的 TOML 配置段添加到 Codex 的 config.toml。已有同名配置时请替换该段。");
            return () =>
            {
                var latest = prefs with
                {
                    ScriptEditor = editors.Value,
                    McpEnabled = blocked ? prefs.McpEnabled : access.IsChecked == true,
                    AutoBackup = automatic.IsChecked == true, BackupSeconds = Integer(interval,"备份间隔"),
                    ClearOnPlay = clear.IsChecked == true, Grid = grid.IsChecked == true,
                    SoftwareModelPreview = preview.IsChecked == true,
                    LookSensitivity = Number(sensitivity,"视角灵敏度"), InvertY = invert.IsChecked == true,
                    Snap = snap.IsChecked == true, MoveStep = Number(move,"移动步长"),
                    RotateStep = Number(rotate,"旋转步长"), ScaleStep = Number(scale,"缩放步长")
                };
                latest.Save();
            };
        }
        Action save = null!;
        void Populate(bool defaults)
        {
            int selected = Math.Max(0,nav.SelectedIndex);
            search.Clear();
            nav.Items.Clear();
            form.Children.Clear();
            sections.Clear();
            string? warning = null;
            if (personal)
            {
                var prefs = defaults ? new EditorPreferences() : EditorPreferences.Load(out warning);
                if (warning != null)
                {
                    prefs = prefs with { McpEnabled = false };
                    warning = "无法读取首选项，已停用 MCP，其余选项使用默认值。保存后将替换原文件。";
                }
                save = EditPreferences(prefs);
            }
            else
            {
                ProjectSettings settings = new();
                if (!defaults)
                {
                    try { settings = ProjectSettings.Load(root); }
                    catch (Exception e) when (e is InvalidDataException or IOException)
                    {
                        warning = "无法读取项目设置，保存后将替换原文件。" + e.Message;
                    }
                }
                save = EditProject(settings);
            }
            form.Children.Add(empty);
            nav.SelectedIndex = page == SettingsPage.Layers && !defaults ? layersIndex : selected;
            if (defaults) Status("已恢复默认值。点击「保存」后生效。",Warning);
            else if (warning != null) Status(warning,Warning);
            else Status(personal ? "仅保存到本机" : "保存到 ProjectSettings/Player.json");
        }
        nav.SelectionChanged += (_,_) => { search.Clear(); Filter(); };
        // Clicking the already-selected category should also exit search.
        nav.PreviewMouseDown += (_,_) => search.Clear();
        search.TextChanged += (_,_) => Filter();
        Populate(false);
        if (page == SettingsPage.Layers && layerEditor != null)
            layerEditor.Names.Loaded += (_,_) => layerEditor.FocusEmpty();
        actions.Children.Add(Command("恢复默认值",() =>
        {
            try { Populate(true); }
            catch (Exception e) { Status(e.Message, Warning); }
        },width:99).Margin(0,0,16));
        actions.Children.Add(Command("取消",Close).Margin(0,0,8));
        actions.Children.Add(Command("保存",() =>
        {
            try
            {
                save();
                ResultMessage = personal ? "已保存首选项。" : "已保存项目设置。";
                DialogResult = true;
            }
            catch (Exception e) { Status(e.Message, Warning); }
        },true));
    }

    static string? McpClientConfig(bool toml)
    {
        string Config(string command, params string[] args) => toml
            ? $"[mcp_servers.cuiguang]\ncommand = {JsonSerializer.Serialize(command)}\nargs = {JsonSerializer.Serialize(args)}\n"
            : JsonSerializer.Serialize(new { mcpServers = new { cuiguang = new { command, args } } },
                new JsonSerializerOptions { WriteIndented = true });

        // Keep the launcher path stable across single-file updates and extraction directories.
        var launcher = Environment.GetEnvironmentVariable("CUIGUANG_LAUNCHER_PATH");
        if (launcher != null && Path.IsPathFullyQualified(launcher) &&
            Path.GetExtension(launcher).Equals(".exe",StringComparison.OrdinalIgnoreCase) && File.Exists(launcher))
            return Config(launcher,"--mcp");

        // StudioBridge links this dialog into its own assembly. The standalone WPF
        // editor can use the sibling bridge in a distribution, never its own exe.
        string folder = typeof(StudioSettingsWindow).Assembly.GetName().Name == "CuiGuang.StudioBridge"
            ? AppContext.BaseDirectory : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","bridge"));
        var bridge = Path.Combine(folder,"CuiGuang.StudioBridge.exe");
        if (File.Exists(bridge)) return Config(bridge,"--mcp");
        var dll = Path.ChangeExtension(bridge,".dll");
        return File.Exists(dll) ? Config("dotnet",dll,"--mcp") : null;
    }

    static int Integer(TextBox box,string label) => int.TryParse(box.Text,out int n)
        ? n : throw new InvalidDataException(label + "需要填写整数。");
    static float Number(TextBox box,string label) =>
        (float.TryParse(box.Text,NumberStyles.Float,CultureInfo.CurrentCulture,out var n)
        || float.TryParse(box.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out n)) && float.IsFinite(n)
            ? n : throw new InvalidDataException(label + "需要填写有效的数字。");
}
