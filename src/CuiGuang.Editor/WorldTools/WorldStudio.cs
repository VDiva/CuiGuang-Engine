using CuiGuang.Core;

namespace CuiGuang.Editor;

partial class Studio
{
    void OpenWorldTools()
    {
        var context = lockedObject ?? selected;
        GameObject? root = context;
        while (root != null && !root.Components.OfType<WorldKitComponent>().Any()) root = root.Parent;
        ShowInlinePage(".cgworld", root ?? context, "世界草图", () =>
        {
            var plan = root?.Components.OfType<WorldKitComponent>().FirstOrDefault()?.Plan ?? WorldPlan.Generate(73);
            var sky = root == null ? null : scene.ChildrenOf(root)
                .SelectMany(o => o.Components.OfType<ClimateComponent>()).FirstOrDefault();
            EditorPage? page = null;
            page = WorldPage(root?.Name ?? "新建草图", new(plan, sky), draft =>
            {
                // Build and validate first. Only the final commit creates an undo record.
                var apply = WorldBuilder.Prepare(scene, draft.Plan, draft.Sky, root);
                Remember();
                root = apply();
                if (documents.FirstOrDefault(d => d.Page == page) is { } document) document.Owner = root;
                FocusWorld(root);
            });
            return page;
        });
    }

    EditorPage WorldPage(string title, WorldAsset asset, Action<WorldAsset>? apply = null) =>
        new WorldDesigner(title, asset, draft =>
        {
            if (playing) { Log("请先停止运行，再创建场景。"); return; }
            var next = WorldBuilder.CreateScene(draft.Plan, draft.Sky);
            if (!CanDiscard()) return;
            ReplaceScene(next, null);
            dirty = true;
            FocusWorld(scene.Objects.First(o => o.Get<WorldKitComponent>() != null));
        }).Document(apply);

    void FocusWorld(GameObject root)
    {
        selected = root;
        filter.Text = ""; lockedObject = null; folded = false;
        EditorSelectionChanged(selected); RevealSelected(); RefreshAll();
        camera.Orthographic = false;
        camera.Look(0, -.58f);
        camera.Position = selected.WorldPosition - camera.Forward * 42;
        SetView(false);
    }

    void CheckWorldTools()
    {
        using var page = WorldPage("测试草图", new(new WorldPlan()));
        ((WorldDesigner)page.Content).CheckTools();
        if (!page.Dirty()) throw new InvalidOperationException("世界草图缺少修改标记。");
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".cgworld");
        try
        {
            page.Save(path);
            if (page.Dirty() || WorldAsset.Load(path).Plan.Lines.Count == 0)
                throw new InvalidOperationException("世界草图未写回资源。");
            page.Undo!();
            if (!page.Dirty()) throw new InvalidOperationException("世界草图撤销错误。");
            page.Redo!();
            if (page.Dirty()) throw new InvalidOperationException("世界草图重做错误。");
        }
        finally { System.IO.File.Delete(path); }
    }
}
