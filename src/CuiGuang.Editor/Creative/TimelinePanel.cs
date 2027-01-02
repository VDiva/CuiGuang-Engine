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
    readonly List<System.Windows.Shapes.Line> sequenceHeads = [];
    readonly Dictionary<int,string> bindings = [];
    readonly HashSet<int> proxies = [];
    bool viewThroughCamera;
    float End => drafts.Values.Max(track => track.Duration);
    readonly Button motion;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(48) };
    readonly DispatcherTimer previewPoll = new() { Interval = TimeSpan.FromMilliseconds(8) };
    const int ShotWidth = 480, ShotHeight = 270;
    bool previewVisible, redraw, disposed;
    Window? previewWindow;
    WriteableBitmap? bitmap;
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
        initial = source.Objects.IndexOf(owner); primary = scene.Objects.IndexOf(World.FindMainCamera(scene)!);
        if (primary < 0 || initial < 0) throw new InvalidOperationException("请先在含主摄像机的场景中选择一个对象。");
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
            foreach (var binding in file.Bindings)
            {
                var candidates = scene.Objects.Select((o,i)=>(o,i)).Where(p=>p.i!=initial && p.i!=primary && p.o.Name==binding.Name).ToArray();
                int index = candidates.Length == 1 ? candidates[0].i : scene.Objects.Count;
                if (index == scene.Objects.Count)
                {
                    var proxy = World.Primitive("立方体");
                    proxy.Name = binding.Name;
                    scene.Objects.Add(proxy);
                    proxies.Add(index);
                }
                bindings[index] = binding.Name;
                drafts[index] = (TimelineComponent)binding.Clip.Clone();
            }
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
        Tools.Children.Add(Btn("−帧","前一帧 · 30 fps",()=>Seek((MathF.Round(seconds*30)-1)/30)));
        Tools.Children.Add(Btn("+帧","后一帧 · 30 fps",()=>Seek((MathF.Round(seconds*30)+1)/30)));
        Tools.Children.Add(stamp.Margin(6));
        Tools.Children.Add(Line());
        Tools.Children.Add(Btn("记录姿态", "用当前对象的原始变换写入九条通道", Capture));
        Tools.Children.Add(Btn("记录视角", "将场景视角写入主摄像机的位置和俯仰、偏航通道", CaptureCamera));
        Tools.Children.Add(Line());
        if (initial != primary) Tools.Children.Add(Btn("所选对象", "编辑选中对象", () => Switch(initial)));
        Tools.Children.Add(Btn("主摄像机", "切换到摄像机轨道", () => Switch(primary)));
        var addTrack = Btn(Caption("plus","对象轨道",Accent), "添加场景对象，使用唯一名称绑定", () => {});
        addTrack.Click += (_,_) => PickBinding(addTrack);
        Tools.Children.Add(addTrack);
        Tools.Children.Add(Toggle("锁定镜头",false, enabled => {viewThroughCamera=enabled; Refresh();}));
        var templates = Btn(Caption("plus", "动作预设", Cyan), "为对应通道创建一组关键帧", () => { });
        templates.Click += (_, _) => Menu(templates,
            ("上下浮动", "覆盖位置 Y", () => Preset(TrackChannel.PositionY)),
            ("旋转一周", "覆盖旋转 Y", () => Preset(TrackChannel.Yaw)),
            ("呼吸缩放", "覆盖缩放 XYZ", () => Preset(TrackChannel.ScaleX)));
        Tools.Children.Add(templates);
        var top = new Grid();
        var rail = Box(Scroll(lanes.Margin(6)), Bg); rail.Width = 227;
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
        Loaded += (_, _) =>
        {
            if (disposed) return;
            previewWindow = Window.GetWindow(this);
            if (previewWindow != null) previewWindow.StateChanged += WindowChanged;
            UpdateVisibility();
        };
        IsVisibleChanged += (_, _) => UpdateVisibility();
        Unloaded += (_, _) => { DetachWindow(); Pause(); };
        previewPoll.Tick += (_, _) => PresentShot();
        timer.Tick += (_, _) => AdvancePlayhead();
        Switch(file is { Subject: null, Camera: not null } ? primary : initial);
    }

    void Switch(int index)
    {
        Pause();
        editing = index;
        seconds = Math.Min(seconds, End);
        channel = Sequence.Tracks.FirstOrDefault(t => t.Value.Keys.Count > 0).Key;
        Refresh();
    }

    void PickBinding(Button anchor)
    {
        Pause();
        var names = scene.Objects.ToLookup(o=>o.Name);
        var available = scene.Objects.Select((o,i)=>(o,i)).Where(p=>!drafts.ContainsKey(p.i) && !proxies.Contains(p.i)
            && !string.IsNullOrWhiteSpace(p.o.Name) && names[p.o.Name].Count()==1).ToList();
        if (available.Count==0) { Error("没有可绑定的对象。请确保对象名称唯一。"); return; }
        var menu = new ContextMenu { PlacementTarget=anchor, MaxHeight=430 };
        var filter = new TextBox { Width=224,ToolTip="按名称过滤对象" };
        menu.Items.Add(new MenuItem {Header=filter,StaysOpenOnClick=true});
        void ListMatches()
        {
            while (menu.Items.Count>1) menu.Items.RemoveAt(menu.Items.Count-1);
            foreach (var (o,index) in available.Where(p=>p.o.Name.Contains(filter.Text,StringComparison.OrdinalIgnoreCase)).Take(80))
            {
                var item = new MenuItem { Header=o.Name };
                item.Click+=(_,_)=>AddBinding(index);
                menu.Items.Add(item);
            }
        }
        filter.TextChanged+=(_,_)=>ListMatches();
        menu.Opened+=(_,_)=>filter.Focus();
        ListMatches(); menu.IsOpen=true;
    }

    void AddBinding(int index)
    {
        var obj = scene.Objects[index];
        bindings[index] = obj.Name;
        var old = obj.Components.OfType<TimelineComponent>().FirstOrDefault();
        drafts[index] = old == null ? new TimelineComponent { Duration=End } : (TimelineComponent)old.Clone();
        if (old==null) drafts[index].Capture(obj,0);
        modified.Add(index);
        Checkpoint(); Switch(index);
    }

    void DrawBindings()
    {
        sequenceHeads.Clear();
        lanes.Children.Add(Text($"序列    /    {drafts.Count} 条对象轨道",Accent,11,true).Margin(6,6));
        float end=End;
        foreach(var (index,track) in drafts.OrderBy(p=>p.Key==primary ? 0 : p.Key==initial ? 1 : 2))
        {
            bool active=index==editing;
            string name=index==primary ? "主摄像机" : scene.Objects[index].Name;
            var rail = new Canvas { Width=82,Height=18,Background=B(Dark),ClipToBounds=true,Cursor=Cursors.Hand };
            Stroke(rail,0,9,82*track.Duration/end,9,active ? "#336898" : "#2D5149",12);
            foreach (var t in track.Tracks.Values.SelectMany(c=>c.Keys).Select(k=>k.Seconds).Distinct().Where(t=>t<=track.Duration))
                Stroke(rail,82*t/end,4,82*t/end,14,active ? Accent : Cyan,2);
            var head=new System.Windows.Shapes.Line {Y1=0,Y2=18,Stroke=B(SelectedGold),StrokeThickness=1.5};
            sequenceHeads.Add(head); rail.Children.Add(head);
            rail.PreviewMouseLeftButtonDown+=(_,e)=>
            {
                e.Handled=true;
                seconds=Math.Clamp((float)e.GetPosition(rail).X/82,0,1)*end;
                Switch(index);
            };
            var caption=Text((proxies.Contains(index)?"代理 · ":"")+name,active ? Fg : Soft,11.5);
            caption.MaxWidth=92;
            var button=Btn(Docked(null,rail,caption),$"{name}    {track.Duration:0.##} s",()=>Switch(index));
            button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            button.Background=B(active ? Active : Bg);
            lanes.Children.Add(button.Margin(0,1));
        }
        lanes.Children.Add(Text("局部通道",Muted,11,true).Margin(6,6));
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

    void CutTo(int index)
    {
        Pause();
        var shotCamera=scene.Objects[index];
        var subject=scene.Objects[primary];
        var oldPosition=subject.Position;
        var oldRotation=subject.Rotation;
        // Convert the chosen camera into the animated camera's parent space.
        try
        {
            subject.WorldPosition=shotCamera.WorldPosition;
            subject.WorldRotation=shotCamera.WorldRotation;
            for(int i=0;i<6;i++)
            {
                var ch=(TrackChannel)i;
                var curve=Sequence.Track(ch);
                if(seconds>0)
                {
                    var prev=curve.Keys.LastOrDefault(k=>k.Seconds<seconds);
                    if(prev!=null) curve.Put(prev with {Mode=CurveMode.Hold});
                    else curve.Put(new(0,i<3 ? oldPosition[i] : oldRotation[i-3],CurveMode.Hold));
                }
                curve.Put(new(seconds,TimelineComponent.Read(subject,ch)));
            }
        }
        finally { subject.Position=oldPosition; subject.Rotation=oldRotation; }
        Sequence.Rig=CameraRig.Keyframes;
        Sequence.Duration=Math.Max(Sequence.Duration,seconds);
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

    void AdvancePlayhead()
    {
        var time = from + (float)clock.Elapsed.TotalSeconds;
        if (time >= End && !Sequence.Loop) { Seek(End); return; }
        seconds = time % End;
        ShowFrame();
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
        from = seconds >= End ? 0 : seconds;
        clock.Restart(); timer.Start();
        motion.Content = Icon("pause", Cyan);
        Inspector.IsEnabled = false;
    }

    void Seek(float time)
    {
        Pause();
        seconds = Math.Clamp(time, 0, End);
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
        Document.Text = (asset == null ? "" : "预览    /    ") + Original.Name + "    /    " + (IsCamera || viewThroughCamera ? "游戏镜头" : "场景视角");
        Status();
        lanes.Children.Clear(); playheads.Clear();
        DrawBindings();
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
        if (editing!=initial && editing!=primary)
            Inspector.Children.Add(Btn("移出序列","取消此轨道的草稿，保留场景中的原始动画",()=>
            {
                drafts.Remove(editing); modified.Remove(editing); Checkpoint(); Switch(initial);
            }));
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
            var shots=scene.Objects.Select((o,i)=>(o,i)).Where(p=>p.i!=primary && World.IsCamera(p.o)).ToArray();
            if(shots.Length>0)
            {
                var cut=Btn("插入镜头切换 ▾","复制其他摄像机的姿态，前段保持到当前时间",()=>{});
                cut.Click+=(_,_)=>Menu(cut,shots.Select(p=>(p.o.Name,"",(Action)(()=>CutTo(p.i)))).ToArray());
                Inspector.Children.Add(cut);
            }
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
        stamp.Text = $"{seconds:0.00}  /  {End:0.##} s";
        float local = seconds <= Sequence.Duration ? seconds : Sequence.Loop ? seconds % Sequence.Duration : Sequence.Duration;
        cursor.X1 = cursor.X2 = X(local);
        foreach (var head in playheads) head.X1 = head.X2 = local / Sequence.Duration * 72;
        foreach (var head in sequenceHeads) head.X1 = head.X2 = seconds / End * 82;
        legend.Text = $"{Channels[(int)channel]}    {F(Value)}       ·       {Curve?.Keys.Count ?? 0} 个关键帧";
        RenderShot();
    }

    void WindowChanged(object? sender, EventArgs args) => UpdateVisibility();

    void UpdateVisibility() => SetPreviewVisible(IsLoaded && IsVisible &&
        previewWindow?.WindowState != WindowState.Minimized);

    void DetachWindow()
    {
        if (previewWindow != null) previewWindow.StateChanged -= WindowChanged;
        previewWindow = null;
        SetPreviewVisible(false);
    }

    void SetPreviewVisible(bool visible)
    {
        if (disposed || previewVisible == visible) return;
        previewVisible = visible;
        if (!visible)
        {
            StopPreview();
            timer.Stop();
            return;
        }
        if (clock.IsRunning)
        {
            timer.Start();
            AdvancePlayhead();
        }
        else RenderShot();
    }

    void PreviewFailed(Exception ex)
    {
        StopPreview();
        previewError = true;
        Error("无法预览镜头  ·  " + ex.Message);
    }

    // Keep one GPU frame in flight. Edits while busy only mark the latest
    // pose dirty. A final seek still renders after the playback clock stops.
    void RenderShot(bool capture=false)
    {
        if (disposed || previewError || (!capture && !previewVisible)) return;
        try
        {
            device ??= new Renderer(software);
            if (!capture && device.HasPendingFrame)
            {
                redraw = true;
                previewPoll.Start();
                return;
            }
            redraw = false;
            void Sample(int index)
            {
                GameObject original = scene.Objects[index], obj = preview.Objects[index];
                var track = drafts.GetValueOrDefault(index) ?? original.Get<TimelineComponent>();
                obj.Position = original.Position; obj.Rotation = original.Rotation; obj.Scale = original.Scale;
                if (track == null) return;
                float t = track.Loop && track.Duration > 0 && seconds > track.Duration ? seconds % track.Duration : seconds;
                track.Sample(obj, t, preview);
            }
            for (int i = 0; i < preview.Objects.Count; i++)
                if (i != primary && (drafts.ContainsKey(i) || bindings.ContainsKey(i) || scene.Objects[i].Get<TimelineComponent>()!=null)) Sample(i);
            Sample(primary);
            var lens = view;
            if (IsCamera || viewThroughCamera) { lens = new(); lens.Match(preview.Objects[primary]); }
            var sun = World.FindPrimaryLight(preview) ?? new GameObject("默认平行光");
            var frame = new RenderFrame(ShotWidth, ShotHeight, lens.View, lens.Projection(16f / 9), lens.Position, World.Sun(sun),
                sun.Enabled ? preview.SunIntensity : 0, seconds, false, false, false, null);
            bitmap ??= new WriteableBitmap(ShotWidth, ShotHeight, 96, 96, PixelFormats.Bgra32, null);
            if (capture)
            {
                // Explicit captures require this exact pose, superseding any
                // outstanding preview in the renderer and on the dispatcher.
                StopPreview();
                var data = device.Render(preview, frame);
                bitmap.WritePixels(new Int32Rect(0, 0, ShotWidth, ShotHeight), data, ShotWidth * 4, 0);
                shot.Source = bitmap;
                return;
            }
            if (!device.TrySubmit(preview, frame)) throw new InvalidOperationException("时间轴预览队列未释放。");
            previewPoll.Start();
            previewSignal = device.TryNotifyReadback();
            if (previewSignal != null) _ = WakePreview(previewSignal, new(this));
        }
        catch (Exception ex) { PreviewFailed(ex); }
    }

    Task? previewSignal;

    // A superseding snapshot, new submission or hide can invalidate a posted
    // wake-up. Never touch D3D or the bitmap off the owning dispatcher.
    static async Task WakePreview(Task completion, WeakReference<TimelinePanel> owner)
    {
        await completion.ConfigureAwait(false);
        if (!owner.TryGetTarget(out var panel) || panel.Dispatcher.HasShutdownStarted) return;
        await panel.Dispatcher.InvokeAsync(() =>
        {
            if (panel.previewSignal == completion) panel.PresentShot();
        }, DispatcherPriority.Render);
    }

    void StopPreview()
    {
        previewSignal = null;
        previewPoll.Stop();
    }

    unsafe void PresentShot()
    {
        if (!previewPoll.IsEnabled || device == null || bitmap == null) return;
        try
        {
            if (!bitmap.TryLock(new Duration(TimeSpan.Zero))) return;
            try
            {
                int stride = bitmap.BackBufferStride;
                var pixels = new Span<byte>(bitmap.BackBuffer.ToPointer(), stride * ShotHeight);
                if (!device.TryReadLatest(pixels, stride, out _)) return;
                bitmap.AddDirtyRect(new Int32Rect(0, 0, ShotWidth, ShotHeight));
            }
            finally { bitmap.Unlock(); }
            StopPreview();
            if (shot.Source != bitmap) shot.Source = bitmap;
            if (redraw) RenderShot();
        }
        catch (Exception ex) { PreviewFailed(ex); }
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
        if (!drafts.ContainsKey(editing)) editing=initial;
        Pause(); seconds = Math.Min(seconds, End);
        Refresh();
    }

    TimelineAsset Export(bool toFile)
    {
        Pause();
        bool includeSubject = initial != primary && (modified.Contains(initial) || toFile && (asset?.Subject != null || asset == null));
        bool includeCamera = modified.Contains(primary) || toFile && (asset?.Camera != null || initial == primary);
        // Editing only the camera in a fresh file must not replace the selected object's own animation.
        if ((includeCamera || drafts.Keys.Any(i=>i!=initial && i!=primary)) && !modified.Contains(initial) &&
            drafts[initial].Tracks.Count == 0 && (modified.Contains(primary) || asset?.Subject==null))
            includeSubject = false;
        TimelineComponent? Track(int index, bool include)
        {
            if (!include) return null;
            var clip = (TimelineComponent)drafts[index].Clone();
            if (modified.Contains(index)) clip.Enabled = true;
            return clip;
        }
        return new(Track(initial, includeSubject), Track(primary, includeCamera)) {
            Bindings = drafts.Keys.Where(i=>i!=initial && i!=primary && (toFile || modified.Contains(i)))
                .Select(i=>new TimelineBinding(bindings[i],Track(i,true)!)).ToList()
        };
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
                var live = i == primary ? World.FindMainCamera(destination)! : i==initial ? target :
                    destination.Objects.Single(o=>o.Name==bindings[i]);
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

    internal void ExerciseSequence(int other, int camera)
    {
        Exercise();
        AddBinding(other); Preset(TrackChannel.Yaw);
        Switch(primary); seconds=1; CutTo(camera);
        Seek(.999f); RenderShot(true);
        var before=preview.Objects[primary].Position;
        Seek(1); RenderShot(true);
        if (previewError || shot.Source==null || before==preview.Objects[primary].Position ||
            preview.Objects[primary].WorldPosition!=scene.Objects[camera].WorldPosition)
            throw new InvalidOperationException("镜头预览未在切换点更新。"+Hint.Text);
        if (drafts.Count<3 || bindings.Count!=1 ||
            Sequence.Track(TrackChannel.PositionX).Keys[0].Mode!=CurveMode.Hold)
            throw new InvalidOperationException("多对象时间轴或镜头切换无效。");

        // The workspace check arranges this panel without a window. Exercise
        // the same visibility transitions and pump its readback on this STA.
        var expected = new byte[ShotWidth * ShotHeight * 4];
        bitmap!.CopyPixels(expected, ShotWidth * 4, 0);
        var original = shot.Source;
        Seek(.999f);
        SetPreviewVisible(true);
        int submitted = device!.FrameNumber;
        Seek(.5f); Seek(.999f); Seek(1);
        if (!redraw || !device.HasPendingFrame || device.FrameNumber != submitted || timer.IsEnabled)
            throw new InvalidOperationException("拖动时间轴时重复提交了预览。");
        if (!SpinWait.SpinUntil(() => { PresentShot(); return !previewPoll.IsEnabled; }, 5000))
            throw new TimeoutException("等待时间轴最后一帧超时。");
        var actual = new byte[expected.Length];
        bitmap.CopyPixels(actual, ShotWidth * 4, 0);
        if (previewError || redraw || device.HasPendingFrame || device.FrameNumber != submitted + 1 ||
            shot.Source != original || !actual.AsSpan().SequenceEqual(expected))
            throw new InvalidOperationException("时间轴最后一帧与同步镜头不符。");
        Seek(.999f);
        SetPreviewVisible(false);
        if (previewPoll.IsEnabled) throw new InvalidOperationException("隐藏的预览仍在轮询。");
        Seek(1); RenderShot(true);
        bitmap.CopyPixels(actual, ShotWidth * 4, 0);
        if (previewError || device.HasPendingFrame || previewPoll.IsEnabled || !actual.AsSpan().SequenceEqual(expected))
            throw new InvalidOperationException("同步镜头未取代未完成的预览。");
    }

    public override void Dispose()
    {
        DetachWindow();
        disposed = true;
        Pause(); device?.Dispose(); device = null;
    }
}
