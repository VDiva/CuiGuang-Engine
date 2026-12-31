using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

internal sealed partial class StudioSettingsWindow
{
    sealed class ScriptEditorPicker : StackPanel
    {
        readonly ListBox choices = new();
        readonly TextBlock summary = Text("",Soft,12);
        public string Value { get; private set; }

        public ScriptEditorPicker(string? preferred)
        {
            Value = preferred ?? "";
            AutomationProperties.SetName(choices,"外部 IDE");
            choices.SelectionChanged += (_,_) =>
            {
                if (choices.SelectedItem is ListBoxItem { Tag: string path }) Value = path;
            };
            Children.Add(new Border
            {
                Background = B("#1B1D20"), BorderBrush = B(Divider), BorderThickness = new(1),
                CornerRadius = new(3), Child = choices
            });
            var refresh = Command("重新检测",() => Refresh(Value),width:84);
            var browse = Command("浏览…",Browse,width:76);
            browse.ToolTip = "选择其他脚本编辑器的 .exe 文件";
            Children.Add(Docked(null,Row(refresh.Margin(0,0,8),browse),summary).Margin(0,12,0,0));
            if (ScriptEditor.EnvironmentPath is { Length: > 0 } configured)
            {
                string message = ScriptEditor.IsExecutable(configured)
                    ? "本次启动优先使用 CUIGUANG_SCRIPT_EDITOR 指定的程序。"
                    : "CUIGUANG_SCRIPT_EDITOR 指定的程序无效，请修正或移除该环境变量后重启编辑器。";
                Children.Add(Note(message + "  " + configured,Warning).Margin(0,10,0,0));
            }
            // Opening other preferences should not probe installed apps or load their icons.
            IsVisibleChanged += (_,_) => { if (IsVisible && choices.Items.Count == 0) Refresh(Value); };
        }

        void Browse()
        {
            var picker = new OpenFileDialog
            {
                Title = "选择脚本编辑器", Filter = "应用程序 (*.exe)|*.exe", CheckFileExists = true
            };
            if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
            if (ScriptEditor.IsExecutable(picker.FileName)) Refresh(picker.FileName);
            else { summary.Text = "请选择有效的 .exe 文件。"; summary.Foreground = B(Warning); }
        }

        void Refresh(string selected)
        {
            choices.Items.Clear();
            var installed = ScriptEditor.Detect().ToArray();
            var automatic = installed.FirstOrDefault();
            Add("自动选择","",automatic == null ? "未检测到 IDE，脚本将用记事本打开。" : $"优先使用 {automatic.Name}");
            foreach (var editor in installed) Add(editor.Name,editor.Executable,editor.Executable);
            if (choices.SelectedIndex < 0)
            {
                bool exists = ScriptEditor.IsExecutable(selected);
                string label = exists ? "自定义" : "未找到，将自动选择";
                Add($"{Path.GetFileName(selected)}  ·  {label}",selected,selected,!exists);
            }
            summary.Text = automatic == null ? "可浏览并选择编辑器的 .exe 文件。" : $"检测到 {installed.Length} 个 IDE";
            summary.Foreground = B(Soft);

            void Add(string name, string path, string detail, bool missing = false)
            {
                var icon = path == "" ? Kit.Icon("sliders",Accent,22) :
                    missing ? Kit.Icon("info",Warning,22) : AppIcon(path);
                var item = new ListBoxItem
                {
                    Tag = path, ToolTip = detail, Padding = new(13,8,12,8),
                    Content = Docked(icon.Margin(0,0,12),null,
                        Below(Text(name,missing ? Warning : Fg,13,true),Text(detail,Soft,11.5).Margin(0,3,0,0)))
                };
                AutomationProperties.SetName(item,name);
                choices.Items.Add(item);
                if (path.Equals(selected,StringComparison.OrdinalIgnoreCase)) choices.SelectedItem = item;
            }
        }

        static FrameworkElement AppIcon(string path)
        {
            try
            {
                using var icon = System.Drawing.Icon.ExtractIcon(path,0,32);
                if (icon != null) return new Image
                {
                    Width = 22, Height = 22,
                    Source = Imaging.CreateBitmapSourceFromHIcon(icon.Handle,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions())
                };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                or System.Runtime.InteropServices.ExternalException) { }
            return Kit.Icon("console",Soft,22);
        }
    }
}
