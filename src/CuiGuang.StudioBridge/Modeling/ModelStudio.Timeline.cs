using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Editor;
using PropertyPath = SharpGLTF.Schema2.PropertyPath;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    enum TimeGesture { None, Scrub, ShiftFrames, Select, Pan, Curve, Event, Expression }
    sealed class TimelineInk(Action<DrawingContext> draw) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc) => draw(dc);
    }

    readonly HashSet<int> frameSelection = [];
    ModelAction? timelineOwner, keyClipboard;
    TimelineInk ink = null!;
    StackPanel timeTools = null!;
    Button curveButton = null!;
    TextBlock selectionText = null!;
    TimeGesture timeGesture;
    Point timeOrigin;
    int timeStart, timeDelta, selectionAnchor = -1;
    double firstVisible, visibleSpan, panStart;
    int previousEnd;
    bool curves;
    PropertyPath curvePath = PropertyPath.translation;
    int curveAxis;
    float graphMinimum, graphMaximum, graphDragValue;
    ModelActionEvent? draggedEvent;
    string? draggedShape;
    bool FullTimeline => stage == Stage.Pose && model.Bones.Count != 0;
    double Gutter => FullTimeline ? 110 : 16;
    double Pixels => Math.Max(1, timeline.ActualWidth - Gutter - 16) / Math.Max(1, visibleSpan);
    double TimeX(double f) => Gutter + (f - firstVisible) * Pixels;
    int TimeAt(double x) => Math.Clamp((int)Math.Round(firstVisible + (x - Gutter) / Pixels), 0, endFrame);
    int CurveBone => Math.Clamp(view.Bone, 0, Math.Max(0, model.Bones.Count - 1));
    float CurveValue(ModelPose pose) => ModelAction.Component(pose, CurveBone, curvePath)[curveAxis];
    double ValueY(float value) => 145 - 70 * (value - graphMinimum) / (graphMaximum - graphMinimum);
    string CurveLabel => (curvePath switch
    {
        PropertyPath.translation => "位移", PropertyPath.rotation => "旋转", _ => "缩放"
    }) + "  " + "XYZW"[curveAxis];

    void ResetTimeline()
    {
        ClearSimulation();
        ResetChoreography();
        ReleaseEventPreview();
        timelineOwner = keyClipboard = null;
        frameSelection.Clear();
        selectionAnchor = -1;
        curveCache = default;
        cachedCurve = null;
        previousPlaybackFrame = -1;
        motionTab = 0;
        timeGesture = TimeGesture.None;
        curves = onion = useIk = false;
        firstVisible = visibleSpan = 0;
        selectedPose = 0;
        layerIndex = -1;
        selectedExpression = null;
    }

    void RefreshTimeline()
    {
        if (ink == null) return;
        if (!ReferenceEquals(timelineOwner, CurrentAction))
        {
            frameSelection.Clear();
            timelineOwner = CurrentAction;
            selectionAnchor = -1;
            firstVisible = 0;
            visibleSpan = endFrame;
        }
        if (visibleSpan == previousEnd && firstVisible == 0) visibleSpan = endFrame;
        previousEnd = endFrame;
        if (selectedExpression == null) selectedExpression = CurrentAction.Expressions.Keys.FirstOrDefault();
        frameSelection.RemoveWhere(k => !model.Keys.ContainsKey(k));
        if (visibleSpan <= 0 || !FullTimeline) visibleSpan = endFrame;
        visibleSpan = Math.Min(visibleSpan, endFrame);
        if (Playing && (frame < firstVisible || frame > firstVisible + visibleSpan))
            firstVisible = frame;
        firstVisible = Math.Clamp(firstVisible, 0, Math.Max(0, endFrame - visibleSpan));
        timeline.Height = FullTimeline ? 156 : 50;
        timelinePanel.Height = timeline.Height + 39;
        timeTools.Visibility = FullTimeline ? Visibility.Visible : Visibility.Collapsed;
        string title = curves ? "返回轨道" : "曲线";
        if (curveButton.Content is not TextBlock label || label.Text != title)
            curveButton.Content = Text(title, Blue);
        selectionText.Text = $"{frameSelection.Count} 帧";
        ink.Width = timeline.ActualWidth;
        ink.Height = timeline.Height;
        ink.InvalidateVisual();
    }

    void BindTimeline(Panel transport)
    {
        ink = new TimelineInk(DrawTimeline) { IsHitTestVisible = false };
        timeline.Children.Add(ink);
        timeline.Focusable = true;
        timeline.AllowDrop = true;
        timeline.DragOver += (_, e) =>
        {
            e.Effects = !busy && FullTimeline && projectRoot != null && e.Data.GetDataPresent(DataFormats.FileDrop)
                ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        timeline.Drop += (_, e) =>
        {
            e.Handled = true;
            e.Effects = DragDropEffects.None;
            Guard(() =>
            {
                if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: 1 } files)
                    throw new InvalidOperationException("每次请拖入一个音效或特效文件。");
                DropTimelineAsset(files[0], e.GetPosition(timeline).X);
                e.Effects = DragDropEffects.Copy;
            });
        };
        timeline.ToolTip = "拖动刻度定位  ·  Ctrl 多选  ·  Shift 选择区间  ·  拖动关键帧移动  ·  滚轮缩放  ·  中键平移";
        curveButton = Wrap("曲线", () => { curves = !curves; motionTab = 0; RefreshPanel(); });
        selectionText = Text("", SelectedGold, 11);
        timeTools = Row(Line(), curveButton, Wrap("全览", () => { firstVisible = 0; visibleSpan = endFrame; RefreshTimeline(); }),
            Wrap("复制", CopySelected), Wrap("粘贴", PasteSelected), Wrap("删选中", DeleteSelected),
            selectionText.Margin(5, 0));
        transport.Children.Add(timeTools);
        timeline.SizeChanged += (_, _) => RefreshTimeline();
        timeline.MouseWheel += (_, e) =>
        {
            if (!FullTimeline) return;
            e.Handled = true;
            var x = e.GetPosition(timeline).X;
            double anchor = firstVisible + (x - Gutter) / Pixels;
            visibleSpan = Math.Clamp(visibleSpan * (e.Delta < 0 ? 1.3 : 1 / 1.3), Math.Min(4, endFrame), endFrame);
            firstVisible = anchor - (x - Gutter) / Pixels;
            RefreshTimeline();
        };
        timeline.MouseDown += (_, e) => Guard(() => BeginTime(e.GetPosition(timeline), e.ChangedButton, e.ClickCount));
        timeline.MouseMove += (_, e) =>
        {
            if (timeline.IsMouseCaptured) Guard(() => MoveTime(e.GetPosition(timeline)));
        };
        timeline.MouseUp += (_, _) => { if (timeline.IsMouseCaptured) Guard(() => FinishTime(false)); };
        timeline.LostMouseCapture += (_, _) => { if (timeGesture != TimeGesture.None) FinishTime(true); };
    }

    void DropTimelineAsset(string path, double x)
    {
        if (!FullTimeline || projectRoot == null)
            throw new InvalidOperationException("请从项目中打开带骨骼的模型，再拖入音效或特效。");
        string file = Path.GetFullPath(path);
        string relative = Path.GetRelativePath(projectRoot, file).Replace('\\','/');
        if (!Core.AnimatorComponent.IsClipAsset(relative) || !File.Exists(file))
            throw new InvalidOperationException("只能使用当前项目 Assets 内的音效文件或 .cgfx 特效。");
        for (var current = file; current != null && !current.Equals(projectRoot, StringComparison.OrdinalIgnoreCase);
             current = Path.GetDirectoryName(current))
            if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("事件资源不能引用链接目录或链接文件。");
        int at = TimeAt(x);
        string label = Path.GetFileNameWithoutExtension(file);
        if (label.Length > 96) label = label[..96];
        Edit(() =>
        {
            if (model.Keys.Count == 0) model.SetPose(0, model.SamplePose(0));
            CurrentAction.Events.Add(new(at, label, relative));
            frame = at;
            motionTab = 1;
        }, $"已在第 {at} 帧添加资源事件    {relative}");
    }

    void BeginTime(Point pt, MouseButton button, int clicks)
    {
        if (timeGesture != TimeGesture.None || timeline.ActualWidth <= 32) return;
        Stop();
        timeline.Focus();
        timeOrigin = pt;
        timeStart = TimeAt(pt.X);
        timeDelta = 0;
        if (button == MouseButton.Middle)
        {
            timeGesture = TimeGesture.Pan;
            panStart = firstVisible;
        }
        else if (button == MouseButton.Left)
        {
            if (!FullTimeline || pt.Y < 20)
            {
                Scrub(timeStart);
                timeGesture = TimeGesture.Scrub;
            }
            else if (pt.X < Gutter)
            {
                if (pt.Y >= 60 && pt.Y < 126)
                {
                    if (curves) curveAxis = (curveAxis + 1) % (curvePath == PropertyPath.rotation ? 4 : 3);
                    else
                    {
                        curvePath = pt.Y < 82 ? PropertyPath.translation : pt.Y < 104 ? PropertyPath.rotation : PropertyPath.scale;
                        curveAxis = 0;
                        curves = true;
                    }
                    motionTab = 0;
                    RefreshPanel();
                }
                return;
            }
            else if (pt.Y < 40)
            {
                draggedEvent = CurrentAction.Events.MinBy(e => Math.Abs(TimeX(e.Frame) - pt.X));
                if (draggedEvent != null && Math.Abs(TimeX(draggedEvent.Frame) - pt.X) < 8)
                {
                    timeStart = draggedEvent.Frame;
                    Scrub(timeStart);
                    Tell($"事件  ·  {draggedEvent.Name}  ·  第 {timeStart} 帧  {draggedEvent.Asset}");
                    timeGesture = TimeGesture.Event;
                }
                else
                {
                    Scrub(timeStart);
                    if (clicks == 2) AddEvent();
                    return;
                }
            }
            else if (!curves && pt.Y >= 126 && selectedExpression != null &&
                CurrentAction.Expressions.TryGetValue(selectedExpression, out var shape) && shape.Count != 0)
            {
                int key = shape.Keys.MinBy(k => Math.Abs(TimeX(k) - pt.X));
                if (Math.Abs(TimeX(key) - pt.X) > 7) { Scrub(timeStart); return; }
                draggedShape = selectedExpression;
                timeStart = key;
                graphDragValue = shape[key];
                timeGesture = TimeGesture.Expression;
                Scrub(key);
                Tell($"{selectedExpression}  ·  强度 {graphDragValue:0.###}");
            }
            else
            {
                var keys = pt.Y < 60 ? CurrentAction.Frames :
                    CurrentAction.ChannelFrames(CurveBone, curves ? curvePath : pt.Y < 82 ? PropertyPath.translation :
                        pt.Y < 104 ? PropertyPath.rotation : PropertyPath.scale);
                int nearest = keys.Length == 0 ? -1 : keys.MinBy(k => Math.Abs(TimeX(k) - pt.X));
                bool hit = nearest >= 0 && Math.Abs(TimeX(nearest) - pt.X) <= 7;
                bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
                bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                if (curves && pt.Y >= 60 && hit && Math.Abs(ValueY(CurveValue(CurrentAction.At(nearest))) - pt.Y) < 8)
                {
                    timeStart = nearest;
                    graphDragValue = CurveValue(CurrentAction.At(nearest));
                    Scrub(nearest);
                    timeGesture = TimeGesture.Curve;
                }
                else if (hit && (pt.Y < 60 || !curves && pt.Y < 126))
                {
                    timeStart = nearest;
                    if (shift && selectionAnchor >= 0) SelectBetween(selectionAnchor, nearest);
                    else if (ctrl && !frameSelection.Add(nearest)) frameSelection.Remove(nearest);
                    else if (!ctrl && !frameSelection.Contains(nearest))
                    {
                        frameSelection.Clear();
                        frameSelection.Add(nearest);
                    }
                    if (!shift) selectionAnchor = nearest;
                    Scrub(nearest);
                    if (!frameSelection.Contains(nearest)) return;
                    timeGesture = TimeGesture.ShiftFrames;
                }
                else if (shift)
                {
                    timeGesture = TimeGesture.Select;
                    SelectBetween(timeStart, timeStart);
                }
                else
                {
                    if (!ctrl) frameSelection.Clear();
                    Scrub(timeStart);
                    timeGesture = TimeGesture.Scrub;
                }
            }
        }
        if (timeGesture != TimeGesture.None) timeline.CaptureMouse();
    }

    void SelectBetween(int a, int b)
    {
        frameSelection.Clear();
        foreach (int k in CurrentAction.Frames)
            if (k >= Math.Min(a,b) && k <= Math.Max(a,b)) frameSelection.Add(k);
        RefreshTimeline();
    }

    void MoveTime(Point pt)
    {
        int at = TimeAt(pt.X);
        timeDelta = at - timeStart;
        switch (timeGesture)
        {
            case TimeGesture.Pan: firstVisible = panStart - (pt.X - timeOrigin.X) / Pixels; break;
            case TimeGesture.Scrub: Scrub(at); return;
            case TimeGesture.Select: SelectBetween(timeStart, at); return;
            case TimeGesture.Expression:
                graphDragValue = Math.Clamp(CurrentAction.Expressions[draggedShape!][timeStart] +
                    (float)(timeOrigin.Y - pt.Y) / 60, 0, 1);
                Tell($"{draggedShape}  ·  第 {at} 帧  ·  强度 {graphDragValue:0.###}");
                break;
            case TimeGesture.Curve:
                graphDragValue = CurveValue(CurrentAction.At(timeStart)) + (float)((timeOrigin.Y - pt.Y) / 70) * (graphMaximum - graphMinimum);
                if (curvePath == PropertyPath.rotation) graphDragValue = Math.Clamp(graphDragValue, -1, 1);
                break;
        }
        RefreshTimeline();
    }

    void FinishTime(bool cancel)
    {
        var mode = timeGesture;
        timeGesture = TimeGesture.None;
        timeline.ReleaseMouseCapture();
        RefreshTimeline();
        if (cancel) return;
        if (mode == TimeGesture.ShiftFrames && timeDelta != 0 && frameSelection.Count > 0)
            MoveSelected(frameSelection.Min() + timeDelta, 1);
        else if (mode == TimeGesture.Curve && graphDragValue != CurveValue(CurrentAction.At(timeStart)))
            Edit(() => SetCurveValue(graphDragValue), "已修改曲线关键帧。");
        else if (mode == TimeGesture.Expression && draggedShape is { } name &&
            (timeDelta != 0 || graphDragValue != CurrentAction.Expressions[name][timeStart]))
            Edit(() =>
            {
                var keys = CurrentAction.Expressions[name];
                if (timeDelta != 0 && keys.ContainsKey(timeStart + timeDelta))
                    throw new InvalidOperationException("目标位置已有表情强度键。");
                keys.Remove(timeStart);
                frame = timeStart + timeDelta;
                keys[frame] = graphDragValue;
            }, "已修改表情强度键。");
        else if (mode == TimeGesture.Event && draggedEvent is { } ev && timeDelta != 0)
            Edit(() =>
            {
                int i = CurrentAction.Events.IndexOf(ev);
                CurrentAction.Events[i] = ev with { Frame = timeStart + timeDelta };
                frame = timeStart + timeDelta;
            }, "已移动事件。");
    }

    void SetCurveValue(float value)
    {
        var pose = model.SamplePose(frame);
        var v = ModelAction.Component(pose, CurveBone, curvePath);
        v[curveAxis] = value;
        if (curvePath == PropertyPath.rotation) pose.Rotations[CurveBone] = v.AsQuaternion();
        else (curvePath == PropertyPath.translation ? pose.Translations : pose.Scales)[CurveBone] = v.AsVector3();
        model.SetPose(frame, pose);
        CurrentAction.Track(CurveBone, curvePath).Insert(frame);
    }

    bool TimelineShortcut(KeyEventArgs e, bool ctrl)
    {
        Action? action = (ctrl, e.Key) switch
        {
            (true, Key.C) => CopySelected,
            (true, Key.V) => PasteSelected,
            (true, Key.A) => () => SelectBetween(0, endFrame),
            (false, Key.Delete) when frameSelection.Count > 0 => DeleteSelected,
            (false, Key.Escape) => () => { FinishTime(true); frameSelection.Clear(); RefreshTimeline(); },
            _ => null
        };
        if (action == null) return false;
        e.Handled = true;
        Guard(action);
        return true;
    }

    HashSet<int> SelectedFrames()
    {
        if (frameSelection.Count > 0) return [..frameSelection];
        if (model.Keys.ContainsKey(frame)) return [frame];
        throw new InvalidOperationException("请在时间轴选择关键帧。");
    }
    void CopySelected()
    {
        keyClipboard = CurrentAction.CopyFrames(SelectedFrames());
        Tell($"已复制 {keyClipboard.Keys.Count} 个关键帧。将播放头移至空白处再粘贴。");
    }
    void PasteSelected() => TransferKeys(keyClipboard ?? throw new InvalidOperationException("请先复制时间轴关键帧。"), frame, 1, false);
    void MoveSelected(int start, double factor) => TransferKeys(CurrentAction.CopyFrames(SelectedFrames()), start, factor, true);
    void TransferKeys(ModelAction block, int start, double factor, bool move)
    {
        if (move && start == block.Frames[0] && factor == 1) return;
        Edit(() =>
        {
            var keys = CurrentAction.PasteFrames(block, start, factor, move, model.Bones.Count);
            frameSelection.Clear();
            frameSelection.UnionWith(keys);
            selectionAnchor = frame = keys[0];
            visibleSpan = Math.Max(visibleSpan, keys[^1] - firstVisible);
        }, $"已{(move ? "调整" : "粘贴")} {block.Keys.Count} 个关键帧。");
    }
    void DeleteSelected()
    {
        var selected = SelectedFrames();
        Edit(() => CurrentAction.DeleteFrames(selected), $"已删除 {selected.Count} 个关键帧。");
    }
}
