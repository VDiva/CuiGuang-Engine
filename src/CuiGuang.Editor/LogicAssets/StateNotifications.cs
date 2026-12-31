using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class LogicForm
{
    sealed partial class StateView
    {
        void AddNotification(int clip, float seconds)
        {
            if (clip < 0) return;
            form.Change(() =>
            {
                selected = clip;
                transition = null;
                State.Markers.Add(new(clip, seconds, "OnAnimationEvent"));
            });
            Layout(true);
            inspector.ScrollToEnd();
        }

        void MoveNotification(int index, float seconds)
        {
            if (model == null || (uint)index >= State.Markers.Count) return;
            var marker = State.Markers[index];
            if (marker.Clip != displayed) return;
            float time = Math.Clamp(seconds, 0, model.Animator.Length);
            if (time != marker.Time)
                form.Change(() =>
                {
                    selected = displayed;
                    transition = null;
                    State.Markers[index] = marker with { Time = time };
                });
            SeekTo(time / model.Animator.Length);
        }

        void DrawNotifications(double width, double duration)
        {
            var lane = new Border { Background = B("#27292D"), Height = 27, Width = ruler.ActualWidth };
            Canvas.SetTop(lane, 37);
            ruler.Children.Add(lane);
            var visible = State.Markers.Select((item, index) => (item, index))
                .Where(p => p.item.Clip == displayed && p.item.Time >= 0 && p.item.Time <= duration)
                .OrderBy(p => p.item.Time).ToArray();
            if (visible.Length == 0)
            {
                var help = Text("通知轨    ·    双击添加动画事件", Muted, 11);
                Canvas.SetLeft(help, 12);
                Canvas.SetTop(help, 42);
                ruler.Children.Add(help);
                return;
            }
            for (int k = 0; k < visible.Length; k++)
            {
                var (item, index) = visible[k];
                double x = 10 + item.Time * width / duration;
                double next = k + 1 == visible.Length ? width + 20 : 10 + visible[k + 1].item.Time * width / duration;
                double available = Math.Max(0, next - x - 17);
                var title = Text(item.Function, Gold, 11);
                title.MaxWidth = available;
                title.TextTrimming = TextTrimming.CharacterEllipsis;
                var marker = new Polygon { Fill = B(Gold), Points = [new(7, 0), new(14, 7), new(7, 14), new(0, 7)] };
                var grip = new Border { Child = Row(marker, title.Margin(3)), Cursor = Cursors.SizeWE, Background = B("#0127292D"),
                    Height = 26, ToolTip = $"{item.Function}    {item.Time:0.###} 秒    ·    拖动调整，右键编辑或移除" };
                Canvas.SetLeft(grip, x - 7);
                Canvas.SetTop(grip, 37);
                ruler.Children.Add(grip);
                double grab = 0;
                float time = item.Time;
                grip.MouseLeftButtonDown += (_, e) =>
                {
                    e.Handled = true;
                    running = false;
                    Playback();
                    grab = e.GetPosition(ruler).X - x;
                    grip.CaptureMouse();
                    SeekTo((float)(item.Time / duration));
                    marker.Fill = B(Green);
                };
                grip.MouseMove += (_, e) =>
                {
                    if (!grip.IsMouseCaptured) return;
                    double t = Math.Clamp((e.GetPosition(ruler).X - grab - 10) / width, 0, 1);
                    time = (float)(t * duration);
                    Canvas.SetLeft(grip, 3 + t * width);
                    SeekTo((float)t);
                };
                grip.MouseLeftButtonUp += (_, e) =>
                {
                    if (!grip.IsMouseCaptured) return;
                    e.Handled = true;
                    grip.ReleaseMouseCapture();
                    MoveNotification(index, time);
                };
                grip.LostMouseCapture += (_, _) =>
                {
                    marker.Fill = B(Gold);
                    Canvas.SetLeft(grip, x - 7);
                };
                grip.MouseRightButtonDown += (_, e) =>
                {
                    e.Handled = true;
                    Menu(grip, ("编辑通知", "", () => { Select(item.Clip); inspector.ScrollToEnd(); }),
                        ("删除 " + item.Function, "", () => form.Change(() => State.Markers.RemoveAt(index))));
                };
            }
        }
    }
}
