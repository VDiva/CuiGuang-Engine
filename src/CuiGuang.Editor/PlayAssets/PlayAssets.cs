using System.IO;
using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using CuiGuang.PlayKit;
using CuiGuang.PlayKit.Animation;
using SharpGLTF.Schema2;
using AssetType = CuiGuang.PlayKit.AssetType;

namespace CuiGuang.Editor;

partial class Studio
{
    static AssetType PlayType(string path) => AssetType.Find(Path.GetExtension(path))
        ?? throw new InvalidDataException("无法识别此资源类型。");

    static void CreatePlayAsset(string path) => PlayType(path).CreateNew(path);

    // The document's ScrollViewer measures with infinity. Size the panel from the actual
    // viewport instead, so a long inspector scrolls independently of the 3D preview.
    sealed class PlayViewport : Decorator
    {
        protected override Size MeasureOverride(Size constraint)
        {
            Child.Measure(RenderSize);
            return default;
        }
        protected override Size ArrangeOverride(Size bounds)
        {
            Child.Measure(bounds);
            return base.ArrangeOverride(bounds);
        }
    }

    EditorPage EditPlayAsset(ProjectAsset item)
    {
        var asset = PlayType(item.Path).Edit(item.Path);
        if (asset.Panel is Workshop campaign) campaign.CanPlay = () => session == null;
        if (asset.Panel is SettingsPanel) asset.Panel.MaxWidth = 760;
        var host = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Content = asset.Panel,
            Focusable = false
        };
        AssetContent.Configure(host);
        return new EditorPage(new PlayViewport { Child = host }, asset.Dirty, asset.Save, asset.Dispose);
    }

    void ApplyPlayAsset(ProjectAsset item, GameObject target)
    {
        switch (item.Extension)
        {
            case ".cgfx":
                ParticleAsset.Apply(item.Path, target);
                break;
            case ".cganim":
                ApplyMotion(item, target);
                break;
            default: throw new NotSupportedException("此资源可双击编辑，不能直接放置在场景中。");
        }
    }

    static void ApplyMotion(ProjectAsset item, GameObject target)
    {
        var (bytes, clip) = AnimationPanel.ReadPlayback(item.Path);
        // Parse the embedded GLB in memory before using the engine importer. This rejects
        // external references and uses exactly the same mesh order as a regular model import.
        var model = ModelRoot.ParseGLB(new ArraySegment<byte>(bytes));
        if ((uint)clip >= model.LogicalAnimations.Count) throw new InvalidDataException("找不到所选动画片段。");
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".glb");
        GameObject imported;
        try
        {
            model.SaveGLB(path);
            imported = LoadModel(path);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
        bool empty = target.Meshes.Count == 0;
        bool ownModel = target.AssetLinks.GetValueOrDefault(item.Extension) == item.Id && target.AssetId == "";
        if (!empty && !ownModel && (imported.Meshes.Count != target.Meshes.Count ||
            imported.Meshes.Where((mesh, index) => mesh.Vertices.Length != target.Meshes[index].Vertices.Length ||
                !mesh.Indices.AsSpan().SequenceEqual(target.Meshes[index].Indices)).Any()))
            throw new InvalidOperationException("动画与目标模型不匹配。请拖到空白处创建角色，或选择对应的 GLB 模型。");

        if (empty || ownModel)
        {
            target.Meshes.Clear();
            target.Meshes.AddRange(imported.Meshes);
            target.Source = imported.Source;
            if (target.MaterialId == "") target.MaterialSlots = imported.MaterialSlots;
            if (empty) target.Scale = imported.Scale;
        }
        var animator = target.Components.OfType<AnimatorComponent>().FirstOrDefault()
            ?? target.Add(new AnimatorComponent());
        animator.Data = imported.Get<AnimatorComponent>()!.Data;
        animator.ReadClips(model);
        animator.Enabled = true;
        animator.Clip = clip;
    }
}
