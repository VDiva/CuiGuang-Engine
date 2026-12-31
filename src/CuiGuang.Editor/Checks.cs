using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CuiGuang.Core;

namespace CuiGuang.Editor;

partial class Studio
{
    // --check exercises the live WPF control tree, renderer, and edit/play state without input.
    async void SelfCheck()
    {
        try
        {
            if (args.Contains("--edit-asset"))
            {
                var item = project?.At(args[Array.IndexOf(args,"--edit-asset") + 1]);
                if (item != null && MediaPreview.Supports(item.Path))
                {
                    bool InInspector() => activePage == null && inspectorScroll.Content is MediaPreview
                        { IsVisible: true, Tag: ProjectAsset asset } && asset == item;
                    if (!InInspector()) throw new InvalidOperationException("未在检查器中打开媒体。");
                    BrowseFolder(Path.GetDirectoryName(item.Path)!);
                    var tile = tiles.Children.OfType<Button>().Single(b => b.Tag is ProjectAsset entry && entry == item);
                    tile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    UpdateLayout();
                    if (!InInspector()) throw new InvalidOperationException("单击资源未显示媒体预览。");
                    var control = inspectorScroll.Content;
                    OpenProjectItem(item);
                    if (inspectorScroll.Content != control) throw new InvalidOperationException("重复打开重置了媒体预览。");
                    Select(selected);
                    if (inspectorScroll.Content != inspector) throw new InvalidOperationException("选择对象未退出媒体预览。");
                    Application.Current.Shutdown(0);
                    return;
                }
                bool opened = item?.Extension == ".cgs" ? activePage == null && filePath == item.Path
                    : item != null && activePage?.Asset?.Id == item.Id && activePage.Frame.IsVisible;
                if (!opened)
                    throw new InvalidOperationException("指定的项目资源标签未激活。");
                Application.Current.Shutdown(0);
                return;
            }
            var dir = Path.GetFullPath("work/check"); Directory.CreateDirectory(dir);
            int conversion = Array.IndexOf(args, "--check-conversion");
            if (conversion >= 0)
            {
                await CheckConversion(args[conversion+1], dir);
                Application.Current.Shutdown(0);
                return;
            }
            if (args.Contains("--sample-assets"))
            {
                CreateResourceSample(dir);
                Application.Current.Shutdown(0);
                return;
            }
            if (args.Contains("--check-sample"))
            {
                await CheckAssetSample(dir);
                Application.Current.Shutdown(0);
                return;
            }
            if (args.Contains("--documents"))
            {
                await CheckDocuments(dir);
                Application.Current.Shutdown(0);
                return;
            }
            if (args.Contains("--extensions"))
            {
                await CheckExtensions(dir);
                Application.Current.Shutdown(0);
                return;
            }
            if (args.Contains("--motion"))
            {
                await CheckMotion(dir);
                Application.Current.Shutdown(0);
                return;
            }
            void Capture(string path)
            {
                UpdateLayout();
                var bitmap = new RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(this);
                WritePng(bitmap, Path.Combine(dir, path + ".png"));
            }
            void Verify(bool ok, string test)
            {
                if (!ok) throw new InvalidOperationException(test);
            }
            await Task.Delay(1300);
            Capture("editor");
            Verify(frameBitmap != null, "No frames drawn");
            WritePng(frameBitmap!, Path.Combine(dir, "viewport.png"));
            string info = renderer.DeviceName + " · " + stats.Text;
            int n = scene.Objects.Count;
            var first = selected;
            ShowObject(selected); Verify(!selected.Enabled, "Hide");
            History(false); Verify(selected.Enabled, "Undo hide");
            History(true); Verify(!selected.Enabled, "Redo hide");
            History(false);
            CreateShape("球体"); Verify(scene.Objects.Count == n + 1, "Create");
            Duplicate(); DeleteSelected(); History(false); Verify(scene.Objects.Count == n + 2, "Undo delete");
            History(false); History(false);
            Verify(scene.Objects.Count == n, "Undo create");
            var choices = ComponentEntries(selected).ToArray();
            var rotate = choices.Single(entry => entry.Matches("旋转"));
            Verify(rotate.Matches("oTaTe") && rotate.Matches(nameof(RotateComponent)) &&
                !rotate.Matches("co"), "Component name search");
            rotate.Run(); Attach(new BobComponent());
            float angle = selected.Rotation.Y, height = selected.Position.Y;
            TogglePlay(); Verify(gameView && playing, "Enter preview");
            Advance(.125f);
            Verify(selected.Rotation.Y != angle && selected.Position.Y != height, "Components do not animate");
            DeleteSelected();
            TogglePlay(); Verify(!gameView && !playing && scene.Objects.Count == n, "Restore after preview");
            Verify(selected.Rotation.Y == angle && selected.Position.Y == height, "Preview leaked transforms");
            string sample = Path.Combine(dir, "sample.cgs");
            SceneFile.Save(scene, sample);
            var loaded = SceneFile.Load(sample);
            Verify(loaded.Objects.Sum(o => o.Meshes.Sum(m => m.Indices.Length)) == scene.Objects.Sum(o => o.Meshes.Sum(m => m.Indices.Length)), "Geometry mismatch");
            Verify(loaded.Objects.Single(o => o.Name == first.Name).Components.Count == 2, "Saved behaviours");
            History(false); History(false);
            foreach (var o in scene.Objects) Select(o);
            Select(Light);
            ToggleGrid(); ToggleWire(); Expand();
            await Task.Delay(320); Capture("wire");
            ToggleWire(); ToggleGrid(); SetTool(0);
            var dpi = VisualTreeHelper.GetDpi(screen);
            Width = 1600 / dpi.DpiScaleX + 2; Height = 900 / dpi.DpiScaleY + 141;
            await Task.Delay(500);
            var begin = timer.Elapsed.TotalSeconds;
            int frames = 0;
            void FrameDone() { frames++; }
            OnFrame += FrameDone;
            await Task.Delay(2400);
            OnFrame -= FrameDone;
            info += $"\n{frames / (timer.Elapsed.TotalSeconds - begin):F1} FPS average at {frameBitmap!.PixelWidth} × {frameBitmap.PixelHeight}";
            info += $"\n{NativeEngine.Backend} / readback";
            WritePng(frameBitmap!, Path.Combine(dir, "garden.png"));
            Expand();
            await CheckWorkspace(Capture);
            CheckEditing();
            CheckLogicGraph();
            info += "\nHierarchy, undo, preview, context menus, dock, split, zoom, float and layout round trip passed.";
            ShowPane(Pane.Console); ShowPane(Pane.Project); Browse(3);
            Width = 1190; Height = 740;
            await Task.Delay(320); Capture("compact");
            info += await CheckGame(dir, Capture);
            File.WriteAllText(Path.Combine(dir, "report.txt"), info + "\nAll checks passed.");
            Application.Current.Shutdown(0);
        }
        catch (Exception ex) { Report(ex); }
    }
}
