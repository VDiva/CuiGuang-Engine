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
                    page.Undo!();
                    if (page.Dirty()) throw new InvalidDataException("粒子文档撤销未恢复初始状态。");
                    page.Redo!();
                    if (!page.Dirty()) throw new InvalidDataException("粒子文档重做未恢复修改。");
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
                // The explosion preset emits bursts, so its continuous rate is zero.
                // Verify that every output visible in the editor also spawns in the scene.
                var emitter = target.Components.OfType<ParticlesComponent>().Single();
                var expected = FxSampler.At(FxPresets.Create(1), .25f).Select(p => p.Layer).Order().ToArray();
                var simulation = new SceneParticles();
                simulation.Step(new Scene(), .25f, target);
                if (emitter.Graph == null || expected.Length == 0 ||
                    !simulation.Items.Select(p => p.Layer).Order().SequenceEqual(expected))
                    throw new InvalidDataException("场景中的爆发粒子与编辑器预览不一致。");

                var vortex = FxPresets.Create(6);
                vortex.WriteFile(renamed, true);
                ApplyPlayAsset(item, target);
                var world = World.Create(false);
                world.Objects.Add(target);
                var path = Path.Combine(folder.FullName, "特效场景.cgs");
                SceneFile.Save(world, path);
                var restored = SceneFile.Load(path).Objects.Last();
                simulation.Reset();
                simulation.Step(new Scene(), .75f, restored);
                var preview = FxSampler.At(vortex, .75f).ToArray();
                if (preview.Length == 0 || simulation.Items.Count != preview.Length ||
                    preview.Where((p, i) => p.Position() != simulation.Items[i].Position ||
                        p.Position(p.Output.Tail) != simulation.Items[i].Tail).Any())
                    throw new InvalidDataException("重载场景后，更新模块的粒子位置与预览不一致。");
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
