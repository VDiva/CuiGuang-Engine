using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    void ClearConsole() { console.Children.Clear(); logs.Clear(); }

    void Log(string message)
    {
        var line = DateTime.Now.ToString("HH:mm:ss") + "    " + message;
        logs.Add(line);
        status.Text = message;
        console.Children.Insert(0, Text(line, Soft).Margin(10, 4));
        if (logs.Count > 150) { logs.RemoveAt(0); console.Children.RemoveAt(150); }
    }

    void Report(Exception ex)
    {
        if (args.Contains("--check")) { File.WriteAllText("check-error.log", ex.ToString()); Application.Current.Shutdown(1); return; }
        Log("错误 · " + ex.Message);
        MessageBox.Show(this, ex.Message, "淬光引擎", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    void Remember()
    {
        if (!playing) RecordUndo(scene.Clone(), scene.Objects.IndexOf(selected));
    }

    void RecordUndo(Scene before, int selectionIndex)
    {
        if (past.Count >= 48)
        {
            var recent = past.Take(47).Reverse().ToArray();
            past.Clear();
            foreach (var snapshot in recent) past.Push(snapshot);
        }
        past.Push((before, selectionIndex));
        future.Clear(); dirty = true; UpdateToolbar();
    }

    void History(bool redoMode)
    {
        if (FocusedPage is { } d) { (redoMode ? d.Page.Redo : d.Page.Undo)?.Invoke(); return; }
        if (playing) return;
        if (!ConfirmPages(documents.Where(x => x.Owner != null))) return;
        ClosePages(documents.Where(x => x.Owner != null), false);
        var from = redoMode ? future : past;
        if (from.Count == 0) return;
        (redoMode ? past : future).Push((scene.Clone(), scene.Objects.IndexOf(selected)));
        (scene, int i) = from.Pop();
        selected = scene.Objects[Math.Clamp(i, 0, scene.Objects.Count - 1)];
        dirty = true; RevealSelected(); RefreshAll(); Log(redoMode ? "已重做" : "已撤销");
    }

    bool CanDiscard(bool allDocuments = false)
    {
        if (playing) TogglePlay();
        if (!ConfirmPages(documents.Where(d => allDocuments || d.Owner != null))) return false;
        if (!dirty) return true;
        var response = MessageBox.Show(this, "是否保存对「" + scene.Name + "」的修改？", "淬光引擎", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return response == MessageBoxResult.No || (response == MessageBoxResult.Yes && Save());
    }

    bool Save(bool saveAs = false)
    {
        if (playing) { Log("请先停止运行，再保存场景"); return false; }
        string? target = filePath;
        if (target == null || saveAs)
        {
            var dlg = new SaveFileDialog { InitialDirectory = ProjectSceneDirectory, Filter = SceneFilter, FileName = scene.Name + ".cgs", DefaultExt = ".cgs" };
            if (dlg.ShowDialog(this) != true) return false;
            target = dlg.FileName;
        }
        try
        {
            var data = scene.Clone();
            data.Name = Path.GetFileNameWithoutExtension(target);
            SceneFile.Save(data, target);
            scene.Name = data.Name; filePath = target; dirty = false;
            TrackSceneFile(); Log("已保存  ·  " + target); RefreshAll(); return true;
        }
        catch (Exception ex) { Report(ex); return false; }
    }

    void OpenScene(string? path = null)
    {
        if (path == null)
        {
            var dlg = new OpenFileDialog { InitialDirectory = ProjectSceneDirectory, Filter = SceneFilter };
            if (dlg.ShowDialog(this) != true) return;
            path = dlg.FileName;
        }
        if (!CanDiscard()) return;
        try { ReplaceScene(SceneFile.Load(path), path); }
        catch (Exception ex) { Report(ex); }
    }

    void Reset(bool garden)
    {
        if (CanDiscard()) ReplaceScene(World.Create(garden), null);
    }

    void ReplaceScene(Scene next, string? path)
    {
        ClosePages(documents.Where(d => d.Owner != null), false);
        ActivatePage(null);
        scene = next; filePath = path; past.Clear(); future.Clear(); dirty = false;
        filter.Text = ""; assetFilter.Text = ""; assetPage = 0;
        selected = scene.Objects.FirstOrDefault(o => o.Name == "朱漆山门") ?? Light;
        folded = false; RevealSelected(); sceneTime = 0;
        thumbnails.Clear(); gameView = false; wireframe = false;
        Home(); RefreshAll(); TrackSceneFile(); Log("已打开  ·  " + scene.Name);
    }

    static (byte[]?, int, int) DecodeTexture(ReadOnlyMemory<byte> content)
    {
        using var stream = new MemoryStream(content.ToArray());
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.StreamSource = stream; bmp.EndInit();
        BitmapSource image = bmp;
        if (Math.Max(bmp.PixelWidth, bmp.PixelHeight) > 4096)
        {
            var scale = 4096.0 / Math.Max(bmp.PixelWidth, bmp.PixelHeight);
            image = new TransformedBitmap(bmp, new ScaleTransform(scale, scale));
        }
        image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var data = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(data, image.PixelWidth * 4, 0);
        return (data, image.PixelWidth, image.PixelHeight);
    }

    void ImportFiles(string[] paths)
    {
        if (paths.FirstOrDefault(p => Path.GetExtension(p).Equals(".cgs", StringComparison.OrdinalIgnoreCase)) is { } scenePath)
        {
            OpenScene(scenePath); return;
        }
        for (int i = 0; i < paths.Length; i++) Import(paths[i], (i - (paths.Length - 1) * .5f) * 2.2f);
    }

    static GameObject LoadModel(string path)
    {
        var obj = ModelLoader.Load(path, DecodeTexture);
        var (center, radius) = obj.Bounds();
        if (!float.IsFinite(radius) || !float.IsFinite(center.Length())) throw new InvalidDataException("模型尺寸无效。");
        obj.Scale = new(1 / radius);
        return obj;
    }

    void Import(string? path = null, float offset = 0)
    {
        if (path == null)
        {
            var dlg = new OpenFileDialog { Filter = ModelFilter, Multiselect = true };
            if (dlg.ShowDialog(this) == true) ImportFiles(dlg.FileNames);
            return;
        }
        try
        {
            var obj = LoadModel(path);
            var stored = StoreImportedModel(path, obj);
            float factor = obj.Scale.X;
            obj.Position = camera.Position + camera.Forward * 4 + camera.Right * offset - obj.Bounds().Center;
            if (stored) BrowseFolder(Path.GetDirectoryName(project!.Find(obj.AssetId)!.Path)!);
            else assetPage = 2;
            assetFilter.Text = ""; ShowPane(Pane.Project);
            Insert(obj);
            Log("已导入  ·  " + Path.GetFileName(path) + "  ·  初始缩放 " + factor.ToString("0.####"));
        }
        catch (Exception ex) { Report(ex); }
    }

    void ExportImage()
    {
        var output = gameScreen.IsVisible && (gameView || !screen.IsVisible) ? gameBitmap : frameBitmap;
        if (output == null) return;
        var dlg = new SaveFileDialog { FileName = scene.Name + ".png", DefaultExt = ".png", Filter = "PNG 图片|*.png" };
        if (dlg.ShowDialog(this) != true) return;
        try { WritePng(output, dlg.FileName); Log("图片已保存  ·  " + dlg.FileName); }
        catch (Exception ex) { Report(ex); }
    }

    static void WritePng(BitmapSource source, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    void Insert(GameObject o, GameObject? parent = null)
    {
        Remember(); gameView = false; folded = false;
        string name = o.Name;
        int suffix = 1;
        while (scene.Objects.Any(v => v.Name == o.Name)) o.Name = name + " (" + (suffix++) + ")";
        scene.Objects.Add(o);
        if (parent != null) scene.Reparent(o, parent, keepWorld: false);
        selected = o; filter.Text = ""; RevealSelected();
        SetTool(2); RefreshAll(); Log("已添加  ·  " + o.Name);
    }

    void AlignCamera()
    {
        Remember(); MainCamera.Position = camera.Position; MainCamera.Rotation = new(camera.Pitch / GameObject.Rad, camera.Yaw / GameObject.Rad, 0);
        Select(MainCamera); Log("游戏摄像机已对齐场景视角");
    }
    void Duplicate()
    {
        if (DuplicateSelection()) return;
        if (selected.Source is World.Light or World.Camera) { Log("当前版本支持一个主摄像机和一个平行光"); return; }
        Remember();
        selected = scene.DuplicateTree(selected);
        selected.TrySetWorldPosition(selected.WorldPosition + new Vector3(.55f, 0, 0));
        filter.Text = ""; RevealSelected(); SetTool(2); RefreshAll();
        Log("已复制  ·  " + selected.Name);
    }
    void DeleteSelected()
    {
        if (DeleteSelection()) return;
        if (selected.Source is World.Light or World.Camera) { Log("主摄像机和平行光不可删除"); return; }
        Remember(); Log("已删除  ·  " + selected.Name);
        var parent = selected.Parent;
        scene.RemoveTree(selected); selected = parent ?? Light; RefreshAll();
    }
    void ShowObject(GameObject obj)
    {
        if (obj.Source == World.Camera) { Log("主摄像机始终启用"); return; }
        Remember(); obj.Enabled = !obj.Enabled; RebuildHierarchy(); RebuildInspector();
    }
    Scene? beforePlay;
    int beforeSelection;
    PlaySession? session;
    readonly GameSurface gameSurface = new();
    void EndGame()
    {
        session?.Dispose(); session = null; gameSurface.Dispose();
    }
    void BeginGame()
    {
        EndGame();
        scene = beforePlay!.Clone(); selected = scene.Objects[beforeSelection]; sceneTime = 0;
        if (playbackSaves != null || args.Contains("--check"))
            foreach (var keeper in scene.Objects.SelectMany(o=>o.Components).OfType<CuiGuang.Gameplay.AdventureComponent>())
                keeper.UseSaveDirectory(playbackSaves ?? Path.GetFullPath("work/check/saves"));
        session = new(scene);
        gameSurface.Bind(session, ProjectRoot);
        session.SceneChanged += () =>
        {
            if (!scene.Objects.Contains(selected)) selected = MainCamera;
            gameSurface.Bind(session, ProjectRoot);
            RevealSelected();
            RefreshAll();
        };
        session.Start(scripts, ProjectRoot);
    }
    void TogglePlay()
    {
        ActivatePage(null);
        if (!playing)
        {
            if (preferences.ClearOnPlay) ClearConsole();
            beforePlay = scene; beforeSelection = scene.Objects.IndexOf(selected);
            try { BeginGame(); }
            catch (Exception ex) { EndGame(); scene = beforePlay; selected = scene.Objects[beforeSelection]; beforePlay = null; Report(ex); return; }
            Log("预览运行中  ·  退出时还原场景");
        }
        else
        {
            EndGame();
            EndTape();
            scene = beforePlay!; selected = scene.Objects[beforeSelection]; beforePlay = null;
            Log("预览已停止，场景已还原");
        }
        paused = false; playing = !playing; SetView(playing); RevealSelected(); RefreshAll();
    }
    void RefreshAll()
    {
        UpdateToolbar(); RebuildHierarchy(); RebuildInspector(); RebuildAssets();
    }
    void PausePreview()
    {
        if (!playing) return;
        paused = !paused;
        UpdateToolbar();
    }
    void StepPreview()
    {
        if (!playing) return;
        paused = true;
        Advance(1f / 60);
        UpdateToolbar();
    }
    void Shortcuts(object sender, KeyEventArgs e)
    {
        DocumentKeys(FocusedPage, e);
        if (e.Handled || activePage != null) return;
        if (e.Key == Key.Escape && dockDrag != null) { EndDockDrag(); e.Handled = true; return; }
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (Keyboard.FocusedElement is TextBox field)
        {
            if (e.Key == Key.Escape && field == hierarchyRenameBox) return;
            if (e.Key == Key.Escape) { Keyboard.ClearFocus(); e.Handled = true; return; }
            if (!(ctrl && e.Key == Key.S)) return;
            screen.Focus();
        }
        if (mouseAction == "fly")
        {
            if (e.Key is Key.W or Key.A or Key.S or Key.D or Key.Q or Key.E) moved = true;
            return;
        }
        if (e.IsRepeat) return;
        if (gameView && playing && !ctrl && e.Key is not (Key.Escape or Key.F11 or Key.F12 or Key.F8 or Key.F6) && !(e.Key == Key.Space && shift)) return;
        if (EditorShortcut(e)) { e.Handled = true; return; }
        var pressed = e.Key == Key.System ? e.SystemKey : e.Key;
        Action? action = ctrl ? pressed switch
        {
            Key.N when Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) => () => CreateSceneObject("empty", selected),
            Key.N when shift => () => CreateSceneObject("empty"),
            Key.A when shift => OpenComponentPicker,
            Key.N => () => Reset(false),
            Key.O => () => OpenScene(),
            Key.S => () => Save(shift),
            Key.D => Duplicate,
            Key.I => () => Import(),
            Key.P when Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) => StepPreview,
            Key.P when shift => PausePreview,
            Key.P => PlayWithScripts,
            Key.F when shift => AlignCamera,
            Key.Z => () => History(shift),
            Key.Y => () => History(true),
            _ => null
        } : e.Key switch
        {
            Key.V => () => SetTool(0),
            Key.Q => () => SetTool(1),
            Key.W => () => SetTool(2),
            Key.E => () => SetTool(3),
            Key.R => () => SetTool(4),
            Key.G => ToggleGrid,
            Key.F => FocusObject,
            Key.Home => Home,
            Key.Delete => DeleteSelected,
            Key.Space when shift => Expand,
            Key.Escape when playing => TogglePlay,
            Key.Escape when expanded => Expand,
            Key.Escape when gameView => () => SetView(false),
            Key.F1 => Help,
            Key.F6 => () => _ = CompileScripts(),
            Key.F8 => OpenProfiler,
            Key.F2 => RenameSelected,
            Key.F11 => Maximize,
            Key.F12 => ExportImage,
            _ => null
        };
        if (action != null) { e.Handled = true; action(); }
    }
}
