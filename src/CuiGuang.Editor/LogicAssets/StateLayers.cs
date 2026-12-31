using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class LogicForm
{
    sealed partial class StateView
    {
        bool showLayers;
        AnimationLayer? soloLayer;

        void ShowLayers()
        {
            motionPage = null;
            selected = transition = linking = null;
            showLayers = true;
            Layout(true);
            inspector.ScrollToTop();
            ShowDetails();
            Draw();
        }

        void ApplyPreviewLayers(AnimatorComponent animator)
        {
            animator.Layers.Clear();
            var layers = State.Layers ?? model!.OriginalLayers;
            if (soloLayer != null && !layers.Contains(soloLayer)) soloLayer = null;
            foreach (var layer in layers)
            {
                if ((uint)layer.Clip >= animator.Clips.Length || !float.IsFinite(layer.Speed) ||
                    !float.IsFinite(layer.Weight) || !float.IsFinite(layer.Time)) continue;
                var copy = layer.Clone();
                if (soloLayer != null) copy.Enabled = soloLayer == layer;
                animator.Layers.Add(copy);
            }
        }

        void EditLayers()
        {
            var layers = State.Layers ?? model?.OriginalLayers ?? [];
            Group($"动画分层  ·  {layers.Count}", Tool("plus", "添加叠加动画", () => form.Change(() =>
            {
                State.Layers ??= layers.Select(l => l.Clone()).ToList();
                State.Layers.Add(new() { Clip = NextSample([State.Clip]), Weight = .5f, LocalSpace = true });
            })));
            if (State.Layers == null && layers.Count != 0)
            {
                Note("沿用角色上的分层。复制后可在此控制器中独立编辑。");
                details.Children.Add(Btn("复制角色分层", "将分层保存到控制器", () => form.Change(() =>
                    State.Layers = layers.Select(l => l.Clone()).ToList())).Margin(10));
                return;
            }
            if (layers.Count == 0)
            {
                Note("添加片段，按骨骼遮罩覆盖基础姿态，例如仅叠加上半身动作。");
                return;
            }
            Note("由上到下依次叠加，后层覆盖前层。独显仅影响预览。");
            for (int index = 0; index < layers.Count; index++)
            {
                var layer = layers[index];
                var solo = Btn("独显", "只预览这一层和基础姿态", () =>
                {
                    soloLayer = soloLayer == layer ? null : layer;
                    SyncModel();
                    ShowDetails();
                });
                Highlight(solo, soloLayer == layer);
                Group($"第 {index + 1} 层", Row(solo, form.Controls(layers, layer)));
                Field("状态", Choose(layer.Enabled, new[] { true, false }, b => b ? "启用" : "禁用", v => layer.Enabled = v));
                Field("叠加片段", PickClip(layer.Clip, v => layer.Clip = v));
                Field("混合空间", Choose(layer.LocalSpace, new[] { true, false }, b => b ? "骨骼局部" : "模型空间", v => layer.LocalSpace = v));
                Field("权重 0–1", form.Number(layer.Weight, v => layer.Weight = v, double.NaN));
                Field("播放倍速", form.Number(layer.Speed, v => layer.Speed = v, double.NaN));
                Field("起始秒数", form.Number(layer.Time, v => layer.Time = v, double.NaN));
                Field("播放方式", Choose(layer.Loop, new[] { true, false }, b => b ? "循环" : "单次播放", v => layer.Loop = v));
                EditMask(layer);
            }
        }

        void EditMask(AnimationLayer layer)
        {
            var bones = model?.Animator.BoneHierarchy().ToArray() ?? [];
            var root = form.Input(layer.RootBoneMask ?? "", name => layer.RootBoneMask = name.Length == 0 ? null : name);
            Field("分支根骨", Docked(null, Tool("undo", "清除分支根骨", () => root.Text = ""), root));
            if (bones.Length == 0)
            {
                Field("指定骨骼", form.Input(string.Join(",", layer.BoneMask ?? []), v =>
                    layer.BoneMask = v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet()));
                Note("选择预览模型可使用骨骼树。多个骨骼名以半角逗号分隔。");
                return;
            }
            var tree = new TreeView { Background = B("#191919"), Foreground = B(Fg), BorderThickness = new Thickness(0),
                MaxHeight = 216, MinHeight = 48 };
            ScrollViewer.SetHorizontalScrollBarVisibility(tree, ScrollBarVisibility.Auto);
            var items = new Dictionary<string, TreeViewItem>();
            foreach (var (name, parent) in bones)
            {
                var check = new CheckBox { IsChecked = layer.BoneMask?.Contains(name) == true,
                    Content = Text(name, Fg, 11.5), VerticalContentAlignment = VerticalAlignment.Center,
                    ToolTip = "勾选单根骨骼，或用右侧分支按钮选择它和所有子骨骼" };
                check.Click += (_, _) =>
                {
                    if (check.IsChecked == true) (layer.BoneMask ??= []).Add(name);
                    else layer.BoneMask?.Remove(name);
                    form.history.Changed();
                    form.preview.Child = null;
                    FieldChanged();
                };
                var branch = Tool("tree", "设为分支根骨，包含全部后代", () => root.Text = name, 25);
                var item = new TreeViewItem { Header = Row(check.Margin(3, 1), branch), IsExpanded = true,
                    Foreground = B(Fg), Background = B("#191919") };
                items.Add(name, item);
                (parent == null ? tree.Items : items[parent].Items).Add(item);
            }
            var clear = Btn("清空遮罩", "恢复全身叠加", () => form.Change(() => { layer.RootBoneMask = null; layer.BoneMask = null; }));
            details.Children.Add(Docked(null, clear, Text("骨骼遮罩", Soft, 12)).Margin(11, 3));
            details.Children.Add(tree.Margin(10, 1));
            Note("勾选单根骨骼，或点分支按钮包含其后代。两者取并集，全部留空影响全身。");
        }
    }
}
