using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    void OpenBuiltinModel(GameObject model)
    {
        if (documents.Find(d => d.Builtin == model) is { } previous) { ActivatePage(previous); return; }
        var copy = model.Clone();
        copy.Position = default; copy.Enabled = true;
        var display = new Scene(); display.Objects.Add(copy);
        var view = InspectGeometry(() => (display, copy), out _);
        AddDocument(new Document(".model", model.Name, new EditorPage(view, () => false, _ => { }), null, null)
        {
            Writable = false, Builtin = model,
            Place = () => { ActivatePage(null); SpawnModel(model, null); }
        });
    }

    void OpenBuiltinMaterial(Swatch paint)
    {
        if (documents.Find(d => ReferenceEquals(d.Builtin, paint)) is { } previous) { ActivatePage(previous); return; }
        var sample = primitives[1].Clone();
        paint.Apply(sample);
        var draft = new GraphPanel(MaterialAsset.Capture(sample), paint.Name);
        AddDocument(new Document(".cgmat", paint.Name, draft.Page(), null, null) { Builtin = paint });
    }

    void ShowInlinePage(string extension, GameObject target, string title, Func<EditorPage> create)
    {
        string? id = extension is ".cgmat" or ".cgmi" ? target.MaterialId : target.AssetLinks.GetValueOrDefault(extension);
        if (project?.Find(id) is { } asset && (asset.Extension == extension || extension == ".cgmat" && asset.Extension == ".cgmi"))
        {
            UseResource(asset); return;
        }
        var existing = documents.Find(d => d.Owner == target && d.Extension == extension);
        if (existing != null) { ActivatePage(existing); return; }
        ProjectAction(() => AddDocument(new(extension, title, create(), null, target)));
    }

    void OpenResourcePage(ProjectAsset item, int line = 0)
    {
        if (MediaPreview.Supports(item.Path)) { ShowMediaPreview(item); return; }
        var found = documents.Find(x => x.Asset?.Id == item.Id);
        if (found == null)
        {
            var type = AssetKindOf(item.Extension);
            var page = type == null ? PreviewFile(item) : EditAsset(type, item);
            found = new(item.Extension, type?.Label ?? "文件预览", page, item, null)
            { Writable = !page.ReadOnly && (type != null || IsTextFile(item)), AnimationSource = animationSource };
            AddDocument(found);
        }
        else ActivatePage(found);
        if (line > 0) found.Page.GoToLine?.Invoke(line);
    }

    void AddDocument(Document d)
    {
        var left = Row();
        if (d.Place != null) left.Children.Add(Btn(Caption("plus", "添加到场景", Accent), "", d.Place));
        if (d.Page.ReadOnly)
            left.Children.Add(Btn("只读 · 另存为副本", "原始工作簿将保留", () => SaveAsAsset(d)));
        if (d.Writable)
        {
            if (d.Builtin == null) left.Children.Add(Btn(Caption("save", "保存"), "保存当前标签  Ctrl+S", () => SaveDocument(d)));
            left.Children.Add(Btn(d.Owner == null ? "另存为" : "另存为资源", "在当前项目目录新建副本  Ctrl+Shift+S", () => SaveAsAsset(d)));
            if (d.Page.Undo != null) left.Children.Add(Tool("undo", "撤销  Ctrl+Z", () => d.Page.Undo?.Invoke()));
            if (d.Page.Redo != null) left.Children.Add(Tool("redo", "重做  Ctrl+Y", () => d.Page.Redo?.Invoke()));
        }
        if (d.Asset != null)
        {
            if (SupportsPlacement(d.Asset))
                left.Children.Add(Btn(Caption("plus", PlacementLabel(d.Asset), Accent), "使用已保存的资源", () => ProjectAction(() =>
                {
                    if (d.Page.Dirty() && !SaveDocument(d)) return;
                    ApplyToScene(CurrentFile(d), selected);
                })));
            left.Children.Add(Tool("target", "定位到项目目录", () => ProjectAction(() =>
            {
                var file = CurrentFile(d);
                BrowseFolder(Path.GetDirectoryName(file.Path)!);
                ShowPane(Pane.Project);
            })));
        }
        left.Children.Add(Line());
        var right = Row(Tool("panels", "与另一标签并排", () => SplitPage(d)), Tool("expand", "浮动 / 停靠", () => FloatPage(d)),
            Tool("close", "关闭标签  Ctrl+W", () => ClosePage(d)));
        var bar = Box(Docked(left, right, d.Caption), Header, 36);
        d.View = new ScrollViewer { Content = DocumentContent(d.Extension,d.Page), HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        d.View.SizeChanged += (_, _) => ScaleDocument(d.View);
        d.Frame = Below(bar, d.View);
        d.Frame.ClipToBounds = true;
        documents.Add(d); ActivatePage(d);
    }

    static FrameworkElement DocumentContent(string extension,EditorPage editor)
    {
        var page = editor.Content;
        // Keep the graph and preview in view. Only the details and node list scroll.
        bool graph = extension is ".cgstate" or ".cgbp";
        if (page is MaterialWorkspace || graph || page.Tag is UiPrefabDesigner) page = new PlayViewport { Child = page };
        page.MinWidth = Math.Max(page.MinWidth, extension switch
        {
            ".cgmat" or ".cgmi" or ".cgfx" => 630,
            ".cgstate" => 260,
            ".cgbp" => 460,
            _ => 920
        });
        page.MinHeight = Math.Max(page.MinHeight, graph ? 210 : 480);
        return page;
    }

    static void ScaleDocument(ScrollViewer view)
    {
        if (view.Content is not FrameworkElement page || view.ActualWidth <= 0) return;
        double scale = Math.Clamp((view.ActualWidth - 2) / page.MinWidth, .70, 1);
        if (page.LayoutTransform is ScaleTransform prior && Math.Abs(prior.ScaleX - scale) < .001) return;
        page.LayoutTransform = new ScaleTransform(scale, scale);
    }

    ProjectAsset CurrentFile(Document d)
    {
        return project?.Find(d.Asset?.Id) is { } file && file.Extension == d.Extension ? file
            : throw new IOException("原资源已移走或类型已改变。请还原原文件或另存为新资源。");
    }

    ProjectAsset FileForUpdate(Document d)
    {
        SyncProject(false);
        var file = CurrentFile(d);
        if (file.Modified != d.Asset!.Modified || file.Size != d.Asset.Size)
            throw new IOException("资源在其他地方已修改。请另存为副本，或关闭标签并重新打开磁盘版本。");
        return file;
    }

    bool SaveDocument(Document d)
    {
        if (!d.Writable) return true;
        if (d.Builtin != null) { SaveAsAsset(d); return !documents.Contains(d); }
        if (playing) { Log("请先停止运行再保存修改。"); return false; }
        try
        {
            Keyboard.ClearFocus();
            if (d.Owner != null)
            {
                if (!scene.Objects.Contains(d.Owner)) throw new InvalidOperationException("场景对象已更改，请将编辑结果另存为资源。");
                d.Page.Save("");
            }
            else
            {
                var file = FileForUpdate(d);
                d.Page.Save(file.Path);
                SyncProject();
                d.Asset = CurrentFile(d);
                AcknowledgeArtSave(d.Asset);
                try { RefreshInstances(d.Asset); }
                catch (Exception ex)
                {
                    UpdateDocumentNames();
                    Log("资源已保存，场景实例更新失败  ·  " + ex.Message);
                    return true;
                }
            }
            UpdateDocumentNames();
            Log("已保存  ·  " + d.Name);
            return true;
        }
        catch (Exception ex) { Report(ex); return false; }
    }

    void SaveAsAsset(Document d)
    {
        if (!d.Writable && !d.Page.ReadOnly) return;
        if (project == null)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { FileName = d.Name, DefaultExt = d.Extension,
                Filter = (AssetKindOf(d.Extension)?.Label ?? "资源") + "|*" + d.Extension };
            if (dialog.ShowDialog(this) == true) ProjectAction(() =>
            {
                d.Page.Save(dialog.FileName);
                ClosePage(d, false);
                Log("已另存为  ·  " + dialog.FileName);
            });
            return;
        }
        if (ProjectNamePrompt("另存为资源", d.Name + "副本", d.Extension) is not string name) return;
        ProjectAction(() =>
        {
            Keyboard.ClearFocus();
            var file = CreateResourceFile(CurrentFolder, name, d.Extension, d.Page.Save);
            // A page can have a private working copy and a saved-state baseline.
            // Switch to a freshly loaded editor for the copy, never retarget that baseline.
            OpenResourcePage(file);
            ClosePage(d, false);
        });
    }

    bool SaveDocuments(bool includeScene)
    {
        foreach (var d in documents.ToArray())
            if (d.Page.Dirty() && !SaveDocument(d)) return false;
        return !includeScene || !dirty || Save();
    }

    bool ConfirmPages(IEnumerable<Document> pages)
    {
        Keyboard.ClearFocus();
        foreach (var d in pages.ToArray())
        {
            if (!d.Page.Dirty()) continue;
            var response = MessageBox.Show(this, "是否保存对「" + d.Name + "」的修改？", "关闭标签",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (response == MessageBoxResult.Cancel || response == MessageBoxResult.Yes && !SaveDocument(d)) return false;
        }
        return true;
    }

    void ClosePage(Document d, bool confirm = true)
    {
        if (confirm && !ConfirmPages([d])) return;
        if (!documents.Remove(d)) return;
        if (partner == d) partner = null;
        if (activePage == d)
        {
            activePage = partner ?? documents.LastOrDefault(x => x.Floating == null);
            partner = null;
        }
        d.Floating?.Close();
        d.Page.Dispose();
        LayoutPages();
    }

    void ClosePages(IEnumerable<Document> pages, bool confirm = true)
    {
        var list = pages.ToArray();
        if (confirm && !ConfirmPages(list)) return;
        foreach (var d in list) ClosePage(d, false);
    }

    Document? FocusedPage => partner?.Frame.IsKeyboardFocusWithin == true ? partner : activePage;

    void DocumentKeys(Document? d, KeyEventArgs e)
    {
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (d != null && e.Key == Key.F6 && d.Extension == ".cs")
        {
            e.Handled = true;
            if (!d.Page.Dirty() || SaveDocument(d)) _ = CompileScripts();
            return;
        }
        if (d != null && e.Key == Key.Escape && playing) { TogglePlay(); e.Handled = true; return; }
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        switch (e.Key)
        {
            case Key.S when d != null:
                if (shift) SaveAsAsset(d); else SaveDocument(d);
                break;
            case Key.W when d != null: ClosePage(d); break;
            case Key.B when !e.IsRepeat && mouseAction.Length == 0:
                if (d == null && Keyboard.FocusedElement is TextBox) screen.Focus();
                OpenSettings(shift ? SettingsPage.Build : SettingsPage.Run);
                break;
            case Key.P when d != null: PlayWithScripts(); break;
            case Key.Space: if (!e.IsRepeat) ToggleDrawer(); break;
            case Key.Tab when documents.Count > 0:
                int n = documents.Count + 1;
                int index = d == null ? 0 : documents.IndexOf(d) + 1;
                index = (index + (shift ? n-1 : 1)) % n;
                ActivatePage(index == 0 ? null : documents[index - 1]); break;
            case Key.Z or Key.Y when d != null && Keyboard.FocusedElement is not TextBox:
                var command = e.Key == Key.Y || shift ? d.Page.Redo : d.Page.Undo;
                if (command == null) return;
                command(); break;
            default: return;
        }
        e.Handled = true;
    }
}
