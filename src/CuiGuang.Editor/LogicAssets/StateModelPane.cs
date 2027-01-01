using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using CuiGuang.Core;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class LogicForm
{
    sealed partial class StateView : IDisposable
    {
        readonly Border modelPane = new() { Background = B("#242424"), BorderBrush = B("#101010"),
            BorderThickness = new(0, 0, 4, 0), Visibility = Visibility.Collapsed };
        readonly Image monitor = new() { Stretch = Stretch.Fill, Cursor = Cursors.Hand,
            ToolTip = "拖动旋转视角，滚轮缩放，双击复位" };
        readonly Grid screen = new() { Background = B("#1C1C1C"), ClipToBounds = true };
        readonly TextBlock modelName = Text("", Soft, 12);
        readonly TextBlock clock = Text("", Soft, 11.5);
        readonly TextBlock clipLabel = Text("", Fg, 12);
        readonly TextBlock message = Text("选择角色动画 (.cganim) 或含动画的 GLB 模型", Soft, 12);
        readonly Button play = new(), loop = new();
        readonly Canvas ruler = new() { Height = 66, ToolTip = "拖动刻度定位  ·  双击下方通知轨添加事件  ·  拖动菱形调整时间", ClipToBounds = true, Background = B("#191919"), Cursor = Cursors.SizeWE };
        readonly Border needle = new() { Background = B("#56ABFF"), Width = 2, Height = 60, IsHitTestVisible = false };
        readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1d / 30) };
        readonly Stopwatch elapsed = new();
        StateActor? model;
        StateRenderer? output;
        WriteableBitmap? pixels;
        FrameworkElement transport = null!, empty = null!;
        bool running, repeat, lastLoop, disposed, redraw, loading;
        int displayed = -1, lastEntry = -1;
        float PreviewSpeed => State.StateSettings.GetValueOrDefault(displayed)?.Speed ?? State.Speed;
        bool PreviewLoop => State.StateSettings.GetValueOrDefault(displayed)?.Loop ?? State.Loop;

        public void UseModel(GameObject owner)
        {
            try { Attach(new StateActor(owner, State.Clip)); }
            catch (Exception ex) { message.Text = ex.GetBaseException().Message; }
        }

        async void ChooseModel()
        {
            if (disposed || loading) return;
            var dialog = new OpenFileDialog
            {
                Title = "选择角色预览模型",
                Filter = "角色动画和模型|*.cganim;*.glb|角色动画|*.cganim|含动画的 GLB 模型|*.glb"
            };
            if (dialog.ShowDialog(Window.GetWindow(modelPane)) != true) return;
            loading = true;
            modelName.Text = "正在加载…";
            string path = dialog.FileName;
            int first = State.Clip;
            try
            {
                var candidate = await Task.Run(() => StateActor.Load(path, first));
                if (disposed) return;
                Attach(candidate);
                source = candidate.Animator;
                form.clips = source.Clips;
                form.Render();
            }
            catch (Exception ex)
            {
                if (disposed) return;
                var error = ex.GetBaseException().Message;
                if (model == null) message.Text = error;
                modelName.Text = model?.Actor.Name ?? "未选择模型";
                form.hint.Text = "预览模型加载失败    ·    " + error;
            }
            finally { loading = false; }
        }

        void Attach(StateActor actor)
        {
            ReleaseOutput();
            model = actor;
            AttachRig(actor);
            modelName.Text = actor.Actor.Name;
            modelName.ToolTip = actor.Actor.Name;
            lastEntry = displayed = -1;
            repeat = lastLoop = State.Loop;
            running = true;
        }

        void BuildModelPane()
        {
            var header = Box(Docked(Caption("camera", "角色预览").Margin(10),
                Row(Tool("folder", "选择 .cganim 或 .glb，仅供当前标签页预览", ChooseModel),
                    Tool("frame", "复位视角", ResetCamera), Tool("close", "收起角色预览", ToggleModel)),
                new Border()), Header, 34);
            screen.Children.Add(monitor);
            screen.Children.Add(rigInk);
            var select = Btn(Caption("folder", "选择预览模型"), "仅供当前标签页预览", ChooseModel);
            select.Background = B("#2F80D7");
            message.TextWrapping = TextWrapping.Wrap;
            message.TextAlignment = TextAlignment.Center;
            empty = Below(message.Margin(12, 10), select);
            empty.VerticalAlignment = VerticalAlignment.Center;
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.MaxWidth = 238;
            screen.Children.Add(empty);
            var nameplate = Box(modelName.Margin(7), "#B6191919", 24, 3).Margin(8, 7);
            nameplate.HorizontalAlignment = HorizontalAlignment.Left;
            nameplate.VerticalAlignment = VerticalAlignment.Top;
            nameplate.IsHitTestVisible = false;
            screen.Children.Add(nameplate);
            var clips = Btn(Docked(null, Icon("down", Soft), clipLabel), "选择要预览的片段", () => { });
            clips.Background = B("#161616");
            clips.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            clips.Click += (_, _) => Menu(clips, form.clips.Select((name, i) => (name, "", (Action)(() =>
            {
                StopDebug();
                form.preview.Child = null;
                playing = traversed = transition = null;
                selected = motionPage == null && boxes.ContainsKey(i) ? i : null;
                ShowClip(i, restart: true);
                ShowDetails();
                Draw();
            }))).ToArray());
            play.Width = 32;
            play.Click += (_, _) =>
            {
                if (model == null) return;
                float at = model.Animator.NormalizedTime;
                if (!running && (PreviewSpeed >= 0 ? at >= 1 : at <= 0)) SeekTo(PreviewSpeed >= 0 ? 0 : 1);
                running = !running;
                Playback();
            };
            loop.Content = "循环";
            loop.ToolTip = "仅切换预览循环，控制器的播放设置保持不变";
            loop.Click += (_, _) => { repeat = !repeat; Highlight(loop, repeat); };
            var controls = Docked(Row(Tool("undo", "回到片段开头", () => SeekTo(0)), play, loop), clock.Margin(6), new Grid());
            transport = Below(clips.Margin(8, 7), Below(ruler, Below(controls.Margin(3, 4), BuildClipTray())));
            var pane = new DockPanel();
            DockPanel.SetDock(header, Dock.Top);
            DockPanel.SetDock(transport, Dock.Bottom);
            pane.Children.Add(header);
            pane.Children.Add(transport);
            pane.Children.Add(screen);
            modelPane.Child = pane;
            BindMonitor();
            BindRuler();
            timer.Tick += (_, _) =>
            {
                if (model == null) return;
                float dt = Math.Min(.15f, (float)elapsed.Elapsed.TotalSeconds);
                elapsed.Restart();
                AdvancePreview(dt);
                if (!running) Playback();
                UpdateFrame();
            };
            form.preview.IsVisibleChanged += (_, _) => Playback();
            modelPane.IsVisibleChanged += (_, _) =>
            {
                if (!modelPane.IsVisible) { ReleaseOutput(); Playback(); }
                else { Playback(); UpdateFrame(); }
            };
            modelPane.Unloaded += (_, _) => ReleaseOutput();
            SyncModel();
        }

        void AdvancePreview(float dt)
        {
            if (model == null) return;
            bool more = model.Advance(dt, PreviewSpeed, repeat);
            int before = displayed;
            if (playing != null) continuousStep?.Invoke();
            // A one-shot holds its last pose, but can still leave when a
            // condition becomes true after the clip has finished.
            running = more || displayed != before || playing != null && continuousStep != null;
        }

        void SyncModel()
        {
            if (transport == null) return;
            RefreshClipTray();
            ApplyPreviewBlends();
            empty.Visibility = model == null ? Visibility.Visible : Visibility.Collapsed;
            transport.Visibility = model == null ? Visibility.Collapsed : Visibility.Visible;
            if (model == null) return;
            if (lastLoop != PreviewLoop) repeat = lastLoop = PreviewLoop;
            Highlight(loop, repeat);
            int clip = selected is >= 0 ? selected.Value : State.Clip;
            bool follow = displayed == -1 || selected is >= 0 || State.Clip != lastEntry;
            lastEntry = State.Clip;
            if (follow && displayed != clip) ShowClip(clip, restart: true);
            else
            {
                Playback();
                DrawRuler();
            }
        }

        void ShowClip(int index, float fade = 0, bool restart = false)
        {
            if (model == null) return;
            if ((uint)index >= form.clips.Length)
            {
                form.hint.Text = $"模型不含片段 {index}，当前预览片段 {model.Animator.State}。";
                index = model.Animator.State;
            }
            if (displayed == index && !restart) return;
            displayed = index;
            clipLabel.Text = form.clips[index];
            clipLabel.ToolTip = clipLabel.Text;
            repeat = lastLoop = PreviewLoop;
            Highlight(loop, repeat);
            model.Animator.Speed = float.IsFinite(PreviewSpeed) ? PreviewSpeed : 0;
            float phase = restart ? PreviewSpeed < 0 ? 1 : 0 : model.Animator.TransitionPhase(index, PreviewSpeed < 0 ? 1 : 0);
            model.Seek(index, phase, running ? fade : 0);
            Playback();
            DrawRuler();
            UpdateFrame();
        }

        void Playback()
        {
            bool enabled = float.IsFinite(PreviewSpeed) && PreviewSpeed != 0;
            bool active = enabled && running;
            play.Content = Icon(active ? "pause" : "play", Green);
            play.IsEnabled = enabled;
            play.ToolTip = !enabled ? "请先设置非零播放倍速" : active ? "暂停" : "播放";
            if (!disposed && active && model != null && (modelPane.IsVisible || (playing != null && form.preview.IsVisible)))
            {
                elapsed.Restart();
                timer.Start();
            }
            else timer.Stop();
        }

        void ReleaseOutput()
        {
            timer.Stop();
            output?.Dispose();
            output = null;
            redraw = false;
            monitor.Source = pixels = null;
        }

        public void Dispose()
        {
            disposed = true;
            StopDebug();
            ReleaseOutput();
            model = null;
        }

        void UpdateFrame()
        {
            if (model == null) return;
            float duration = model.Animator.Length;
            float at = model.Animator.NormalizedTime;
            clock.Text = $"{at * duration:0.000} / {duration:0.000} 秒";
            FollowMontage();
            Canvas.SetLeft(needle, 10 + at * Math.Max(0, ruler.ActualWidth - 20) - 1);
            if (modelPane.IsVisible) RequestFrame();
        }

        void RequestFrame()
        {
            if (disposed || model == null || screen.ActualWidth < 2 || screen.ActualHeight < 2) return;
            output ??= new StateRenderer(modelPane.Dispatcher, Present);
            int w = (int)Math.Clamp(screen.ActualWidth, 16, 640), h = (int)Math.Clamp(screen.ActualHeight, 16, 1080);
            PositionModel();
            var frame = model.Frame(w, h);
            redraw = !output.Submit(model.Scene, frame);
            if (!redraw) SnapshotRig(frame);
        }

        void Present(RenderFrame frame, byte[]? bytes, Exception? error)
        {
            if (error != null || bytes == null)
            {
                running = false;
                ReleaseOutput();
                modelName.Text = "渲染失败";
                modelName.ToolTip = form.hint.Text = error?.GetBaseException().Message ?? "没有返回预览画面";
                Playback();
                return;
            }
            if (pixels == null || pixels.PixelWidth != frame.Width || pixels.PixelHeight != frame.Height)
                monitor.Source = pixels = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
            pixels.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), bytes, frame.Width * 4, 0);
            rigInk.Source = nextRig;
            rigTransform = nextTransform; handles = nextHandles;
            if (redraw) RequestFrame();
        }

        void ResetCamera()
        {
            if (model == null) return;
            (model.Yaw, model.Pitch, model.Zoom) = (.42f, .13f, 1);
            UpdateFrame();
        }

        void BindMonitor()
        {
            BindRig();
            Point last = default;
            screen.SizeChanged += (_, _) => UpdateFrame();
            monitor.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2) { ResetCamera(); return; }
                last = e.GetPosition(monitor);
                monitor.CaptureMouse();
            };
            monitor.MouseLeftButtonUp += (_, _) => monitor.ReleaseMouseCapture();
            monitor.MouseMove += (_, e) =>
            {
                if (model == null || !monitor.IsMouseCaptured) return;
                var p = e.GetPosition(monitor);
                model.Yaw -= (float)(p.X - last.X) * .012f;
                model.Pitch = Math.Clamp(model.Pitch + (float)(p.Y - last.Y) * .012f, -1.42f, 1.42f);
                last = p;
                UpdateFrame();
            };
            monitor.MouseWheel += (_, e) =>
            {
                if (model == null) return;
                model.Zoom = Math.Clamp(model.Zoom * (e.Delta > 0 ? .9f : 1.1f), .25f, 3f);
                UpdateFrame();
                e.Handled = true;
            };
        }

        void SeekTo(float normalized)
        {
            if (model == null) return;
            model.Animator.Speed = float.IsFinite(PreviewSpeed) ? PreviewSpeed : 0;
            float phase = Math.Clamp(normalized, 0, 1);
            var originals = State.Layers ?? model.OriginalLayers;
            for (int i = 0; i < Math.Min(originals.Count, model.Animator.Layers.Count); i++)
            {
                var layer = model.Animator.Layers[i];
                if (float.IsFinite(originals[i].Time))
                    layer.Time = originals[i].Time + phase * model.Animator.Length * layer.Speed;
            }
            model.Seek(model.Animator.State, phase);
            UpdateFrame();
        }

        void BindRuler()
        {
            void Scrub(MouseEventArgs e) => SeekTo((float)((e.GetPosition(ruler).X - 10) / Math.Max(1, ruler.ActualWidth - 20)));
            ruler.SizeChanged += (_, _) => DrawRuler();
            ruler.MouseLeftButtonDown += (_, e) =>
            {
                running = false;
                Playback();
                if (e.ClickCount == 2 && e.GetPosition(ruler).Y >= 37 && model != null)
                {
                    Scrub(e);
                    AddNotification(displayed, model.Animator.NormalizedTime * model.Animator.Length);
                    e.Handled = true;
                    return;
                }
                ruler.CaptureMouse();
                Scrub(e);
            };
            ruler.MouseMove += (_, e) => { if (ruler.IsMouseCaptured) Scrub(e); };
            ruler.MouseLeftButtonUp += (_, _) => ruler.ReleaseMouseCapture();
        }

        void DrawRuler()
        {
            ruler.Children.Clear();
            if (model == null || ruler.ActualWidth < 40) return;
            double width = ruler.ActualWidth - 20, duration = model.Animator.Length;
            int count = width < 295 ? 4 : 5;
            for (int i = 0; i <= count * 5; i++)
            {
                bool major = i % 5 == 0;
                double t = i / (count * 5d), x = 10 + width * t;
                ruler.Children.Add(new Line { X1 = x, X2 = x, Y1 = 22, Y2 = major ? 36 : 29, Stroke = B(major ? Soft : "#696969") });
                if (!major) continue;
                var label = Text($"{duration * t:0.##}", Soft, 10.5);
                label.Measure(new Size(double.PositiveInfinity, 20));
                Canvas.SetTop(label, 3);
                Canvas.SetLeft(label, Math.Clamp(x - label.DesiredSize.Width / 2, 3, Math.Max(3, ruler.ActualWidth - label.DesiredSize.Width - 3)));
                ruler.Children.Add(label);
            }
            DrawMotionTicks(width);
            DrawNotifications(width, duration);
            Canvas.SetLeft(needle, 9 + model.Animator.NormalizedTime * width);
            Canvas.SetTop(needle, 3);
            ruler.Children.Add(needle);
        }
    }
}
