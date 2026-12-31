using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using CuiGuang.Core;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

internal sealed partial class StudioSettingsWindow
{
    // Import a snapshot. No absolute path or dependency on the machine's PlayKit settings is saved.
    void ImportOptions(string extension, Action<JsonElement> apply)
    {
        var dialog = new OpenFileDialog
        {
            InitialDirectory = Path.Combine(root!, "Assets"),
            Filter = $"淬光设置 (*.{extension})|*.{extension}"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            using var file = File.OpenRead(dialog.FileName);
            if (file.Length > 1024 * 1024) throw new InvalidDataException("配置文件太大，请选择 1 MiB 以内的资源。");
            using var document = JsonDocument.Parse(file);
            apply(document.RootElement);
            Status("已导入当前配置。点击「保存」后生效。", Success);
        }
        catch (Exception error) { Status("导入失败。" + error.Message, Warning); }
    }

    sealed record ActionRow(TextBox Name, TextBox Keys, TextBox Touch);

    Func<InputProfile> InputOptionsView(StackPanel view, InputProfile profile)
    {
        var stick = Toggle(profile.VirtualStick, "使用触屏摇杆，取消勾选后使用方向按钮");
        AutomationProperties.SetName(stick, "虚拟摇杆");
        view.Children.Add(stick);
        var entries = new StackPanel();
        var items = new List<ActionRow>();
        var defaults = InputProfile.Defaults().ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
        InputAction[] Read() => items.Select(row =>
            new InputAction(row.Name.Text.Trim(), row.Keys.Text.Trim(), row.Touch.Text.Trim())).ToArray();
        static Grid Columns(FrameworkElement name, FrameworkElement keys, FrameworkElement touch, FrameworkElement menu)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            foreach (var width in new[] { 114, 0, 81, 53 })
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = width == 0 ? new GridLength(1,GridUnitType.Star) : new GridLength(width) });
            foreach (var cell in new[] { name, keys, touch, menu })
            {
                Grid.SetColumn(cell,row.Children.Count);
                row.Children.Add(cell.Margin(0,0,5,0));
            }
            return row;
        }
        void Add(InputAction action)
        {
            var item = new ActionRow(Input(action.Name), Input(action.Keys), Input(action.Touch));
            bool builtIn = defaults.TryGetValue(action.Name, out var original);
            item.Name.IsReadOnly = builtIn;
            item.Name.MaxLength = 64;
            item.Keys.MaxLength = 512;
            item.Touch.MaxLength = 8;
            AutomationProperties.SetName(item.Name, "动作名 " + action.Name);
            AutomationProperties.SetName(item.Keys, "按键 " + action.Name);
            AutomationProperties.SetName(item.Touch, "触屏文字 " + action.Name);
            Grid row = null!;
            var menu = Command(builtIn ? "重置" : "移除", () =>
            {
                if (original != null)
                {
                    item.Keys.Text = original.Keys;
                    item.Touch.Text = original.Touch;
                }
                else
                {
                    items.Remove(item);
                    entries.Children.Remove(row);
                }
            }, width: 46);
            row = Columns(item.Name, item.Keys, item.Touch, menu);
            items.Add(item);
            entries.Children.Add(row);
        }
        foreach (var action in profile.Resolve()) Add(action);
        void Import(JsonElement data)
        {
            var scheme = data.GetProperty("Schemes")[data.GetProperty("Scheme").GetInt32()];
            var draft = Read().ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var pair in scheme.EnumerateObject())
            {
                var action = pair.Name switch
                {
                    "W" => "MoveForward", "S" => "MoveBack", "A" => "MoveLeft", "D" => "MoveRight",
                    "Space" => "Jump", _ => pair.Name
                };
                var keys = pair.Value.GetString() ?? throw new InvalidDataException("按键值不能为空。");
                if (action == "Jump") keys += ",JoystickButton0";
                draft[action] = new(action, keys, draft.GetValueOrDefault(action)?.Touch ?? "");
            }
            var incoming = new InputProfile { Actions = draft.Values.ToArray() }.Resolve();
            items.Clear();
            entries.Children.Clear();
            foreach (var action in incoming) Add(action);
        }
        view.Children.Add(Note("用逗号分隔可替代的按键。例  E,JoystickButton2  或  LeftShift+F。按住与双击可写 hold:E、double:E。留空触屏文字可隐藏按钮。",Muted).Margin(0,4,0,8));
        view.Children.Add(Columns(Text("动作名", Soft), Text("按键 · KeyCode", Soft), Text("触屏文字", Soft), new Border()));
        view.Children.Add(entries);
        var add = Command("＋ 添加动作", () =>
        {
            Add(new InputAction("",""));
            items[^1].Name.Focus();
            items[^1].Name.BringIntoView();
        }, width: 114);
        view.Children.Add(Row(add, Command("导入 .cginput", () => ImportOptions("cginput", Import), width: 128).Margin(8,0,0)).Margin(0,10,0,0));
        return () =>
        {
            var rows = Read();
            if (rows.Select(row => row.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != rows.Length)
                throw new InvalidDataException("动作名重复，请检查输入映射。");
            return new InputProfile
            {
                VirtualStick = stick.IsChecked == true,
                Actions = rows.Where(a => !defaults.TryGetValue(a.Name, out var original) || a != original).ToArray()
            };
        };
    }

    Func<AudioMix> MixerOptionsView(StackPanel view, AudioMix mix)
    {
        TextBox Volume(string label, float level)
        {
            var slider = new Slider { Minimum = 0, Maximum = 1, Value = level, SmallChange = .01,
                LargeChange = .1, VerticalAlignment = VerticalAlignment.Center };
            var box = Input(level);
            box.Width = 72;
            AutomationProperties.SetName(slider, label + "滑块");
            AutomationProperties.SetName(box, label);
            bool changing = false;
            slider.ValueChanged += (_,_) =>
            {
                if (changing) return;
                box.Text = Math.Round(slider.Value, 3).ToString();
            };
            box.TextChanged += (_,_) =>
            {
                if (!float.TryParse(box.Text, out float v) || v is not (>= 0 and <= 1)) return;
                changing = true;
                slider.Value = v;
                changing = false;
            };
            var title = Text(label);
            title.Width = 100;
            view.Children.Add(Docked(title, box, slider.Margin(0,0,16,0)).Margin(0,6,0,6));
            return box;
        }
        var master = Volume("主音量",mix.Master);
        var music = Volume("音乐",mix.Music);
        var effects = Volume("音效",mix.Effects);
        var voice = Volume("语音",mix.Voice);
        view.Children.Add(Note("音量从 0 到 1。音频源默认使用 Sfx，可在组件的「混音分组」改为 Music 或 Voice。").Margin(0,10,0,8));
        view.Children.Add(Command("导入 .cgaudio 音量", () => ImportOptions("cgaudio", data =>
        {
            var imported = new AudioMix(data.GetProperty("Master").GetSingle(), data.GetProperty("Music").GetSingle(),
                data.GetProperty("Effects").GetSingle(),data.GetProperty("Voice").GetSingle());
            imported.Validate();
            master.Text = imported.Master.ToString();
            music.Text = imported.Music.ToString();
            effects.Text = imported.Effects.ToString();
            voice.Text = imported.Voice.ToString();
        }),width: 164));
        return () => new AudioMix(Number(master, "主音量"),Number(music, "音乐"),Number(effects, "音效"),Number(voice, "语音"));
    }
}
