using System.Diagnostics;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.Rendering;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed class TimelinePanel : CreativePanel
{
    static readonly string[] Channels = ["位置 X", "位置 Y", "位置 Z", "旋转 X", "旋转 Y", "旋转 Z", "缩放 X", "缩放 Y", "缩放 Z"];
    static readonly string[] Axes = ["#F58778", "#8FD693", "#86B0FF"];
    readonly Scene scene, preview, destination;
    readonly GameObject target;
    readonly TimelineAsset? asset;
    readonly int initial, primary;
    readonly FlyCamera view;
    readonly bool software;
    readonly Dictionary<int, TimelineComponent> drafts = [];
    readonly HashSet<int> modified = [], committed = [];
    readonly Canvas graph = new() { Background = B(Ink), ClipToBounds = true, Cursor = Cursors.Cross };
    readonly TextBlock stamp = Text("", Cyan, 13, true);
    readonly TextBlock legend = Text("", Soft, 11);
    readonly Image shot = new() { Stretch = Stretch.Uniform };
    readonly StackPanel lanes = new();
    readonly List<System.Windows.Shapes.Line> playheads = [];
    readonly Button motion;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(48) };
    readonly Stopwatch clock = new();
    readonly System.Windows.Shapes.Line cursor = new() { Stroke = B(Accent), StrokeThickness = 1.5, IsHitTestVisible = false };
    Renderer? device;
    int editing;
    TrackChannel channel;
    float seconds, from, lo, hi;
    bool drag, previewError;
    CurveKey? moving;
    TimelineComponent Sequence => drafts[editing];
    AnimationCurve? Curve => Sequence.Tracks.GetValueOrDefault(channel);
    CurveKey? KeyHere => Curve?.Keys.Find(k => k.Seconds == seconds);
    GameObject Original => scene.Objects[editing];
    float Value => Curve?.At(seconds, TimelineComponent.Read(Original, channel)) ?? TimelineComponent.Read(Original, channel);
    bool IsCamera => editing == primary;
    double X(float t) => 66 + t / Sequence.Duration * Math.Max(1, graph.ActualWidth - 86);
    double Y(float v) => 15 + (hi - v) / (hi - lo) * Math.Max(1, graph.ActualHeight - 52);
    float SecondsAt(double x) => MathF.Round(Math.Clamp((float)((x - 66) / Math.Max(1, graph.ActualWidth - 86)), 0, 1) * Sequence.Duration, 3);
    float ValueAt(double y) => MathF.Round(hi - Math.Clamp((float)((y - 15) / Math.Max(1, graph.ActualHeight - 52)), 0, 1) * (hi - lo), 3);

    public TimelinePanel(Scene source, GameObject owner, FlyCamera camera, bool useSoftware, TimelineAsset? file = null)
        : base("时间轴与运镜", "clock", "单击定位  ·  双击插入关键帧  ·  拖动关键帧调整时间与数值  ·  右键删除")
    {
        destination = source; target = owner; asset = file;
        scene = source.Clone(); view = camera; software = useSoftware;
        initial = source.Objects.IndexOf(owner); primary = scene.Objects.FindIndex(o => o.Source == World.Camera);
        if (file != null)
        {
            if (owner.Source is World.Camera or World.Light || initial < 0)
                initial = scene.Objects.FindIndex(o => o.Meshes.Count > 0 && o.Source is not (World.Camera or World.Light));
            if (initial < 0)
            {
                initial = scene.Objects.Count;
                scene.Objects.Add(World.Primitive("立方体"));
            }
            // The selected scene only provides a preview. Never import its unrelated animation into the asset.
            foreach (int i in new[] { initial, primary }) scene.Objects[i].Components.RemoveAll(c => c is TimelineComponent);
            if (file.Subject != null) scene.Objects[initial].Add(file.Subject);
            if (file.Camera != null) scene.Objects[primary].Add(file.Camera);
        }
        preview = scene.Clone();
        foreach (int i in new[] { initial, primary })
        {
            var old = scene.Objects[i].Components.OfType<TimelineComponent>().FirstOrDefault();
            var clip = old == null ? new TimelineComponent() : (TimelineComponent)old.Clone();
            clip.Duration = Math.Clamp(clip.Duration, .01f, 86400);
            drafts[i] = clip;
        }
        stamp.Width = 111;
        motion = Tool("play", "播放或暂停曲线", Play, 34);
        Tools.Children.Add(motion);
        Tools.Children.Add(Tool("stop", "回到起点", () => Seek(0)));
        Tools.Children.Add(stamp.Margin(6));
        Tools.Children.Add(Line());
        Tools.Children.Add(Btn("记录姿态", "用当前对象的原始变换写入九条通道", Capture));
        Tools.Children.Add(Btn("记录视角", "将场景视角写入主摄像机的位置和俯仰、偏航通道", CaptureCamera));
        Tools.Children.Add(Line());
        if (initial != primary) Tools.Children.Add(Btn("所选对象", "编辑选中对象", () => Switch(initial)));
        Tools.Children.Add(Btn("主摄像机", "切换到摄像机轨道", () => Switch(primary)));
        var templates = Btn(Caption("plus", "动作预设", Cyan), "为对应通道创建一组关键帧", () => { });
        templates.Click += (_, _) => Menu(templates,
            ("上下浮动", "覆盖位置 Y", () => Preset(TrackChannel.PositionY)),
            ("旋转一周", "覆盖旋转 Y", () => Preset(TrackChannel.Yaw)),
            ("呼吸缩放", "覆盖缩放 XYZ", () => Preset(TrackChannel.ScaleX)));
        Tools.Children.Add(templates);
        var top = new Grid();
        var rail = Box(Scroll(lanes.Margin(6)), "#1D2128"); rail.Width = 182;
        top.Children.Add(Docked(rail, null, Box(shot, "#101216")));
        Stage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(55, GridUnitType.Star) });
        Stage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(45, GridUnitType.Star) });
        Stage.Children.Add(top);
        var curveEditor = Below(Box(legend.Margin(14), Header, 32), graph);
        Grid.SetRow(curveEditor, 1); Stage.Children.Add(curveEditor);
        graph.SizeChanged += (_, _) => DrawCurve(true);
        graph.MouseLeftButtonDown += Press;
        graph.MouseMove += Move;
        graph.MouseLeftButtonUp += (_, _) => { if (drag) graph.ReleaseMouseCapture(); };
        graph.LostMouseCapture += (_, _) => { drag = false; moving = null; Checkpoint(); Refresh(); };
        graph.MouseRightButtonDown += (_, e) =>
        {
            if (Hit(e.GetPosition(graph)) is { } key) { Pause(); Curve!.Keys.Remove(key); Changed(); }
        };
        Loaded += (_, _) => RenderShot();
        Unloaded += (_, _) => Pause();
        timer.Tick += (_, _) =>
        {
            var time = from + (float)clock.Elapsed.TotalSeconds;
            if (time >= Sequence.Duration && !Sequence.Loop) { Seek(Sequence.Duration); return; }
            seconds = time % Sequence.Duration;
            ShowFrame();
        };
        Switch(file is { Subject: null, Camera: not null } ? primary : initial);
    }

    void Switch(int index)
    {
        Pause();
        editing = index;
        seconds = Math.Min(seconds, Sequence.Duration);
        channel = Sequence.Tracks.FirstOrDefault(t => t.Value.Keys.Count > 0).Key;
        Refresh();
    }

    void Capture()
    {
        Pause(); Sequence.Capture(Original, seconds); Changed();
    }

    void Preset(TrackChannel choice)
    {
        Pause(); channel = choice;
        int count = choice == TrackChannel.ScaleX ? 3 : 1;
        for (int axis = 0; axis < count; axis++)
        {
            var ch = (TrackChannel)((int)choice + axis);
            var keys = Sequence.Track(ch);
            float v = TimelineComponent.Read(Original, ch);
            keys.Keys.Clear();
            if (choice == TrackChannel.Yaw)
            {
                keys.Put(new(0, v, CurveMode.Linear));
                keys.Put(new(Sequence.Duration, v + 360));
            }
            else
            {
                keys.Put(new(0, v));
                keys.Put(new(Sequence.Duration / 2, count == 3 ? v * 1.25f : v + .8f));
                keys.Put(new(Sequence.Duration, v));
            }
        }
        seconds = Sequence.Duration / 2;
        Changed();
    }

    void CaptureCamera()
    {
        if (!IsCamera) Switch(primary);
        Pause();
        for (int i = 0; i < 3; i++) Sequence.Track((TrackChannel)i).Put(new(seconds, view.Position[i]));
        Sequence.Track(TrackChannel.Pitch).Put(new(seconds, view.Pitch / GameObject.Rad));
        Sequence.Track(TrackChannel.Yaw).Put(new(seconds, view.Yaw / GameObject.Rad));
        Sequence.Rig = CameraRig.Keyframes;
        Changed();
    }

    void Pause()
    {
        timer.Stop(); clock.Stop();
        motion.Content = Icon("play", Cyan);
        Inspector.IsEnabled = true;
    }

    void Play()
    {
        if (timer.IsEnabled) { Pause(); Refresh(); return; }
        from = seconds >= Sequence.Duration ? 0 : seconds;
        clock.Restart(); timer.Start();
        motion.Content = Icon("pause", Cyan);
        Inspector.IsEnabled = false;
    }

    void Seek(float time)
    {
        Pause();
        seconds = Math.Clamp(time, 0, Sequence.Duration);
        Refresh();
    }

    void Changed()
    {
        modified.Add(editing);
        Checkpoint();
        Refresh();
    }

    void Refresh()
    {
        Document.Text = (asset == null ? "" : "预览    /    ") + Original.Name + "    /    " + (IsCamera ? "游戏镜头" : "场景视角");
        Status();
        lanes.Children.Clear(); playheads.Clear();
        for (int i = 0; i < Channels.Length; i++)
        {
            var ch = (TrackChannel)i;
            var curve = Sequence.Tracks.GetValueOrDefault(ch);
            var count = curve?.Keys.Count ?? 0;
            var timeline = new Canvas { Width = 72, Height = 18, Background = Brushes.Transparent };
            Stroke(timeline, 0, 9, 72, 9, "#515C67");
            if (curve != null)
                foreach (var key in curve.Keys.Where(k => k.Seconds <= Sequence.Duration))
                {
                    var point = new Rectangle { Width = 5, Height = 5, Fill = B(Axes[i % 3]),
                        RenderTransformOrigin = new(.5,.5), RenderTransform = new RotateTransform(45) };
                    At(timeline, point, 72 * key.Seconds / Sequence.Duration - 2.5, 6.5);
                }
            var head = new System.Windows.Shapes.Line { Y1 = 0, Y2 = 18, Stroke = B(Accent), StrokeThickness = 1 };
            playheads.Add(head); timeline.Children.Add(head);
            timeline.PreviewMouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                float t = (float)(e.GetPosition(timeline).X / 72) * Sequence.Duration;
                channel = ch;
                var nearest = curve?.Keys.MinBy(k => Math.Abs(k.Seconds - t));
                Seek(nearest != null && Math.Abs(nearest.Seconds - t) < Sequence.Duration / 15 ? nearest.Seconds : t);
            };
            var label = Docked(Text(Channels[i], Axes[i % 3]), Text(count == 0 ? "—" : count.ToString(), count == 0 ? Muted : Accent, 11), timeline);
            var btn = Btn(label, "", () => { Pause(); channel = ch; Refresh(); });
            btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            btn.Background = B(channel == ch ? "#374451" : "#1D2128");
            lanes.Children.Add(btn.Margin(0, 1));
        }
        Inspector.Children.Clear();
        Section("播放设置");
        Field("时长 / 秒", Number(Sequence.Duration, n =>
        {
            Sequence.Duration = n; seconds = Math.Min(seconds, n); Changed();
        }, .05f, 86400));
        Inspector.Children.Add(Toggle("循环播放", Sequence.Loop, value => { Sequence.Loop = value; modified.Add(editing); }).Margin(0, 4));
        Section(Channels[(int)channel] + "   /   关键帧");
        Field("时间 / 秒", Number(seconds, n => Seek(n), 0, Sequence.Duration));
        var k = KeyHere;
        Field("数值", Number(Value, n => { Sequence.Track(channel).Put((k ?? new(seconds, n)) with { Value = n }); Changed(); }));
        if (k == null)
        {
            Inspector.Children.Add(Btn(Caption("plus", "在此添加关键帧", Accent), "", () =>
            {
                Sequence.Track(channel).Put(new(seconds, Value)); Changed();
            }));
        }
        else
        {
            void Put(CurveKey key) { Sequence.Track(channel).Put(key); Changed(); }
            Field("向右插值", Choice(["缓入缓出", "线性", "保持", "自由切线"], (int)k.Mode, i => Put(k with { Mode = (CurveMode)i })));
            Field("入切线", Number(k.InSlope, n => Put(k with { InSlope = n })));
            Field("出切线", Number(k.OutSlope, n => Put(k with { Mode = CurveMode.Hermite, OutSlope = n })));
            Inspector.Children.Add(Btn("删除此关键帧", "", () => { Curve!.Keys.Remove(k); Changed(); }));
        }
        if (IsCamera)
        {
            Section("摄影机约束");
            Field("运镜", Choice(["关键帧", "始终注视", "跟随目标", "环绕目标"], (int)Sequence.Rig, i => { Sequence.Rig = (CameraRig)i; Changed(); }));
            if (Sequence.Rig != CameraRig.Keyframes)
            {
                Field("目标名称", Entry(Sequence.Target, n => { Sequence.Target = n; Changed(); }));
                if (initial != primary)
                    Inspector.Children.Add(Btn("使用所选对象", scene.Objects[initial].Name, () => { Sequence.Target = scene.Objects[initial].Name; Changed(); }));
                if (Sequence.Rig is CameraRig.Follow or CameraRig.Orbit)
                    for (int j = 0; j < 3; j++)
                    {
                        int i = j;
                        Field("偏移 " + "XYZ"[i], Number(Sequence.Offset[i], v =>
                        {
                            var offset = Sequence.Offset; offset[i] = v; Sequence.Offset = offset; Changed();
                        }));
                    }
                if (Sequence.Rig == CameraRig.Orbit)
                    Field("环绕角度", Number(Sequence.OrbitDegrees, n => { Sequence.OrbitDegrees = n; Changed(); }));
                if (scene.Objects.Count(o => o.Name == Sequence.Target && o != Original) != 1)
                    Error("请指定场景中唯一的目标名称。");
            }
            if (Original.Get<CameraFollowComponent>() != null)
                Inspector.Children.Add(Text("应用将停用原跟随摄像机组件", Accent, 11).Margin(0, 6));
        }
        DrawCurve(true); ShowFrame();
    }

    void ShowFrame()
    {
        stamp.Text = $"{seconds:0.00}  /  {Sequence.Duration:0.##} s";
        cursor.X1 = cursor.X2 = X(seconds);
        foreach (var head in playheads) head.X1 = head.X2 = seconds / Sequence.Duration * 72;
        legend.Text = $"{Channels[(int)channel]}    {F(Value)}       ·       {Curve?.Keys.Count ?? 0} 个关键帧";
        RenderShot();
    }

    void RenderShot()
    {
        if (!IsLoaded || previewError) return;
        try
        {
            device ??= new Renderer(software);
            void Sample(int index)
            {
                GameObject original = scene.Objects[index], obj = preview.Objects[index];
                var track = drafts.GetValueOrDefault(index) ?? original.Get<TimelineComponent>();
                if (track == null) return;
                obj.Position = original.Position; obj.Rotation = original.Rotation; obj.Scale = original.Scale;
                float t = track.Loop && track.Duration > 0 && seconds > track.Duration ? seconds % track.Duration : seconds;
                track.Sample(obj, t, preview);
            }
            for (int i = 0; i < preview.Objects.Count; i++) if (i != primary) Sample(i);
            Sample(primary);
            var lens = view;
            if (IsCamera) { lens = new(); lens.Match(preview.Objects[primary]); }
            var sun = preview.Objects.Single(o => o.Source == World.Light);
            var frame = new RenderFrame(480, 270, lens.View, lens.Projection(16f / 9), lens.Position, World.Sun(sun),
                sun.Enabled ? preview.SunIntensity : 0, seconds, false, false, false, null);
            var data = device.Render(preview, frame);
            shot.Source = BitmapSource.Create(480, 270, 96, 96, PixelFormats.Bgra32, null, data, 480 * 4);
        }
        catch (Exception ex)
        {
            previewError = true;
            Error("无法预览镜头  ·  " + ex.Message);
        }
    }

    void DrawCurve(bool fit)
    {
        graph.Children.Clear();
        if (graph.ActualHeight < 60 || graph.ActualWidth < 160) return;
        if (fit)
        {
            var samples = Enumerable.Range(0, 101).Select(i => Curve?.At(Sequence.Duration * i / 100, Value) ?? Value)
                .Concat(Curve?.Keys.Where(k => k.Seconds <= Sequence.Duration).Select(k => k.Value) ?? []).ToArray();
            float margin = Math.Max(1, (samples.Max() - samples.Min()) * .16f);
            lo = samples.Min() - margin; hi = samples.Max() + margin;
        }
        for (int i = 0; i <= 8; i++)
        {
            float time = Sequence.Duration * i / 8;
            Stroke(graph, X(time), Y(hi), X(time), Y(lo), "#30363F");
            At(graph, Text(time.ToString("0.##"), Soft, 10), X(time) - 13, Y(lo) + 8);
        }
        for (int i = 0; i <= 4; i++)
        {
            float n = lo + (hi - lo) * i / 4;
            Stroke(graph, X(0), Y(n), X(Sequence.Duration), Y(n), "#30363F");
            At(graph, Text(n.ToString("0.##"), Muted, 10), 9, Y(n) - 7);
        }
        var line = new Polyline { Stroke = B(Axes[(int)channel % 3]), StrokeThickness = 2, IsHitTestVisible = false };
        float fallback = TimelineComponent.Read(Original, channel);
        for (int i = 0; i <= 420; i++)
        {
            float time = Sequence.Duration * i / 420;
            line.Points.Add(new Point(X(time), Y(Curve?.At(time, fallback) ?? fallback)));
        }
        graph.Children.Add(line);
        cursor.X1 = cursor.X2 = X(seconds); cursor.Y1 = Y(hi); cursor.Y2 = Y(lo) + 4;
        graph.Children.Add(cursor);
        if (Curve == null) return;
        foreach (var k in Curve.Keys)
        {
            if (k.Seconds > Sequence.Duration) continue;
            At(graph, new Rectangle { Width = 10, Height = 10, Fill = B(k.Seconds == seconds ? Accent : Cyan),
                Stroke = B(Ink), RenderTransformOrigin = new(.5, .5), RenderTransform = new RotateTransform(45),
                ToolTip = F(k.Seconds) + " s    " + F(k.Value), Cursor = Cursors.SizeAll }, X(k.Seconds) - 5, Y(k.Value) - 5);
        }
    }

    CurveKey? Hit(Point p) => Curve?.Keys.Find(k => Math.Abs(X(k.Seconds) - p.X) <= 8 && Math.Abs(Y(k.Value) - p.Y) <= 8);

    void Press(object sender, MouseButtonEventArgs e)
    {
        Pause();
        Point p = e.GetPosition(graph);
        moving = Hit(p);
        seconds = moving?.Seconds ?? SecondsAt(p.X);
        if (e.ClickCount == 2 && moving == null)
        {
            Sequence.Track(channel).Put(new(seconds, ValueAt(p.Y))); Changed(); return;
        }
        drag = graph.CaptureMouse();
        ShowFrame();
    }

    void Move(object sender, MouseEventArgs e)
    {
        if (!drag) return;
        Point p = e.GetPosition(graph);
        var t = SecondsAt(p.X);
        if (moving != null)
        {
            var keys = Curve!.Keys;
            int index = keys.IndexOf(moving);
            if (index < 0) return;
            if (index > 0) t = Math.Max(t, MathF.BitIncrement(keys[index - 1].Seconds));
            if (index + 1 < keys.Count) t = Math.Min(t, MathF.BitDecrement(keys[index + 1].Seconds));
            keys[index] = moving = moving with { Seconds = t, Value = ValueAt(p.Y) };
            modified.Add(editing);
            DrawCurve(false);
        }
        seconds = t; ShowFrame();
    }

    sealed record State(Dictionary<int, TimelineComponent> Drafts, HashSet<int> Modified);
    protected override string Snapshot() => Pack(new State(drafts, modified));
    protected override void Restore(string state)
    {
        var restored = Unpack<State>(state);
        drafts.Clear();
        foreach (var pair in restored.Drafts) drafts.Add(pair.Key, pair.Value);
        modified.Clear(); modified.UnionWith(restored.Modified);
        Pause(); seconds = Math.Min(seconds, Sequence.Duration);
        Refresh();
    }

    TimelineAsset Export(bool toFile)
    {
        Pause();
        bool includeSubject = initial != primary && (modified.Contains(initial) || toFile && (asset?.Subject != null || asset == null));
        bool includeCamera = modified.Contains(primary) || toFile && (asset?.Camera != null || initial == primary);
        // Editing only the camera in a fresh file must not replace the selected object's own animation.
        if (includeCamera && !modified.Contains(initial) && drafts[initial].Tracks.Count == 0 && modified.Contains(primary))
            includeSubject = false;
        TimelineComponent? Track(int index, bool include)
        {
            if (!include) return null;
            var clip = (TimelineComponent)drafts[index].Clone();
            if (modified.Contains(index)) clip.Enabled = true;
            return clip;
        }
        return new(Track(initial, includeSubject), Track(primary, includeCamera));
    }

    protected override void SaveFile(string path) => Export(true).Save(path);
    public override Action Prepare()
    {
        Pause();
        var apply = modified.Count == 0 ? null : Export(false).Prepare(destination, target);
        var restore = committed.Except(modified).ToArray();
        return () =>
        {
            // Undo can cross a previous Save. Restore slots removed by the undo from the original scene snapshot.
            foreach (int i in restore)
            {
                var live = i == primary ? destination.Objects.Single(o => o.Source == World.Camera) : target;
                var original = scene.Objects[i];
                int slot = live.Components.FindIndex(c => c is TimelineComponent);
                if (original.Components.OfType<TimelineComponent>().FirstOrDefault() is { } clip)
                {
                    if (slot >= 0) live.Components[slot] = clip.Clone(); else live.Add(clip.Clone());
                }
                else if (slot >= 0) live.Components.RemoveAt(slot);
                if (i == primary && original.Get<CameraFollowComponent>() != null &&
                    live.Components.OfType<CameraFollowComponent>().FirstOrDefault() is { } follow) follow.Enabled = true;
            }
            apply?.Invoke();
            committed.Clear(); committed.UnionWith(modified);
        };
    }

    public override void Exercise()
    {
        Capture(); Preset(TrackChannel.PositionY);
        if (Sequence.Tracks.Count != 9 || Value != Original.Position.Y + .8f || graph.Children.Count == 0)
            throw new InvalidOperationException("曲线编辑器测试失败。");
    }

    public override void Dispose()
    {
        Pause(); device?.Dispose(); device = null;
    }
}
