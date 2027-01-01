using System.Globalization;
using System.Numerics;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CuiGuang.Editor;
using SharpGLTF.Schema2;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    Action<ModelPose>? refreshTransform;

    void TransformTracks()
    {
        int bone = view.Bone;
        var initial = model.SamplePose(frame);
        void Change(bool scale, Vector3 value) => Edit(() =>
        {
            var pose = model.SamplePose(frame);
            (scale ? pose.Scales : pose.Translations)[bone] = value;
            model.SetPose(frame, pose);
        }, $"已记录第 {frame} 帧的局部{(scale ? "缩放" : "位移")}。");

        var position = VectorEditor("局部位移", initial.Translations[bone], v => Change(false, v));
        var size = VectorEditor("局部缩放", initial.Scales[bone], v => Change(true, v));
        refreshTransform = pose =>
        {
            void RefreshValues(TextBox[] boxes, Vector3 vector)
            {
                if (boxes.Any(box => box.IsKeyboardFocused)) return;
                for (int i = 0; i < 3; ++i) boxes[i].Text = vector[i].ToString("G7", CultureInfo.InvariantCulture);
            }
            RefreshValues(position, pose.Translations[bone]);
            RefreshValues(size, pose.Scales[bone]);
        };

        Section(inspector, "轨道插值");
        var row = new UniformGrid { Columns = 3 };
        inspector.Children.Add(row);
        Selector(PropertyPath.translation, "位移");
        Selector(PropertyPath.rotation, "旋转");
        Selector(PropertyPath.scale, "缩放");

        void Selector(PropertyPath path, string label)
        {
            AnimationInterpolationMode[] modes =
                [AnimationInterpolationMode.STEP, AnimationInterpolationMode.LINEAR, AnimationInterpolationMode.CUBICSPLINE];
            var mode = CurrentAction.Tracks.GetValueOrDefault((bone, path))?.Mode ?? AnimationInterpolationMode.LINEAR;
            var selector = new ComboBox
            {
                ItemsSource = new[] { "阶梯", "线性", "三次" }, SelectedIndex = Array.IndexOf(modes, mode),
                Margin = new(2), ToolTip = label + "插值方式。三次样条保留导入切线，新关键帧默认平滑缓入缓出。"
            };
            selector.SelectionChanged += (_, _) =>
            {
                if (selector.SelectedIndex < 0) return;
                var selected = modes[selector.SelectedIndex];
                Guard(() => Edit(() => CurrentAction.Track(bone, path).Mode = selected, $"已更新{label}插值。"));
            };
            row.Children.Add(Below(Text(label, Soft, 11).Margin(4, 0), selector));
        }
    }
}
