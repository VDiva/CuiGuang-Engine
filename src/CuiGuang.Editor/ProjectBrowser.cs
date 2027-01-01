using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CuiGuang.Core;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    const int FolderPage = 6;
    readonly Dictionary<ProjectAsset, object> resourceCache = [];
    ReferenceExplorer? referenceGraph;
    string? activeFolder;
    Border projectBody = null!, projectTree = null!;
    string CurrentFolder => project!.Find(activeFolder)?.Path ?? project!.AssetRoot;
    string ChosenFolder(string category) => assetPage == FolderPage ? CurrentFolder : project!.Folder(category);
    sealed record ScriptAsset(string Path);

    ReferenceExplorer PrepareReferenceGraph()
    {
        if (referenceGraph != null) return referenceGraph;
        var window = new ReferenceExplorer { Owner = this };
        new WindowInteropHelper(window).EnsureHandle();
        return referenceGraph = window;
    }

    void BrowseFolder(string directory)
    {
        if (project == null) return;
        activeFolder = project.At(directory)?.Id;
        Browse(FolderPage);
    }

    void ProjectLocationMenu(FrameworkElement anchor)
    {
        var entries = new List<(string, string, Action)>();
        if (project != null)
        {
            entries.Add(("Assets", project.Name, () => BrowseFolder(project.AssetRoot)));
            if (assetPage == FolderPage && activeFolder != null)
                entries.Add(("返回上一级", "", () => BrowseFolder(Path.GetDirectoryName(CurrentFolder)!)));
        }
        for (int i = 0; i < (project == null ? 4 : pages.Length); i++)
        {
            int page = i;
            entries.Add((pages[i], "", () => Browse(page)));
        }
        Menu(anchor, entries.ToArray());
    }

    void AddAssetMenu()
    {
        var menu = ResourceMenu(null);
        menu.Opened += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (menu.IsOpen) ((MenuItem)menu.Items[0]).IsSubmenuOpen = true;
        });
        menu.IsOpen = true;
    }

    void EnableProjectDrops()
    {
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            if (!closingWorkspace && IsVisible && !args.Contains("--check")) PrepareReferenceGraph();
        });
        projectBody.AllowDrop = true;
        projectBody.PreviewDragOver += (_, e) =>
        {
            if (project == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = DragDropEffects.Copy; e.Handled = true;
        };
        projectBody.PreviewDrop += (_, e) =>
        {
            if (project == null || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
            e.Handled = true;
            ImportProjectFiles(paths);
        };
    }

    void ImportAssets()
    {
        if (project == null) { Import(); return; }
        var dlg = new OpenFileDialog { Title = "复制文件到项目", Multiselect = true, Filter = "所有资源|*.*" };
        if (dlg.ShowDialog(this) == true) ImportProjectFiles(dlg.FileNames);
    }

    void ImportProjectFiles(string[] paths)
    {
        if (project == null) return;
        var folder = CurrentFolder;
        int count = 0;
        foreach (var path in paths)
        {
            try
            {
                project.Import(path, folder);
                count++;
            }
            catch (Exception ex) { Log($"跳过 {Path.GetFileName(path)}  ·  {ex.Message}"); }
        }
        ProjectAction(() => { SyncProject(); BrowseFolder(folder); });
        if (count > 0) Log($"已导入 {count} 项资源  ·  {Path.GetFileName(folder)}");
    }

    void NewFolder(string directory)
    {
        if (project == null || ProjectNamePrompt("新建文件夹", "新建文件夹") is not string name) return;
        ProjectAction(() =>
        {
            var created = project.CreateFolder(directory, name);
            BrowseFolder(created.Path);
        });
    }

    void MoveResource(ProjectAsset item, bool rename)
    {
        if (project == null) return;
        string folder = Path.GetDirectoryName(item.Path)!;
        string name = item.Name;
        if (rename)
        {
            string suffix = item.IsFolder ? "" : Path.GetExtension(name);
            if (ProjectNamePrompt("重命名", item.IsFolder ? name : Path.GetFileNameWithoutExtension(name), suffix) is not string value) return;
            name = value + suffix;
        }
        else
        {
            var dialog = new OpenFolderDialog { Title = "选择当前项目 Assets 内的目录", InitialDirectory = project.AssetRoot };
            if (dialog.ShowDialog(this) != true) return;
            folder = dialog.FolderName;
        }
        ProjectAction(() =>
        {
            CloseMediaPreview();
            var result = project.Move(item, folder, name);
            SyncProject(); BrowseFolder(folder);
            Log("已移动  ·  " + result.Name);
        });
    }

    void TrashResource(ProjectAsset item)
    {
        if (project == null || MessageBox.Show(this, $"将「{item.Name}」移入项目回收站？\n可从「项目」菜单还原。",
            "淬光引擎", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        ProjectAction(() =>
        {
            CloseMediaPreview();
            project.Trash(item);
            SyncProject(); Log("已移入项目回收站  ·  " + item.Name);
        });
    }

    void SavePrefab()
    {
        if (selected.Source is World.Light or World.Camera) { Log("请选择普通对象或对象组。"); return; }
        ProjectAction(() =>
        {
            if (project == null)
            {
                var dialog = new SaveFileDialog { Filter = "淬光预制体|*.prefab", DefaultExt = ".prefab", FileName = selected.Name };
                if (dialog.ShowDialog(this) == true)
                {
                    PrefabAsset.Save(scene, selected, dialog.FileName);
                    Log("已保存预制体，可导入其他项目  ·  " + selected.Name);
                }
                return;
            }
            if (ProjectNamePrompt("保存预制体", selected.Name, ".prefab") is not string name) return;
            string folder = ChosenFolder("Prefabs");
            string path = project.Destination(folder, name + ".prefab", true);
            PrefabAsset.Save(scene, selected, path, preserveUiClass: false);
            SyncProject();
            Remember(); PrefabAsset.Load(project.At(path)!).Link(selected);
            RebuildInspector(); ShowPane(Pane.Project); BrowseFolder(folder);
            Log("已创建并关联预制体  ·  " + Path.GetFileName(path));
        });
    }

    void SaveMaterial()
    {
        if (project == null) return;
        bool fromSelection = selected.Meshes.Count > 0;
        string title = fromSelection ? "保存所选对象的材质" : "新建标准材质";
        if (ProjectNamePrompt(title, fromSelection ? selected.Name : "标准材质", ".cgmat") is not string name) return;
        ProjectAction(() =>
        {
            string folder = ChosenFolder("Materials");
            string path = project.Destination(folder, name + ".cgmat", true);
            MaterialAsset.Capture(fromSelection ? selected : primitives[0]).Save(path);
            project.RefreshFile(path);
            if (fromSelection) { Remember(); selected.MaterialId = project.At(path)!.Id; RebuildInspector(); }
            BrowseFolder(folder);
            Log("已保存材质  ·  " + Path.GetFileName(path));
        });
    }

    void OverwriteLinkedResource(ProjectAsset item)
    {
        bool prefab = item.Extension == ".prefab";
        if (project == null || (prefab ? selected.PrefabId : selected.MaterialId) != item.Id)
        {
            Log("请选择与该资源关联的实例。"); return;
        }
        if (documents.Find(d => d.Asset?.Id == item.Id) is { } open)
        {
            if (open.Page.Dirty()) { ActivatePage(open); Log("标签中有未保存的修改，请先保存或关闭。"); return; }
            FileForUpdate(open);
        }
        if (MessageBox.Show(this, $"将当前选择的修改写入「{item.Name}」？\n更新其他实例时可使用资源右键菜单。",
            "更新资源", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        if (prefab)
        {
            PrefabAsset.Load(item).CaptureInstances(scene);
            PrefabAsset.Save(scene, selected, item.Path);
            PrefabAsset.Load(item).Link(selected);
        }
        else MaterialAsset.Capture(selected).Save(item.Path);
        SyncProject();
        if (documents.Find(d => d.Asset?.Id == item.Id) is { } existing) ClosePage(existing, false);
        Log("已更新资源  ·  " + item.Name);
    }

    void ReloadLinkedResources(ProjectAsset item)
    {
        if (project == null) return;
        var data = Resource(item);
        if (data is PrefabAsset template)
        {
            if (selected.PrefabId != item.Id) { Log("请先选择此预制体实例的根对象。"); return; }
            Remember();
            template.CaptureInstances(scene);
            selected = template.RefreshInstance(scene, selected);
            RevealSelected(); RefreshAll(); Log("已同步预制体，保留属性覆写和根对象变换。");
            return;
        }
        var targets = scene.Objects.Where(o => (data is Swatch ? o.MaterialId : o.AssetId) == item.Id).ToList();
        if (targets.Count == 0) { Log("场景中没有关联此资源的实例。"); return; }
        Remember();
        foreach (var obj in targets)
        {
            if (data is Swatch paint) paint.Apply(obj);
            else if (data is GameObject model)
            {
                obj.Meshes.Clear(); obj.Meshes.AddRange(model.Meshes);
                foreach (var index in obj.MaterialSlots.Keys.Where(k => k >= obj.Meshes.Count).ToArray()) obj.MaterialSlots.Remove(index);
            }
        }
        RefreshAll(); Log($"已更新 {targets.Count} 个场景实例");
    }

    void SpawnPrefab(PrefabAsset prefab, GameObject? parent)
    {
        var instance = prefab.Clone();
        if (parent == null)
        {
            var (center, radius) = instance.Tree.BoundsOf(instance.Root);
            instance.Root.Position += camera.Position + camera.Forward * MathF.Max(4, radius * 2.5f) - center;
        }
        InsertPrefab(instance, parent);
    }

    void InsertPrefab(PrefabAsset instance, GameObject? parent)
    {
        Remember();
        var root = instance.Root;
        string label = root.Name;
        for (int suffix = 1; scene.Objects.Any(o => o.Name == root.Name); suffix++) root.Name = $"{label} ({suffix})";
        scene.Objects.AddRange(instance.Tree.Objects);
        if (parent != null) scene.Reparent(root, parent, false);
        selected = root; folded = false; filter.Text = "";
        RevealSelected(); SetTool(2); RefreshAll();
        Log("已实例化预制体  ·  " + root.Name);
    }

    object Resource(ProjectAsset item)
    {
        if (resourceCache.TryGetValue(item, out var cached)) return cached;
        object result;
        if (item.IsModel)
        {
            var m = LoadModel(item.Path); m.AssetId = item.Id;
            result = m;
        }
        else if (item.Extension == ".prefab") result = PrefabAsset.Load(item);
        else if (item.Extension == ".cgmat")
            result = new Swatch(Path.GetFileNameWithoutExtension(item.Path), 0, 0, 0, item.Id, MaterialAsset.Load(item.Path));
        else if (item.Extension == ".cgmi")
            result = new Swatch(item.Name, 0, 0, 0, item.Id, MaterialInstanceAsset.Load(item.Path).Resolve(project!));
        else if (item.Extension == ".cs") result = new ScriptAsset(item.Path);
        else if (SupportsPlacement(item)) result = item;
        else throw new InvalidDataException("此文件不支持拖入场景。");
        resourceCache[item] = result;
        return result;
    }

    void UseResource(ProjectAsset item)
    {
        if (item.IsFolder) { BrowseFolder(item.Path); return; }
        if (item.Extension == ".cgs") { OpenScene(item.Path); return; }
        if (item.Extension == ".cgw") { OpenWorldArchive(item.Path); return; }
        if (IsWorkbenchModel(item) && project != null && !args.Contains("--check"))
        {
            if (ModelStudioAvailable)
            {
                LaunchModelStudio(project, item);
                return;
            }
            if (item.Extension == ".fbx") Log("当前安装未包含模型工作台。请在完整版 Studio 中打开 FBX。");
        }
        OpenResourcePage(item);
    }

    void OpenProjectItem(ProjectAsset item)
    {
        if (item.Extension == ".cs") EditScript(item.Path);
        else ProjectAction(() => UseResource(item));
    }

    ContextMenu ResourceMenu(ProjectAsset? item, string? directory = null)
    {
        var entries = new List<(string, string, Action)>();
        string? folder = item?.IsFolder == true ? item.Path : project == null ? null : directory ?? CurrentFolder;
        if (folder == null)
        {
            entries.Add(("新建项目…", "", () => ProjectHub(true)));
            entries.Add(("打开项目…", "", ChooseProject));
        }
        else if (item == null || item.IsFolder)
        {
            entries.Add(("新建文件夹…", "", () => NewFolder(folder)));
            entries.Add(("导入资源…", "", () => { BrowseFolder(folder); ImportAssets(); }));
            entries.Add(("从所选对象保存预制体…", "", () => { BrowseFolder(folder); SavePrefab(); }));
            entries.Add(("从所选对象保存材质…", "", () => { BrowseFolder(folder); SaveMaterial(); }));
            if (item != null) entries.Add(("打开目录", "", () => BrowseFolder(folder)));
        }
        else
        {
            entries.Add((IsWorkbenchModel(item) && ModelStudioAvailable ? "在模型工作台中打开" :
                item.Extension == ".cs" ? "在外部 IDE 打开" : "打开" + (AssetKindOf(item.Extension)?.Label ?? "资源"),
                "双击", () => OpenProjectItem(item)));
            if (SupportsPlacement(item))
                entries.Add((PlacementLabel(item), "", () => ProjectAction(() => ApplyToScene(item, selected))));
            if (item.Extension == ".cs")
                entries.Add(("在内置编辑器打开", "", () => ProjectAction(() => OpenResourcePage(item))));
            if (item.Extension == ".cgmat")
                entries.Add(("创建材质实例…", "", () => RequestResource(AssetKindOf(".cgmi")!, Path.GetDirectoryName(item.Path), item)));
            if (item.Extension is ".prefab" or ".cgmat")
                entries.Add(("将所选实例的修改写入资源…", "", () => ProjectAction(() => OverwriteLinkedResource(item))));
            if (item.IsModel || item.Extension is ".prefab" or ".cgmat" or ".cgmi")
                entries.Add((item.Extension == ".prefab" ? "重载所选实例" : "更新场景中的关联实例", "",
                    () => ProjectAction(() => ReloadLinkedResources(item))));
            else if (SupportsPlacement(item) && item.Extension != ".cs")
                entries.Add(("更新场景中的关联实例", "", () => ProjectAction(() => RefreshInstances(item, true))));
            entries.Add(("查找场景引用", "", () => LocateReferences(item)));
            entries.Add(("引用关系图…", "", () => ProjectAction(() =>
            {
                if (project == null) return;
                var snapshot = new ReferenceSnapshot(project.Root, filePath, scene.Clone());
                PrepareReferenceGraph().OpenOrActivate(snapshot, item.Path);
            })));
        }
        if (item != null)
        {
            entries.Add(("复制路径", "", () => ProjectAction(() => Clipboard.SetText(item.Path))));
            entries.Add(("重命名…", "", () => MoveResource(item, true)));
            entries.Add(("移动到…", "", () => MoveResource(item, false)));
            entries.Add(("移入项目回收站…", "", () => TrashResource(item)));
        }
        entries.Add(("刷新资源", "", RefreshThumbnails));
        var menu = AssetMenu(entries.ToArray());
        if (item == null || item.IsFolder) menu.Items.Insert(0, NewResourceMenu(folder));
        return menu;
    }

    void AttachResourceMenu(Button button, ProjectAsset? item)
    {
        // WPF needs a menu owner before ContextMenuOpening. Share the tree's menu
        // until the first mouse or keyboard request for this specific asset.
        button.ContextMenu = projectTree.ContextMenu;
        if (item == null) return;
        button.ContextMenuOpening += Prepare;
        void Prepare(object sender, ContextMenuEventArgs e)
        {
            button.ContextMenu = ResourceMenu(item);
            button.ContextMenuOpening -= Prepare;
        }
    }

    void BuildProjectFiles()
    {
        if (project == null) return;
        var db = project;
        void AddDirectory(ProjectAsset? folder, int depth)
        {
            string path = folder?.Path ?? db.AssetRoot;
            bool active = assetPage == FolderPage && activeFolder == folder?.Id;
            string name = folder?.Name ?? "Assets";
            var caption = Text(name, active ? Accent : Fg, 12);
            caption.MaxWidth = Math.Max(50, 108 - depth * 10);
            var b = Btn(Row(Icon("folder", active ? Accent : Soft, 16), caption.Margin(7)).Margin(2 + Math.Min(depth, 6) * 10),
                path, () => BrowseFolder(path));
            AttachResourceMenu(b, folder);
            Highlight(b, active); b.HorizontalContentAlignment = HorizontalAlignment.Left;
            folders.Children.Add(b.Margin(0, 1));
        }
        AddDirectory(null, 0);
        foreach (var dir in db.Items.Where(a => a.IsFolder))
            AddDirectory(dir, Path.GetRelativePath(db.AssetRoot, dir.Path).Split(Path.DirectorySeparatorChar).Length);
        string folderPath = CurrentFolder;
        bool Matches(ProjectAsset item) => assetPage switch
        {
            FolderPage when !string.IsNullOrWhiteSpace(assetFilter.Text) =>
                item.Path.StartsWith(folderPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            FolderPage => string.Equals(Path.GetDirectoryName(item.Path), folderPath, StringComparison.OrdinalIgnoreCase),
            0 => !item.IsFolder,
            1 => item.Extension == ".cgs",
            2 => IsWorkbenchModel(item),
            3 => item.Extension is ".cgmat" or ".cgmi",
            4 => item.Extension == ".prefab",
            5 => item.Extension == ".cs",
            _ => false
        };
        foreach (var item in db.Items.Where(Matches).OrderByDescending(a => a.IsFolder).ThenBy(a => a.Name))
        {
            if (!item.Name.Contains(assetFilter.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)) continue;
            string icon = item.IsFolder ? "folder" : item.Extension switch
            {
                ".cgs" => "scene", ".cgmat" => "material", ".cs" => "console", ".prefab" => "panels",
                _ when MediaPreview.Supports(item.Path) => MediaPreview.IsVideo(item.Path) ? "camera" : "bars",
                _ => IsWorkbenchModel(item) ? "cube" : AssetKindOf(item.Extension)?.Icon ?? "frame"
            };
            AddTile(item.Name, icon, null, item.Path, () => OpenProjectItem(item),
                resource: SupportsPlacement(item) ? item : null, entry: item);
        }
    }

    void QueueThumbnail(ProjectAsset entry, Image image)
    {
        if (entry.IsFolder || (!entry.IsModel && entry.Extension is not (".cgmat" or ".cgmi" or ".prefab" or ".cgs" or ".jpg" or ".jpeg" or ".png"))) return;
        if (thumbnails.TryGetValue(entry, out var cached)) { image.Source = cached; return; }
        var db = project!;
        image.Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!image.IsLoaded || db != project || db.Find(entry.Id) != entry || image.Source != null) return;
            try
            {
                BitmapSource ReadImage(string path)
                {
                    using var file = File.OpenRead(path);
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.DecodePixelWidth = 170;
                    bitmap.StreamSource = file; bitmap.EndInit(); bitmap.Freeze(); return bitmap;
                }
                string path = db.ThumbnailPath(entry);
                if (entry.Extension != ".cgmi" && File.Exists(path) && File.GetLastWriteTimeUtc(path).Ticks == entry.Modified)
                {
                    try { image.Source = thumbnails[entry] = ReadImage(path); return; }
                    catch (Exception) { /* Regenerate a damaged cache entry from its source. */ }
                }
                BitmapSource bitmap;
                if (entry.Extension is ".jpg" or ".jpeg" or ".png") bitmap = ReadImage(entry.Path);
                else if (entry.Extension == ".cgs")
                {
                    var previewScene = SceneFile.Load(entry.Path);
                    var cam = new FlyCamera(); cam.Match(World.FindMainCamera(previewScene)!);
                    var light = World.FindPrimaryLight(previewScene) ?? new GameObject("默认平行光");
                    bitmap = Cache(entry, previewScene, new RenderFrame(192, 144, cam.View, cam.Projection(4f / 3), cam.Position,
                        World.Sun(light), previewScene.SunIntensity, 0, true, false, false, null));
                }
                else if (Resource(entry) is PrefabAsset prefab)
                {
                    var miniature = prefab.Clone();
                    var (center, radius) = miniature.Tree.BoundsOf(miniature.Root);
                    var eye = center + Vector3.Normalize(new Vector3(.52f, .36f, 1)) * (radius * 3);
                    bitmap = Cache(entry, miniature.Tree, new RenderFrame(170, 144,
                        Matrix4x4.CreateLookAt(eye, center, Vector3.UnitY),
                        Matrix4x4.CreateOrthographic(radius * 2.35f, radius * 2, .01f, radius * 6), eye,
                        Vector3.Normalize(new(-.6f, .85f, .36f)), 1, -10, false, false, false, null));
                }
                else if (Resource(entry) is Swatch paint)
                {
                    var sample = primitives[1].Clone();
                    paint.Apply(sample);
                    bitmap = Thumbnail(paint, sample);
                }
                else bitmap = Thumbnail(entry, (GameObject)Resource(entry));
                image.Source = thumbnails[entry] = bitmap;
                WritePng(bitmap, path);
                File.SetLastWriteTimeUtc(path, new DateTime(entry.Modified, DateTimeKind.Utc));
            }
            catch (Exception ex) { Log("缩略图不可用  ·  " + entry.Name + "  ·  " + ex.Message); }
        });
    }
}
