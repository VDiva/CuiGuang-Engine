using System.Globalization;
using System.IO;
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
            var item = new ListBoxItem { Content = Row(Kit.Icon(icon,Soft,16), Text(title).Margin(10,0,0)) };
            AutomationProperties.SetName(item,title);
            nav.Items.Add(item);
        }
        T Field<T>(string name, T input, string details = "") where T : FrameworkElement
        {
            var label = Text(name);
            label.Width = 148;
            var row = new StackPanel { Margin = new(0,6,0,6) };
            AutomationProperties.SetName(input,name);
            row.Children.Add(Docked(label,null,input));
            if (details.Length > 0) row.Children.Add(Note(details,Muted).Margin(148,4,0,0));
            string words = name + " " + details + " " + (input as CheckBox)?.Content;
            sections[^1].Fields.Add((words,row));
            sections[^1].View.Children.Add(row);
            return input;
        }

        Action EditProject(ProjectSettings settings)
        {
            SectionTitle("玩家设置","game","配置导出游戏的名称、版本和默认启动场景。");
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
            SectionTitle("分辨率与显示","panels","设置游戏的初始窗口。运行中可按 F11 切换全屏。");
            var width = Field("窗口宽度",Input(settings.Width),"580 – 7680");
            var height = Field("窗口高度",Input(settings.Height),"390 – 4320");
            var fullscreen = Field("启动模式",Toggle(settings.Fullscreen,"全屏启动"));
            var resize = Field("窗口大小",Toggle(settings.Resizable,"允许玩家调整窗口大小"));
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
            return () =>
            {
                int index = start.SelectedIndex;
                if (index < 0 || index > scenes.Length) throw new InvalidDataException("请重新选择默认启动场景。");
                var latest = settings with
                {
                    ProductName = product.Text.Trim(), CompanyName = company.Text.Trim(), Version = version.Text.Trim(),
                    StartScene = index == 0 ? "" : scenes[index-1],
                    Width = Integer(width,"窗口宽度"), Height = Integer(height,"窗口高度"),
                    Fullscreen = fullscreen.IsChecked == true, Resizable = resize.IsChecked == true,
                    RenderHeight = heights[render.SelectedIndex], FrameRate = rates[rate.SelectedIndex],
                    Shadows = shadows.IsChecked == true
                };
                latest.Save(root!);
            };
        }
        Action EditPreferences(EditorPreferences prefs)
        {
            SectionTitle("常规","sliders","在这台电脑上使用的所有项目都会共享这些首选项。");
            var automatic = Field("场景备份",Toggle(prefs.AutoBackup,"自动备份未保存的修改"));
            var interval = Field("备份间隔（秒）",Input(prefs.BackupSeconds),
                "30 – 3600 秒。最近 10 份备份保存在项目的 Library/Backups 目录。");
            var clear = Field("控制台",Toggle(prefs.ClearOnPlay,"进入运行模式时清空日志"));
            SectionTitle("场景视图","camera","调整场景相机和网格。这些设置不会改变游戏相机。");
            var grid = Field("网格",Toggle(prefs.Grid,"默认显示场景网格"));
            var sensitivity = Field("视角灵敏度",Input(prefs.LookSensitivity),"右键拖动时的转速倍数，范围为 0.1 – 4。");
            var invert = Field("视角方向",Toggle(prefs.InvertY,"反转垂直视角"));
            SectionTitle("网格与吸附","grid","设置变换工具的吸附增量。可通过工具栏临时切换吸附。");
            var snap = Field("变换吸附",Toggle(prefs.Snap,"默认启用吸附"));
            var move = Field("移动步长",Input(prefs.MoveStep));
            var rotate = Field("旋转步长（度）",Input(prefs.RotateStep));
            var scale = Field("缩放步长",Input(prefs.ScaleStep));
            return () =>
            {
                var latest = prefs with
                {
                    AutoBackup = automatic.IsChecked == true, BackupSeconds = Integer(interval,"备份间隔"),
                    ClearOnPlay = clear.IsChecked == true, Grid = grid.IsChecked == true,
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
            if (personal) save = EditPreferences(defaults ? new() : EditorPreferences.Load(out warning));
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
            nav.SelectedIndex = selected;
            if (defaults) Status("已恢复默认值。点击「保存」后生效。",Warning);
            else if (warning != null) Status(warning,Warning);
            else Status(personal ? "仅保存到本机" : "保存到 ProjectSettings/Player.json");
        }
        nav.SelectionChanged += (_,_) => { search.Clear(); Filter(); };
        // Clicking the already-selected category should also exit search.
        nav.PreviewMouseDown += (_,_) => search.Clear();
        search.TextChanged += (_,_) => Filter();
        Populate(false);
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

    static int Integer(TextBox box,string label) => int.TryParse(box.Text,out int n)
        ? n : throw new InvalidDataException(label + "需要填写整数。");
    static float Number(TextBox box,string label) =>
        (float.TryParse(box.Text,NumberStyles.Float,CultureInfo.CurrentCulture,out var n)
        || float.TryParse(box.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out n)) && float.IsFinite(n)
            ? n : throw new InvalidDataException(label + "需要填写有效的数字。");
}
