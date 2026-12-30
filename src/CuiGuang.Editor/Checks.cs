using System.IO;
using System.Windows;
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
            var dir = Path.GetFullPath("work/check"); Directory.CreateDirectory(dir);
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
            Attach(new RotateComponent()); Attach(new BobComponent());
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
            WritePng(frameBitmap!, Path.Combine(dir, "garden.png"));
            Expand();
            await CheckWorkspace(Capture);
            info += "\nHierarchy, undo, preview, context menus, dock, split, zoom, float and layout round trip passed.";
            ShowPane(Pane.Console); ShowPane(Pane.Project); Browse(3);
            Width = 1190; Height = 740;
            await Task.Delay(320); Capture("compact");
            File.WriteAllText(Path.Combine(dir, "report.txt"), info + "\nAll checks passed.");
            Application.Current.Shutdown(0);
        }
        catch (Exception ex) { Report(ex); }
    }
}
