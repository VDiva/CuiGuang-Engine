using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using CuiGuang.Core;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    Window ProjectDialog(string title, double width)
    {
        var dialog = new Window
        {
            Title = "淬光引擎  ·  " + title, Owner = this, Width = width, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            Background = B(Bg), Foreground = B(Fg), ShowInTaskbar = false, FontFamily = FontFamily, UseLayoutRounding = true
        };
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && Keyboard.FocusedElement is not ComboBox { IsDropDownOpen: true })
                dialog.DialogResult = false;
        };
        return dialog;
    }

    static Button PrimaryButton(string label, Action action, double width = 94)
    {
        var b = Btn(label, "", action, width);
        b.Foreground = B("#231B16"); b.Background = B(Accent); b.Height = 30;
        b.FontWeight = FontWeights.SemiBold;
        return b;
    }

    string? ProjectNamePrompt(string title, string value, string suffix = "")
    {
        var dialog = ProjectDialog(title, 384);
        var input = new TextBox { Text = value, Height = 30 };
        var note = Text("", Accent, 11);
        var ok = PrimaryButton("确认", () =>
        {
            try { ProjectDatabase.ValidName(input.Text); dialog.DialogResult = true; }
            catch (ArgumentException ex) { note.Text = ex.Message; }
        });
        ok.IsDefault = true;
        var root = new StackPanel().Margin(20, 18);
        root.Children.Add(Text(title, Fg, 15, true).Margin(0, 0, 0, 12));
        root.Children.Add(Docked(null, Text(suffix, Soft).Margin(6), input));
        root.Children.Add(note.Margin(0, 4));
        var actions = Row(Btn("取消", "", () => dialog.DialogResult = false, 64).Margin(6), ok);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        root.Children.Add(actions);
        dialog.Content = root;
        dialog.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        return dialog.ShowDialog() == true ? input.Text.Trim() : null;
    }

    void ProjectHub(bool creating = false)
    {
        var hub = ProjectDialog("项目管理器", 730);
        hub.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/CuiGuang.Editor;component/Settings/Controls.xaml", UriKind.Relative)
        });
        var shell = new StackPanel().Margin(24, 21);
        var open = Btn(Caption("folder", "打开已有项目"), "选择 .cgproject 文件", () =>
        {
            hub.DialogResult = false;
            ChooseProject();
        });
        shell.Children.Add(Docked(Caption("cube", "淬光引擎    /    项目管理", Accent), open, new Grid()));
        var recent = new StackPanel();
        var title = Text("最近使用", Fg, 16, true).Margin(0, 17, 0, 10);
        var left = new StackPanel { Width = 320 };
        left.Children.Add(title); left.Children.Add(Scroll(recent));
        ((ScrollViewer)left.Children[1]).Height = 272;
        void ListRecent()
        {
            recent.Children.Clear();
            foreach (var path in recentProjects.Take(12).ToArray())
            {
                string label = Path.GetFileNameWithoutExtension(path);
                var text = new StackPanel();
                text.Children.Add(Text(label, Fg, 13, true));
                text.Children.Add(Text(Path.GetDirectoryName(path) ?? "", Muted, 11).Margin(0, 3, 0, 0));
                var tile = Btn(text, path, () =>
                {
                    hub.DialogResult = false;
                    ProjectAction(() => SwitchProject(path));
                });
                tile.Height = 53;
                tile.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                var forget = Tool("close", "从最近列表移除，保留磁盘文件", () =>
                {
                    recentProjects.Remove(path); SaveRecent(); ListRecent();
                }, 26);
                recent.Children.Add(Box(Docked(null, forget, tile), "#2B2F35", corner: 4).Margin(0, 0, 6, 4));
            }
            if (recent.Children.Count == 0)
            {
                recent.Children.Add(Text("还没有打开过项目", Soft, 13).Margin(14, 20, 0, 4));
                recent.Children.Add(Text("选择已有项目或在右侧创建。", Muted, 12).Margin(14));
            }
        }
        ListRecent();
        var form = new StackPanel();
        form.Children.Add(Text("创建项目", Fg, 16, true).Margin(0, 17, 0, 10));
        var name = new TextBox { Text = "New Project", Height = 30 };
        var folder = new TextBox
        {
            Text = project != null ? Path.GetDirectoryName(project.Root)! : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Height = 30
        };
        form.Children.Add(Text("项目名称", Soft, 12).Margin(0, 0, 0, 4)); form.Children.Add(name);
        form.Children.Add(Text("父目录", Soft, 12).Margin(0, 13, 0, 4));
        form.Children.Add(Docked(null, Tool("folder", "选择父目录", () =>
        {
            var dlg = new OpenFolderDialog { Title = "选择项目的父目录" };
            if (Directory.Exists(folder.Text)) dlg.InitialDirectory = folder.Text;
            if (dlg.ShowDialog(hub) == true) folder.Text = dlg.FolderName;
        }), folder));
        form.Children.Add(Text("起始场景", Soft, 12).Margin(0, 13, 0, 4));
        bool garden = false;
        Button blank = null!, gardenChoice = null!;
        void SetTemplate(bool sample)
        {
            garden = sample; Highlight(blank, !sample); Highlight(gardenChoice, sample);
            blank.Content = Caption("grid", "空白 3D", !sample ? Accent : Fg);
            gardenChoice.Content = Caption("scene", "云霞渡", sample ? Accent : Fg);
        }
        blank = Btn("", "主摄像机、平行光和地面", () => SetTemplate(false), 120);
        gardenChoice = Btn("", "使用示例庭院作为起点", () => SetTemplate(true), 120);
        blank.Height = gardenChoice.Height = 36;
        SetTemplate(false);
        form.Children.Add(Row(blank, gardenChoice.Margin(6)));
        var pipeline = ProjectRendering.PresetPicker(RenderPipelinePreset.BuiltIn);
        AutomationProperties.SetName(pipeline, "渲染管线");
        form.Children.Add(Text("渲染管线", Soft, 12).Margin(0, 13, 0, 4));
        form.Children.Add(pipeline);
        var tip = Text("", Muted, 11);
        void PathTip() => tip.Text = "将创建    " + Path.Combine(folder.Text, name.Text.Trim());
        name.TextChanged += (_, _) => PathTip(); folder.TextChanged += (_, _) => PathTip();
        PathTip();
        form.Children.Add(tip.Margin(0, 10));
        string? path = null;
        var create = PrimaryButton("创建项目", () =>
        {
            try
            {
                if (!Directory.Exists(folder.Text)) throw new IOException("请选择存在的父目录。");
                path = Path.Combine(folder.Text, ProjectDatabase.ValidName(name.Text));
                if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
                    throw new IOException("目录已有内容，请使用新的项目名称。");
                hub.DialogResult = true;
            }
            catch (Exception ex) { tip.Foreground = B(Accent); tip.Text = ex.Message; }
        }, 106);
        create.IsDefault = creating;
        create.HorizontalAlignment = HorizontalAlignment.Right;
        form.Children.Add(create);
        shell.Children.Add(Docked(left, null, form.Margin(26, 0, 0)));
        hub.Content = shell;
        if (creating) hub.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        if (hub.ShowDialog() == true && path != null)
            ProjectAction(() => SwitchProject(path, true, garden, (RenderPipelinePreset)pipeline.SelectedIndex));
    }
}
