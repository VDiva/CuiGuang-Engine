using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelView
{
    internal int GuideDrawingCount()
    {
        var group = new DrawingGroup();
        using (var dc = group.Open()) DrawHints(dc);
        return group.Children.Count;
    }
}

internal sealed partial class ModelStudio
{
    // Run with the animated demo arm. Its base stays fixed throughout the clip.
    void CheckRigOverlay()
    {
        var joint = view.Project(model.Bones[0].Head);
        int shown = view.GuideDrawingCount(), start = frame, selected = view.Bone;
        long initial = version;
        if (!rigToggle.IsVisible || view.PickBone(joint) != 0)
            throw new InvalidDataException("骨骼显示时应能选取底座。");

        TogglePlay();
        rigToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Seek(start + 1);
        Begin(joint, MouseButton.Left, false);
        Move(new Point(joint.X + 35, joint.Y));
        Finish(false);
        if (view.RigVisible || view.PickBone(joint) != -1 || view.GuideDrawingCount() >= shown ||
            !Playing || view.Bone != selected || version != initial)
            throw new InvalidDataException("隐藏骨骼时应继续播放，且不能拾取或拖动骨骼。");

        Stop();
        Scrub(start);
        rigToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (view.PickBone(joint) != 0 || view.GuideDrawingCount() != shown || version != initial)
            throw new InvalidDataException("恢复骨骼显示时未还原拾取和轮廓。");
        Console.WriteLine("PASS rig overlay visibility, picking and uninterrupted playback");
    }
}
