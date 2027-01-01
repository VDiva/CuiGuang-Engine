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
            if (args is ["--check", "--asset-host"])
            {
                await CheckAssetHost();
                Application.Current.Shutdown(0);
                return;
            }
            if (args is ["--check", "--material-startup"])
            {
                await CheckMaterialStartup();
                Application.Current.Shutdown(0);
                return;
            }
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
                if (item?.Extension is ".cgmat" or ".cgmi")
                {
                    if (loadedScene != null || sceneRenderer != null || tiles.Children.Count != 0)
                        throw new InvalidOperationException("打开材质不应预加载场景、视口或内容浏览器。");
                    var firstPage = activePage;
                    UseResource(item);
                    if (activePage != firstPage || documents.Count != 1)
                        throw new InvalidOperationException("重复打开材质创建了额外的标签。");
                }
                Application.Current.Shutdown(0);
                return;
            }
            var dir = Path.GetFullPath("work/check"); Directory.CreateDirectory(dir);
            if (args.Contains("--asset-fields"))
            {
                CheckAssetFields(dir);
                Application.Current.Shutdown(0);
                return;
            }
            if (args.Contains("--still"))
            {
                var dialog = CreateStillDialog();
                var form = (FrameworkElement)dialog.Content;
                form.Measure(new Size(dialog.Width, double.PositiveInfinity));
                form.Arrange(new Rect(0,0,dialog.Width,form.DesiredSize.Height));
                form.UpdateLayout();
                var bitmap = new RenderTargetBitmap((int)dialog.Width,(int)Math.Ceiling(form.ActualHeight),
                    96,96,PixelFormats.Pbgra32);
                bitmap.Render(form);
                WritePng(bitmap,Path.Combine(dir,"still-dialog.png"));
                dialog.Close();
                var snapshot = new RenderSnapshot();
                snapshot.Capture(scene);
                var lens = new FlyCamera();
                lens.Match(MainCamera,640,360);
                var frame = new RenderFrame(640,360,lens.View,lens.Projection(16f/9),lens.Position,
                    World.Sun(Light),scene.SunIntensity,0,scene.Shadows,false,false,null)
                    { Pipeline=renderPipeline, AssetRoot=ProjectRoot };
                string output = Path.Combine(dir,"still.png");
                await SaveStillAsync(snapshot,frame,4,args.Contains("--warp"),output,null,default);
                using var stream = File.OpenRead(output);
                var png = new PngBitmapDecoder(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
                if (png.Frames[0] is not { PixelWidth:640, PixelHeight:360 })
                    throw new InvalidDataException("渲染图尺寸错误。");
                Application.Current.Shutdown(0);
                return;
            }
            if (args.Contains("--art-sync"))
            {
                CheckArtSync(dir);
                Application.Current.Shutdown(0);
                return;
            }
            if (args.Contains("--art"))
            {
                CheckArt(dir);
                await CheckArtPanels(dir);
                Application.Current.Shutdown(0);
                return;
            }
            if (args.Contains("--colors"))
            {
                CheckColors(dir);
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
            var previewSelection = selected;
            var keeper = new GameObject("预览常驻根") { Persistent = true };
            var child = new GameObject("预览常驻子级");
            scene.AddObject(keeper);
            scene.AddObject(child);
            scene.Reparent(child, keeper);
            Advance(.02f);
            bool HasPersistentGroup() => hierarchy.Children.OfType<Grid>().Any(g => g.Tag is HierarchyRow { PersistentHeader: true });
            var rows = VisibleHierarchyObjects();
            Verify(HasPersistentGroup() && rows.Take(2).SequenceEqual([keeper, child]) &&
                rows.Count(o => o == keeper || o == child) == 2, "Persistent tree is listed once");
            persistentFolded = true;
            RebuildHierarchy();
            Verify(!VisibleHierarchyObjects().Contains(child), "Fold persistent group independently");
            filter.Text = child.Name;
            Verify(VisibleHierarchyObjects().SequenceEqual([keeper, child]), "Find persistent child and parent");
            Select(child);
            filter.Clear();
            Verify(!persistentFolded && selected == child && selectedNameCell != null && persistentToggle == null,
                "Inspect persistent child without the root-only toggle");
            SelectSet([keeper, child], keeper);
            Verify(persistentToggle == null, "Hide persistence toggle for multi-selection");
            Select(keeper);
            Verify(persistentToggle is { IsChecked: true, Content: "跨场景常驻" }, "Inspect persistent root");
            void SetPersistence(bool keep)
            {
                var toggle = persistentToggle!;
                toggle.IsChecked = keep;
                toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            }
            SetPersistence(false);
            Verify(!keeper.Persistent && !HasPersistentGroup(), "Release tree from runtime inspector");
            SetPersistence(true);
            Verify(keeper.Persistent && HasPersistentGroup(), "Keep tree from runtime inspector");
            keeper.Persistent = false;
            Advance(.02f);
            Verify(!HasPersistentGroup() && VisibleHierarchyObjects().Contains(child) && persistentToggle?.IsChecked == false,
                "Return persistent tree to scene");
            keeper.Persistent = true;
            Advance(.02f);
            Verify(HasPersistentGroup(), "Promote existing tree during play");
            scene.RemoveTree(keeper);
            Advance(.02f);
            Verify(!HasPersistentGroup() && scene.Objects.Contains(selected), "Release removed runtime selection");
            Select(previewSelection);
            DeleteSelected();
            scene.AddObject(new GameObject("会话结束时销毁") { Persistent = true });
            Advance(.02f);
            Verify(HasPersistentGroup(), "Persistent group exists before exit");
            TogglePlay(); Verify(!gameView && !playing && scene.Objects.Count == n, "Restore after preview");
            Verify(!HasPersistentGroup() && persistentMembers.Count == 0 && persistentToggle == null, "No persistence controls after preview");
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
            info += "\nHierarchy, persistent scene, undo, preview, context menus, dock, split, zoom, float and layout round trip passed.";
            ShowPane(Pane.Console); ShowPane(Pane.Project); Browse(3);
            Width = 1190; Height = 740;
            await Task.Delay(320); Capture("compact");
            info += await CheckGame(dir, Capture);
            File.WriteAllText(Path.Combine(dir, "report.txt"), info + "\nAll checks passed.");
            Application.Current.Shutdown(0);
        }
        catch (Exception ex) { Report(ex); }
    }

    void CheckAssetFields(string dir)
    {
        var db = project = ProjectDatabase.Create(Path.Combine(dir, $"References-{Guid.NewGuid():N}"));
        var clip = Path.Combine(db.Folder("Audio"), "脚步声.WAV");
        File.WriteAllBytes(clip, [0]); // Reference check only, never decoded.
        var image = Path.Combine(db.Folder("Textures"), "角色.png");
        WritePng(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4), image);
        db.Refresh();
        ReplaceScene(World.CreateEditorScene(), null);
        var target = new GameObject("音频和精灵");
        var audio = target.Add(new AudioSourceComponent());
        var sprite = target.Add(new SpriteRendererComponent());
        scene.AddObject(target);
        Select(target);

        FileReference Slot(string label) => (FileReference)inspector.Children.OfType<StackPanel>()
            .SelectMany(section => section.Children.OfType<DockPanel>())
            .Single(row => row.Children[0] is TextBlock title && title.Text == label).Children[^1];
        void Require(bool ok, string check)
        {
            if (!ok) throw new InvalidDataException("Asset field: " + check);
        }
        string clipName = SceneAssetField.Describe(audio, nameof(audio.File))!.Value.Caption;
        var field = Slot(clipName);
        var png = new DataObject(DataFormats.FileDrop, new[] { image });
        Require(field.AllowDrop && !field.Transfer(png, true) && past.Count == 0, "reject a texture without undo");
        try
        {
            CuiGuang.PlayKit.ArtAssetDrag.Path = clip;
            var data = new DataObject(DragFormat, "asset");
            Require(field.Transfer(data, false) && audio.File == "", "hover without editing");
            Require(field.Transfer(data, true) && Runtime.RuntimeAssets.AudioPath(db.Root, audio.File) == clip &&
                past.Count == 1, "assign project audio");
        }
        finally { CuiGuang.PlayKit.ArtAssetDrag.Path = null; }
        var controls = (DockPanel)Slot(clipName).Child;
        Require(((Button)controls.Children[^1]).Content is TextBlock name && name.Text == Path.GetFileName(clip),
            "show only the filename");
        ((Button)controls.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(audio.File == "", "clear");
        Require(Slot("法线贴图").Transfer(png, true) && sprite.NormalTexture == "Assets/Textures/角色.png",
            "initially null texture");
        History(false);
        History(false);
        Require(selected.Get<SpriteRendererComponent>()!.NormalTexture == null &&
            Runtime.RuntimeAssets.AudioPath(db.Root, selected.Get<AudioSourceComponent>()!.File) == clip, "undo changes");
        var other = Path.Combine(db.Root, Path.GetFileName(clip));
        File.WriteAllBytes(other, [1]);
        Require(Slot(clipName).Transfer(new DataObject(DataFormats.FileDrop, new[] { other }), true) &&
            Runtime.RuntimeAssets.AudioPath(db.Root, selected.Get<AudioSourceComponent>()!.File) is { } imported &&
            imported != clip && File.ReadAllBytes(imported) is [1] && File.ReadAllBytes(clip) is [0],
            "import external audio without overwriting an existing file");
    }
}
