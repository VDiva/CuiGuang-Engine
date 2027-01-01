using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    record Swatch(string Name, uint Rgb, float Metallic, float Roughness, string Id = "", MaterialAsset? Data = null)
    {
        public void Apply(GameObject o)
        {
            if (Data != null) { Data.Apply(o, Id); return; }
            o.MaterialId = "";
            o.Components.RemoveAll(c => c is MaterialGraphComponent);
            foreach (var slot in o.MaterialSlots.Values) { slot.Tint = null; slot.Metallic = slot.Roughness = -1; }
            o.Tint = new Vector4((Rgb >> 16) / 255f, ((Rgb >> 8) & 255) / 255f, (Rgb & 255) / 255f, 1);
            o.Metallic = Metallic; o.Roughness = Roughness;
        }
    }
    readonly Swatch[] palette = [
        new("鎏金",0xFFC768,.85f,.23f),new("朱砂",0xDA4934,.05f,.36f),new("青瓷",0x61BEAF,.05f,.19f),
        new("曜石",0x45526A,.63f,.28f),new("白玉",0xF8F5E1,0,.29f),new("冷银",0xBDCEE5,1,.19f),
        new("陶土",0xDF8661,0,.8f),new("默认",0xFFFFFF,0,.65f)];
    readonly Dictionary<object, BitmapSource> thumbnails = [];
    readonly StackPanel folders = new();
    readonly WrapPanel tiles = new() { Orientation = Orientation.Vertical };
    readonly ScrollViewer strip = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly TextBlock breadcrumb = Text("", Soft, 11.5);
    readonly string[] pages = ["全部资源", "场景", "模型", "材质", "预制体", "脚本"];
    readonly GameObject[] primitives = [World.Primitive("立方体"), World.Primitive("球体"), World.Primitive("平面")];
    readonly Border projectSearch = new();
    int assetPage;
    Button? currentTile;

    UIElement ProjectActions()
    {
        var add = Btn(Caption("plus", "新建"), "新建资源或对象", AddAssetMenu);
        add.Background = B("#23703F");
        add.Height = 24;
        return Row(add, Btn(Caption("import", "导入", Soft), "导入资源", ImportAssets), projectSearch).Margin(4);
    }

    UIElement BuildProjectBody()
    {
        EnableAssetDrops();
        assetFilter.TextChanged += (_, _) => RebuildAssets();
        var search = Search(assetFilter, "搜索资源").Margin(6, 0);
        search.Width = 155;
        projectSearch.Child = search;
        var tree = projectTree = Box(Scroll(folders.Margin(5, 5)), "#1B1B1B");
        tree.Width = 188;
        tree.ContextMenu = FolderMenu(0);
        strip.Content = tiles.Margin(8, 3);

        bool horizontal = true;
        void ScrollAssets(int amount)
        {
            if (horizontal) strip.ScrollToHorizontalOffset(strip.HorizontalOffset + amount * 98);
            else strip.ScrollToVerticalOffset(strip.VerticalOffset + amount * 107);
        }
        strip.PreviewMouseWheel += (_, e) =>
        {
            ScrollAssets(-Math.Sign(e.Delta) * (horizontal ? 2 : 1));
            e.Handled = true;
        };
        var previousPage = Tool("right", "上一组", () => ScrollAssets(horizontal ? -4 : -1), 25);
        previousPage.LayoutTransform = new RotateTransform(180);
        var nextPage = Tool("right", "下一组", () => ScrollAssets(horizontal ? 4 : 1), 25);
        var arrows = Row(previousPage, nextPage).Margin(6);
        strip.ScrollChanged += (_, _) =>
        {
            double offset = horizontal ? strip.HorizontalOffset : strip.VerticalOffset;
            previousPage.IsEnabled = offset > 0;
            nextPage.IsEnabled = offset < (horizontal ? strip.ScrollableWidth : strip.ScrollableHeight);
        };

        var compactSearch = new Border();
        var address = Btn(Row(breadcrumb, Icon("down", Soft, 13).Margin(6)), "切换资源目录", () => { });
        address.Click += (_, _) => ProjectLocationMenu(address);
        address.HorizontalAlignment = HorizontalAlignment.Left;
        var assetHead = Docked(null, Row(compactSearch, arrows), address.Margin(5));
        var grid = Below(Box(assetHead, Header, 29), strip);
        var root = projectBody = Box(Docked(tree, null, grid));
        EnableProjectDrops();

        // A docked column gets a vertical gallery. Move the same search field
        // below the tab bar and expose the folder list on the breadcrumb.
        root.SizeChanged += (_, e) =>
        {
            double width = e.NewSize.Width;
            bool narrow = width < 510;
            tree.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            arrows.Visibility = width < 360 ? Visibility.Collapsed : Visibility.Visible;
            search.Width = narrow ? Math.Clamp(width - 140, 66, 138) : 155;
            if (narrow && projectSearch.Child != null) { projectSearch.Child = null; compactSearch.Child = search; }
            if (!narrow && compactSearch.Child != null) { compactSearch.Child = null; projectSearch.Child = search; }
            UpdateBreadcrumb();
            bool next = !narrow && e.NewSize.Height is >= 142 and < 240;
            if (horizontal == next) return;
            horizontal = next;
            tiles.Orientation = next ? Orientation.Vertical : Orientation.Horizontal;
            strip.VerticalScrollBarVisibility = next ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            strip.HorizontalScrollBarVisibility = next ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled;
            previousPage.LayoutTransform = new RotateTransform(next ? 180 : -90);
            nextPage.LayoutTransform = new RotateTransform(next ? 0 : 90);
            strip.ScrollToHome();
        };
        return root;
    }

    void UpdateBreadcrumb()
    {
        bool narrow = projectSearch.Child == null;
        if (project != null && assetPage == FolderPage)
        {
            string relative = System.IO.Path.GetRelativePath(project.AssetRoot, CurrentFolder);
            breadcrumb.Text = narrow ? System.IO.Path.GetFileName(CurrentFolder) :
                project.Name + "    /    Assets" + (relative == "." ? "" : "    /    " + relative.Replace("\\", "    /    "));
        }
        else breadcrumb.Text = (narrow ? "" : (project?.Name ?? "Assets") + "    /    ") + pages[assetPage];
    }

    void Browse(int page)
    {
        assetPage = page;
        if (page != FolderPage) activeFolder = null;
        if (assetFilter.Text.Length == 0) RebuildAssets();
        else assetFilter.Clear();
    }

    void RefreshThumbnails()
    {
        thumbnails.Clear();
        if (project != null)
        {
            ProjectAction(() =>
            {
                resourceCache.Clear();
                foreach (var file in project.Items.Where(a => !a.IsFolder))
                {
                    var thumb = project.ThumbnailPath(file);
                    if (System.IO.File.Exists(thumb)) System.IO.File.Delete(thumb);
                }
                RefreshProject();
                Log("资源和缩略图已刷新");
            });
            return;
        }
        RebuildAssets();
        Log("缩略图已刷新");
    }

    static ContextMenu AssetMenu(params (string title, string key, Action execute)[] entries)
    {
        var menu = new ContextMenu();
        foreach (var (title, key, execute) in entries)
        {
            var item = new MenuItem { Header = title, InputGestureText = key };
            item.Click += (_, _) => execute();
            menu.Items.Add(item);
        }
        return menu;
    }

    ContextMenu FolderMenu(int page) => AssetMenu(
        ("打开「" + pages[page] + "」", "", () => Browse(page)),
        ("在此目录搜索", "", () => { Browse(page); assetFilter.Focus(); }),
        ("导入模型…", "Ctrl+I", () => Import()),
        ("打开场景…", "Ctrl+O", () => OpenScene()),
        ("刷新缩略图", "", RefreshThumbnails));

    bool assetsPending;
    void RebuildAssets()
    {
        if (deferredDesktop && !drawerOpen) { assetsPending = true; return; }
        assetsPending = false;
        CloseMediaPreview();
        folders.Children.Clear(); tiles.Children.Clear(); currentTile = null;
        strip.ScrollToHome();
        if (assetPage != FolderPage) activeFolder = null;
        projectTree.ContextMenu = project == null ? FolderMenu(0) : ResourceMenu(null, project.AssetRoot);
        projectBody.ContextMenu = project != null ? ResourceMenu(project.Find(activeFolder))
            : AssetMenu(("创建空对象", "Ctrl+Shift+N", () => CreateShape("空对象")),
                ("添加立方体", "", () => CreateShape("立方体")), ("新建场景", "Ctrl+N", () => Reset(false)),
                ("打开场景…", "Ctrl+O", () => OpenScene()), ("导入模型…", "Ctrl+I", () => Import()),
                ("显示全部资源", "", () => Browse(0)), ("刷新缩略图", "", RefreshThumbnails));
        if (project == null) projectBody.ContextMenu.Items.Insert(0, NewResourceMenu(null));
        if (project != null && assetPage == FolderPage) BuildProjectFiles();
        for (int i = 0; i < (project == null ? 4 : pages.Length); i++)
        {
            int page = i;
            var icon = i == 0 ? "panels" : "folder";
            var b = Btn(Row(Icon(icon, i == assetPage ? Accent : Soft, 16), Text(pages[i], i == assetPage ? Accent : Fg).Margin(8)).Margin(i == 0 ? 2 : 18),
                "", () => Browse(page));
            b.ContextMenu = FolderMenu(page);
            Highlight(b, i == assetPage); b.HorizontalContentAlignment = HorizontalAlignment.Left;
            folders.Children.Add(b.Margin(0, 1));
        }
        UpdateBreadcrumb();
        if (project != null && assetPage != FolderPage) BuildProjectFiles();
        if (assetPage <= 1 && activeSceneId == null)
            AddTile(scene.Name, "scene", SceneThumbnail(), "返回主摄像机视角", Home,
                AssetMenu(("返回主摄像机视角", "Home", Home), ("保存场景", "Ctrl+S", () => Save()),
                    ("场景另存为…", "Ctrl+Shift+S", () => Save(true)), ("打开场景…", "Ctrl+O", () => OpenScene())));
        if (assetPage is 0 or 2)
        {
            var picks = new[] { "朱漆山门", "飞檐 · 琉璃瓦", "绛纱灯 · 左", "石灯 · 左前", "霜枫", "听风松", "烟岚古塔", "青石甬道" };
            var items = scene.Objects.Where(o => o.Source == "model" && project?.Find(o.AssetId) == null)
                .Concat(picks.Select(p => scene.Objects.FirstOrDefault(o => o.Name == p)).OfType<GameObject>())
                .Concat(primitives).Where(o => o.Meshes.Count > 0).DistinctBy(o => o.Meshes[0]);
            foreach (var obj in items)
            {
                void Spawn() => SpawnModel(obj, null);
                AddTile(obj.Name.Split(" · ")[0], "cube", Thumbnail(obj.Meshes[0], obj),
                    "双击预览模型，拖入场景或层级可添加实例", () => ProjectAction(() => OpenBuiltinModel(obj)),
                    AssetMenu(("添加到场景", "", Spawn), ("添加为所选对象的子级", "", () => SpawnModel(obj, selected)),
                        ("定位场景中的实例", "", () => FindInstance(obj)), ("仅显示模型", "", () => Browse(2))), obj);
            }
        }
        if (assetPage is 0 or 3)
        {
            foreach (var mat in palette)
            {
                var sample = primitives[1].Clone(); mat.Apply(sample);
                void Paint() => ApplySwatch(mat, selected);
                AddTile(mat.Name, "material", Thumbnail(mat, sample), "双击编辑材质副本，拖到场景内应用", () => OpenBuiltinMaterial(mat),
                    AssetMenu(("应用到所选对象", "", Paint), ("恢复所选对象的原始材质", "", () => ApplySwatch(null, selected)),
                        ("仅显示材质", "", () => Browse(3))), mat);
            }
        }
        if (tiles.Children.Count == 0)
            tiles.Children.Add(Text(assetPage == FolderPage && assetFilter.Text.Length == 0 ? "拖入文件或右键新建资源" : "没有匹配的资源", Muted).Margin(10));
    }

    void FindInstance(GameObject model)
    {
        var instance = scene.Objects.FirstOrDefault(o => o.Meshes.Count != 0 &&
            (o.Meshes[0] == model.Meshes[0] || (primitives.Contains(model) && model.Source == o.Source)));
        if (instance == null) { Log("场景中还没有「" + model.Name + "」的实例"); return; }
        Select(instance); FocusObject();
    }

    void SpawnModel(GameObject model, GameObject? parent)
    {
        if (primitives.Contains(model)) { CreateShape(model.Name, parent); return; }
        var copy = model.Clone();
        copy.Enabled = true;
        copy.Position = Vector3.Zero;
        if (parent == null)
        {
            var (center, r) = copy.Bounds();
            copy.Position = camera.Position + camera.Forward * MathF.Max(4, r * 2.5f) - center;
        }
        Insert(copy, parent);
    }

    void ApplySwatch(Swatch? paint, GameObject? target)
    {
        if (target == null || target.Meshes.Count == 0) { Log("请先选择包含网格的对象"); return; }
        Remember();
        if (paint == null)
        {
            target.MaterialId = ""; target.MaterialSlots.Clear();
            target.Components.RemoveAll(c => c is MaterialGraphComponent);
            target.Tint = Vector4.One; target.Metallic = target.Roughness = -1;
        }
        else paint.Apply(target);
        if (selected == target) RebuildInspector();
        else Select(target);
        Log(paint == null ? "已恢复原始材质" : "已应用材质  ·  " + paint.Name);
    }

    Vector3 RayAt(Point at) => camera.Ray((float)(at.X / screen.ActualWidth), (float)(at.Y / screen.ActualHeight),
        (float)(screen.ActualWidth / screen.ActualHeight));

    void AddTile(string name, string icon, BitmapSource? picture, string tip, Action action, ContextMenu? menu = null,
        object? resource = null, ProjectAsset? entry = null)
    {
        if (!name.Contains(assetFilter.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)) return;
        var image = new Image { Source = picture, Width = 85, Height = 72, Stretch = Stretch.UniformToFill };
        var dock = new StackPanel();
        var kind = AssetKindOf(entry?.Extension ?? "");
        var caption = Text(kind != null ? System.IO.Path.GetFileNameWithoutExtension(name) : name, Fg, 11);
        caption.MaxWidth = 67; caption.ToolTip = name;
        string color = icon switch
        {
            "folder" => SelectedGold, "scene" => "#E69D48", "cube" => "#63BCD6",
            "material" or "sphere" => "#7EC674",
            _ => kind?.Group switch
            {
                "基础" => "#84BCEB", "动画与演出" => "#BCA3F0", "界面与特效" => "#F2B46E",
                "世界与关卡" => "#81C9B1", "AI 与玩法" => "#8EC9DB", _ => Soft
            }
        };
        var label = Row(Icon(icon, Soft, 13).Margin(0, 0, 4), caption).Margin(0, 5, 0, 0);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        var surface = new Grid { Width = 85, Height = 72, Background = B("#191919") };
        if (entry != null)
        {
            var glyph = Icon(icon, color, 34);
            surface.Children.Add(glyph);
            if (kind != null && !entry.IsModel && entry.Extension is not (".cgmat" or ".cgmi" or ".prefab" or ".cgs"))
            {
                glyph.Margin = new Thickness(0,0,0,14);
                var typeTitle = Text(kind.Label, color, 10).Margin(0, 5);
                typeTitle.HorizontalAlignment = HorizontalAlignment.Center;
                typeTitle.VerticalAlignment = VerticalAlignment.Bottom;
                surface.Children.Add(typeTitle);
            }
            QueueThumbnail(entry, image);
        }
        surface.Children.Add(image);
        surface.Children.Add(new Border { Background = B(color), Height = 2, VerticalAlignment = VerticalAlignment.Bottom });
        dock.Children.Add(surface);
        dock.Children.Add(label);
        var tile = Btn(dock, tip, () => { }, 94).Margin(2, 2);
        tile.Padding = new(2); tile.Height = 103;
        if (entry != null) AttachResourceMenu(tile, entry);
        else tile.ContextMenu = menu;
        tile.Tag = entry;
        void Choose()
        {
            if (inspectorScroll.Content is MediaPreview { Tag: ProjectAsset current } && current != entry)
                CloseMediaPreview();
            if (currentTile != null) Highlight(currentTile, false);
            currentTile = tile; Highlight(tile, true);
            status.Text = name + "  ·  " + tip;
        }
        tile.Click += (_, _) =>
        {
            Choose();
            if (entry is { IsFolder: false } && MediaPreview.Supports(entry.Path)) OpenProjectItem(entry);
        };
        tile.PreviewMouseRightButtonDown += (_, _) => Choose();
        tile.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton != System.Windows.Input.MouseButton.Left) return;
            action(); e.Handled = true;
        };
        if (resource != null || entry?.Extension is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tif" or ".tiff")
            MakeDraggable(tile, resource);
        tiles.Children.Add(tile);
    }

    BitmapSource SceneThumbnail()
    {
        const string id = "scene";
        if (thumbnails.TryGetValue(id, out var thumb)) return thumb;
        var cam = new FlyCamera(); cam.Match(MainCamera);
        var frame = new RenderFrame(192, 144, cam.View, cam.Projection(4f / 3), cam.Position, World.Sun(Light),
            scene.SunIntensity, 0, true, false, false, null);
        return Cache(id, scene, frame);
    }

    BitmapSource Thumbnail(object key, GameObject original)
    {
        if (thumbnails.TryGetValue(key, out var thumb)) return thumb;
        var obj = original.Clone(); obj.Position = default; obj.Enabled = true;
        if (key is not Swatch) { obj.Tint = Vector4.One; obj.Roughness = -1; obj.Metallic = -1; obj.Scale = Vector3.One; }
        var (center, r) = obj.Bounds();
        obj.Position = -center / r; obj.Scale /= r;
        var mini = new Scene(); mini.Objects.Add(obj);
        float size = key is Swatch || obj.Name == "球体" ? 1.76f : 2.21f;
        if (obj.Name == "立方体") size = 2.28f;
        if (obj.Name.Contains("灯")) size = 2.65f;
        var eye = Vector3.Normalize(new Vector3(.52f, .36f, 1)) * 4;
        var frame = new RenderFrame(170, 144, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
            Matrix4x4.CreateOrthographic(size, size * 144 / 170, .01f, 20), eye, Vector3.Normalize(new(-.6f, .85f, .36f)),
            1, -10, false, false, false, null);
        return Cache(key, mini, frame);
    }
    BitmapSource Cache(object key, Scene source, RenderFrame frame)
    {
        var pixels = renderer.Render(source, frame);
        var img = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null, pixels, frame.Width * 4);
        img.Freeze(); thumbnails[key] = img; return img;
    }
}
