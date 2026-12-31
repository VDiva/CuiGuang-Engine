using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using CuiGuang.Updates;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

internal sealed partial class StudioSettingsWindow
{
    // Only explicit projects can publish. The baseline is a per-build choice,
    // not a path to persist in the project or pass to the player.
    sealed class HotUpdateView
    {
        readonly string project;
        readonly CheckBox enabled;
        readonly Border card;
        readonly TextBox url, version, baseline = Input("");
        readonly Dictionary<TextBox,TextBlock> errors = new();
        readonly ComboBox mode = new()
        {
            ItemsSource = new[] { "全量发布（首包或完整更新）", "增量发布（仅变更文件）" }, SelectedIndex = 0
        };
        UpdateSettings settings;
        string? projectVersion;

        public HotUpdateView(StudioSettingsWindow owner, StackPanel panel, string project)
        {
            this.project = project;
            settings = UpdateSettings.Load(project);
            enabled = Toggle(settings.Enabled,"游戏启动时检查热更新");
            AutomationProperties.SetName(enabled,(string)enabled.Content);
            url = Input(settings.Url);
            version = Input(settings.Version);

            panel.Children.Add(Rule().Margin(0,12,0,7));
            panel.Children.Add(Docked(null,Text("构建或导出时保存，编辑器预览不检查更新",Muted,12),enabled));
            var fields = new StackPanel();
            card = Box(fields,Sidebar,corner:4).Margin(0,6,0,0);
            card.Padding = new(14,6,14,12);
            panel.Children.Add(card);

            FrameworkElement Field(string name, Control input, Button? button = null)
            {
                var label = Text(name);
                label.Width = 102;
                AutomationProperties.SetName(input,name);
                if (button != null) button.Margin = new(8,0,0,0);
                var row = Docked(label,button,input).Margin(0,8,0,0);
                var field = new StackPanel();
                field.Children.Add(row);
                if (input is TextBox box)
                {
                    var warning = Note("",Warning).Margin(102,4,0,0);
                    warning.Visibility = Visibility.Collapsed;
                    errors.Add(box,warning);
                    box.TextChanged += (_,_) => warning.Visibility = Visibility.Collapsed;
                    field.Children.Add(warning);
                }
                fields.Children.Add(field);
                return field;
            }

            Field("发布目录 URL",url);
            fields.Children.Add(Note("发布地址示例  https://cdn.example.com/game/\n本机测试可用  http://localhost:8080/",Muted).Margin(102,4,0,0));
            Field("显示版本号",version);
            fields.Children.Add(Note("更新按自动递增的发布序号排序，版本号仅供显示。",Muted).Margin(102,4,0,0));
            Field("发布方式",mode);
            var select = Command("选择…",() =>
            {
                var picker = new OpenFolderDialog { Title = "选择包含 latest.json 的上一版发布目录" };
                if (Directory.Exists(baseline.Text)) picker.InitialDirectory = baseline.Text;
                else if (Directory.Exists(Path.Combine(project,"Build"))) picker.InitialDirectory = Path.Combine(project,"Build");
                if (picker.ShowDialog(owner) == true) baseline.Text = picker.FolderName;
            },width:78);
            var source = Field("基线发布目录",baseline,select);
            var help = Note("",Soft).Margin(0,10,0,0);
            fields.Children.Add(help);
            fields.Children.Add(Note("签名密钥保存在本机当前 Windows 用户下。更换电脑或用户后，无法自动沿用原密钥。",Warning).Margin(0,4,0,0));

            void ShowMode()
            {
                source.Visibility = mode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
                help.Text = mode.SelectedIndex == 1
                    ? "选择含 latest.json 的上一版发布目录。先上传 files，保留已有文件，再上传 latest.json。"
                    : "构建会在游戏文件夹旁生成独立的签名发布目录。请先上传 files，再上传 latest.json。";
            }
            mode.SelectionChanged += (_,_) =>
            {
                ShowMode();
                card.BringIntoView();
            };
            ShowMode();
            card.Visibility = Enabled ? Visibility.Visible : Visibility.Collapsed;
            enabled.Checked += (_,_) =>
            {
                card.Visibility = Visibility.Visible;
                url.Focus();
                card.BringIntoView();
            };
            enabled.Unchecked += (_,_) => card.Visibility = Visibility.Collapsed;
        }

        public bool Enabled => enabled.IsChecked == true;

        public void RefreshVersion(string value)
        {
            if (version.Text == projectVersion) version.Text = value;
            projectVersion = value;
        }

        void ShowError(TextBox input, string message)
        {
            var warning = errors[input];
            warning.Text = message;
            warning.Visibility = Visibility.Visible;
            input.Focus();
            if (input == url) card.BringIntoView();
            else warning.BringIntoView();
        }

        public string? Validate(bool deltaOnly = false)
        {
            if (deltaOnly)
            {
                enabled.IsChecked = true;
                mode.SelectedIndex = 1;
            }
            if (!Enabled) return null;
            try { UpdateSettings.BaseUri(url.Text.Trim()); }
            catch (Exception e) { ShowError(url,e.Message); throw; }
            if (string.IsNullOrWhiteSpace(version.Text) || version.Text.Trim().Length > 64 || version.Text.Any(char.IsControl))
            {
                const string message = "请填写热更新显示版本号，限 64 个字符的单行文本。";
                ShowError(version,message);
                throw new InvalidDataException(message);
            }
            if (!deltaOnly && mode.SelectedIndex != 1) return null;
            string path = baseline.Text.Trim();
            if (!Path.IsPathFullyQualified(path) || !File.Exists(Path.Combine(path,"latest.json")))
            {
                const string message = "请选择包含 latest.json 的上一版发布目录。首次发布请先选择「全量发布」并点击「构建」。";
                ShowError(baseline,message);
                throw new InvalidDataException(message);
            }
            if (string.IsNullOrEmpty(settings.KeyId))
            {
                const string message = "此项目尚无签名密钥。首次发布请先选择「全量发布」并点击「构建」。";
                ShowError(baseline,message);
                throw new InvalidDataException(message);
            }
            return Path.GetFullPath(path);
        }

        public void Save()
        {
            if (!Enabled && !settings.Enabled) return;
            var next = Enabled
                ? settings with { Enabled = true, Url = url.Text.Trim(), Version = version.Text.Trim() }
                : settings with { Enabled = false };
            next.Save(project);
            // The first opt-in assigns a project signing identity.
            settings = UpdateSettings.Load(project);
        }
    }
}
