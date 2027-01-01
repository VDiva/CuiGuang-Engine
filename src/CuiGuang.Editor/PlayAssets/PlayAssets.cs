using System.IO;
using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using CuiGuang.PlayKit;
using CuiGuang.PlayKit.Animation;
using CuiGuang.PlayKit.Effects;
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
        if (asset.Panel is EffectsPanel particles) particles.ScenePreviewSource = () => PreviewSelection();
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
        var view = new PlayViewport { Child = host };
        return asset.Panel is EffectsPanel fx
            ? new EditorPage(view, asset.Dirty, asset.Save, asset.Dispose, fx.Undo, fx.Redo)
            : new EditorPage(view, asset.Dirty, asset.Save, asset.Dispose);
    }

    void ApplyPlayAsset(ProjectAsset item, GameObject target)
    {
        switch (item.Extension)
        {
            case ".cgfx":
                ParticleAsset.Apply(item.Path, target);
                break;
            case ".cganim":
                SceneAssetApplication.ApplyMotion(item, target);
                break;
            default: throw new NotSupportedException("此资源可双击编辑，不能直接放置在场景中。");
        }
    }

}
