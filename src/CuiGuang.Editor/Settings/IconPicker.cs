using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

internal sealed partial class StudioSettingsWindow
{
    internal sealed class IconPicker : DockPanel
    {
        readonly StudioSettingsWindow owner;
        readonly string root;
        readonly Border preview = Box(Kit.Icon("game",Muted,28),Dark,68,5);
        readonly TextBlock path = Text("");
        readonly Button clear;
        byte[]? pending;
        public string Value { get; private set; } = "";

        public IconPicker(StudioSettingsWindow owner, string root, string initial)
        {
            this.owner = owner;
            this.root = root;
            preview.Width = 68;
            preview.Padding = new(4);
            preview.BorderThickness = new(1);
            preview.BorderBrush = B(Divider);
            AutomationProperties.SetName(preview,"图标预览");
            Children.Add(preview.Margin(0,0,14));
            var browse = Command("选择图片…",Browse,width:94);
            clear = Command("清除",() => Set("",null),width:64);
            AutomationProperties.SetName(clear,"清除游戏图标");
            Children.Add(new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children = { path.Margin(0,0,0,8), Row(browse,clear.Margin(8,0,0,0)) }
            });
            AllowDrop = true;
            Drop += (_,e) =>
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length:1 } files) SelectFile(files[0]);
            };
            try { Set(initial,ProjectIcon.Png(root,initial,128)); }
            catch (Exception ex)
            {
                Set(initial,null);
                path.Text = "图标不可用  ·  " + initial;
                path.Foreground = B(Warning);
                path.ToolTip = ex.Message;
            }
        }

        internal static BitmapImage Bitmap(byte[] png)
        {
            using var stream = new MemoryStream(png);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }

        void Set(string relative, byte[]? png, byte[]? imported = null)
        {
            preview.Child = png == null ? Kit.Icon("game",Muted,28) : new Image { Source = Bitmap(png) };
            pending = imported;
            Value = relative;
            clear.IsEnabled = relative.Length > 0;
            path.Foreground = B(imported == null ? Soft : Accent);
            path.Text = relative == "" ? "默认图标   ·   可拖入图片" : (imported == null ? "" : "保存时导入  ·  ") + relative;
            path.ToolTip = path.Text;
        }

        void Browse()
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择游戏图标", InitialDirectory = Path.Combine(root,"Assets"),
                Filter = "游戏图标|*.png;*.jpg;*.jpeg;*.ico", CheckFileExists = true
            };
            if (dialog.ShowDialog(owner) == true) SelectFile(dialog.FileName);
        }

        internal void SelectFile(string file)
        {
            try
            {
                string relative = Path.GetRelativePath(root,file).Replace('\\','/');
                if (relative.StartsWith("Assets/",StringComparison.OrdinalIgnoreCase))
                {
                    relative = "Assets/" + relative[7..];
                    Set(relative,ProjectIcon.Png(root,relative,128));
                }
                else
                {
                    // Keep the selected bytes in memory until Save. Cancel never changes Assets.
                    var name = ProjectDatabase.ValidName(Path.GetFileName(file));
                    relative = "Assets/Icons/" + name;
                    if (!ProjectIcon.ValidPath(relative)) throw new InvalidDataException("请选择 PNG、JPG 或 ICO 图片。");
                    using var input = File.OpenRead(file);
                    byte[] source = ProjectIcon.Read(input);
                    byte[] png = ProjectIcon.Render(source,128);
                    for (int n = 2; Path.Exists(ProjectDatabase.Inside(root,Path.Combine(root,relative))); n++)
                        relative = $"Assets/Icons/{Path.GetFileNameWithoutExtension(name)}-{n}{Path.GetExtension(name)}";
                    Set(relative,png,source);
                }
                owner.Status("保存到 ProjectSettings/Player.json");
            }
            catch (Exception ex) { owner.Status(ex.Message,Warning); }
        }

        public void Save(ProjectSettings settings)
        {
            if (pending == null) { settings.Save(root); return; }
            string file = ProjectDatabase.Inside(root,Path.Combine(root,Value));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            bool created = false;
            try
            {
                using (var output = new FileStream(file,FileMode.CreateNew,FileAccess.Write))
                {
                    created = true;
                    output.Write(pending);
                }
                settings.Save(root);
            }
            catch
            {
                if (created) File.Delete(file);
                throw;
            }
        }
    }
}
