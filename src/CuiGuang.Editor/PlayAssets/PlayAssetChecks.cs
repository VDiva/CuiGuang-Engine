using System.IO;
using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;

namespace CuiGuang.Editor;

partial class Studio
{
    void CheckPlayAssets(string dir)
    {
        var folder = Directory.CreateDirectory(Path.Combine(dir, "PlayAssets-" + Guid.NewGuid().ToString("N")[..8]));
        foreach (var kind in assetKinds.Where(x => x.Family == AssetFamily.Play))
        {
            string initial = Path.Combine(folder.FullName, kind.Label + kind.Extension);
            string renamed = Path.Combine(folder.FullName, "编辑后" + kind.Extension);
            CreatePlayAsset(initial);
            var item = new ProjectAsset(Guid.NewGuid().ToString("N"), initial, false, 0, new FileInfo(initial).Length);
            using (var page = EditPlayAsset(item))
            {
                page.Content.Measure(new Size(960, 560));
                page.Content.Arrange(new Rect(0, 0, 960, 560));
                if (page.Dirty()) throw new InvalidDataException("新建资源未编辑却已标记修改 " + kind.Label);
                if (page.Content is PlayViewport { Child: ContentControl { Content: EffectsPanel panel } })
                {
                    panel.ShowPreset(1);
                    if (!page.Dirty()) throw new InvalidDataException("更改粒子预设后未标记修改。");
                }
                File.Move(initial, renamed);
                page.Save(renamed);
                if (page.Dirty() || File.Exists(initial)) throw new InvalidDataException("资源改名后保存失败 " + kind.Label);
            }
            item = item with { Path = renamed };
            using var reopened = EditPlayAsset(item);
            if (reopened.Dirty()) throw new InvalidDataException("资源重新打开失败 " + kind.Label);
            var target = new GameObject(kind.Label);
            if (item.Extension == ".cgfx")
            {
                ApplyPlayAsset(item, target);
                ApplyPlayAsset(item, target);
                if (target.Components.OfType<ParticlesComponent>().Single().Rate <= 0)
                    throw new InvalidDataException("没有应用粒子发射器。");
            }
            if (item.Extension == ".cganim")
            {
                ApplyPlayAsset(item, target);
                var world = World.Create(false);
                world.Objects.Add(target);
                var scenePath = Path.Combine(folder.FullName, "动作场景.cgs");
                SceneFile.Save(world, scenePath);
                target = SceneFile.Load(scenePath).Objects.Last();
                var animator = target.Get<AnimatorComponent>() ?? throw new InvalidDataException("没有生成动画组件。");
                var before = target.Meshes.Select(m => m.Vertices[0].Position).ToArray();
                animator.Start(target);
                animator.Update(target, .1f);
                if (animator.State != 0 || before.SequenceEqual(target.Meshes.Select(m => m.Vertices[0].Position)))
                    throw new InvalidDataException("烘焙动作未驱动角色。");
            }
        }
    }
}
