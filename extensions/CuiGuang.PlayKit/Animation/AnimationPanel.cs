using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CuiGuang.PlayKit.Animation;

public sealed class AnimationPanel : UserControl
{
    readonly TrainingRig rig = new();
    readonly AvatarStage stage = new();
    readonly Stopwatch watch = new();
    readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(16) };
    readonly TextBlock mode = Label("", 22), distance = Label("", 13, 0x8ae3ce), marker = Label("", 13);
    bool paused, armored = true;
    GlbPlayback? imported;
    GlbClips? bank;
    sealed record Asset([property: System.Text.Json.Serialization.JsonRequired] string Format = "CuiGuang.Animation/1", float Speed = 1.52f, float Weight = .94f,
        float StepHeight = .137f, double Orbit = 54, bool FootIK = true, bool ExtractMotion = true,
        bool Tall = false, bool Bones = false, bool Armed = true, bool Armored = true,
        int Clip = 0, bool Retarget = false, string? SourceName = null, byte[]? Glb = null);
    Asset saved = new();
    bool armed = true, busy;
    int clipIndex;
    float savedStep;
    string? sourceName;
    byte[]? modelBytes;

    Asset Snapshot() => new(Speed: rig.Speed, Weight: rig.Weight, StepHeight: bank == null ? rig.StepHeight : savedStep,
        Orbit: stage.Orbit, FootIK: rig.FootIK, ExtractMotion: rig.ExtractMotion, Tall: rig.Tall, Bones: stage.Bones,
        Armed: armed, Armored: armored, Clip: clipIndex, Retarget: imported?.Retarget == true,
        SourceName: sourceName, Glb: modelBytes);
    public bool IsDirty => saved != Snapshot();
    public static void CreateAsset(string path) => PanelAssets.Write(path, new Asset(), false);
    internal static void CreateClip(string path, string sourceName, byte[] glb) =>
        PanelAssets.Write(path, new Asset(SourceName: sourceName, Glb: glb), false);
    public void SaveAsset(string path)
    {
        if (busy) throw new InvalidOperationException("请等动作采样完成后再保存。");
        var current = Snapshot();
        PanelAssets.Write(path, current, true);
        saved = current;
    }
    static SolidColorBrush Paint(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }
    static TextBlock Label(string text, double size, int rgb = 0xe1edf2) => new()
    {
        Text = text, FontSize = size, Foreground = Paint(rgb), TextWrapping = TextWrapping.Wrap
    };
    static Button Command(string label, Action run, bool primary = false)
    {
        var button = new Button { Content = label, Foreground = Paint(0x10212a),
            Background = Paint(primary ? 0x69e2c7 : 0xd1e2eb), Padding = new Thickness(8, 7, 8, 7),
            FontSize = 13, FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(0),
            Margin = new Thickness(2, 3, 2, 3), Cursor = System.Windows.Input.Cursors.Hand };
        button.Click += (_, _) => run();
        return button;
    }

    public AnimationPanel() : this(new Asset()) { }
    public AnimationPanel(string path) : this(Read(path)) { }
    static Asset Read(string path)
    {
        var data = PanelAssets.Read<Asset>(path, 180);
        if (data.Format != "CuiGuang.Animation/1" || data.Speed is < 0 or > 3.6f || data.Weight is < 0 or > 1 ||
            data.StepHeight is < 0 or > .27f || data.Orbit is < -180 or > 180 ||
            data.Glb is { Length: > 134217728 } || data.Clip < 0 || (data.Glb == null && data.Clip != 0))
            throw new InvalidDataException("动作配置格式或参数无效。");
        return data;
    }
    internal static (byte[] Glb, int Clip) ReadPlayback(string path)
    {
        var data = Read(path);
        if (data.Glb != null && !data.Retarget) return (data.Glb, data.Clip);
        var actor = new TrainingRig
        {
            Tall = data.Tall, FootIK = data.FootIK, ExtractMotion = data.ExtractMotion,
            Speed = data.Speed, StepHeight = data.Glb == null ? data.StepHeight : 0, Weight = data.Weight
        };
        actor.Arm(data.Armed);
        actor.Dress(data.Armored);
        actor.Rise();
        MotionClip? motion = null;
        if (data.Glb != null)
        {
            var source = new GlbClips(data.Glb);
            if (data.Clip >= source.Names.Count) throw new InvalidDataException("找不到保存的 GLB 动作片段。");
            motion = source.Bake(data.Clip);
        }
        return (ActorClip.Bake(actor, motion), 0);
    }
    AnimationPanel(Asset data)
    {
        rig.Speed = data.Speed; rig.StepHeight = data.StepHeight; rig.Weight = data.Weight;
        rig.Tall = data.Tall; rig.FootIK = data.FootIK; rig.ExtractMotion = data.ExtractMotion;
        stage.Bones = data.Bones; stage.Orbit = data.Orbit;
        rig.Arm(armed = data.Armed); rig.Dress(armored = data.Armored);
        rig.Rise();
        FontFamily = new FontFamily("Microsoft YaHei UI");
        var root = new Grid { Background = Paint(0x0c151f) };
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(268) });
        Content = root;
        var scene = new Grid { Background = new LinearGradientBrush(Color.FromRgb(24, 45, 61), Color.FromRgb(10, 18, 26), 90) };
        root.Children.Add(scene);
        scene.Children.Add(stage.View);
        var info = new StackPanel { Margin = new Thickness(21, 18, 21, 0), VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
        info.Children.Add(Label("角色运动   /   实时预览", 12, 0x93afc0));
        mode.FontWeight = FontWeights.Bold;
        mode.Margin = new Thickness(0, 6, 0, 3);
        info.Children.Add(mode);
        info.Children.Add(distance);
        scene.Children.Add(info);
        scene.Children.Add(new Border { Background = Paint(0x10202c), CornerRadius = new CornerRadius(5),
            VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(20), Padding = new Thickness(12, 8, 12, 8), Child = marker });

        var panel = new StackPanel { Margin = new Thickness(17, 16, 17, 20) };
        var scroller = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Background = Paint(0x152432) };
        Grid.SetColumn(scroller, 1);
        root.Children.Add(scroller);

        void Refresh() { Advance(0); Draw(); }
        void SliderRow(string caption, double min, double max, double value, Func<double,string> format, Action<float> set)
        {
            var row = new Grid { Margin = new Thickness(1, 13, 1, 2) };
            row.Children.Add(Label(caption, 13));
            var readout = Label(format(value), 13, 0x88e6d2);
            readout.HorizontalAlignment = HorizontalAlignment.Right;
            row.Children.Add(readout);
            var slider = new Slider { Minimum = min, Maximum = max, Value = value, SmallChange = (max - min) / 50,
                LargeChange = (max - min) / 10, IsMoveToPointEnabled = true, Foreground = Paint(0x68e2c4) };
            slider.ValueChanged += (_, _) => { readout.Text = format(slider.Value); set((float)slider.Value); Refresh(); };
            panel.Children.Add(row);
            panel.Children.Add(slider);
        }
        void Toggle(string name, bool initial, Action<bool> change)
        {
            var toggle = new CheckBox { Content = name, IsChecked = initial, FontSize = 13, Foreground = Paint(0xe1edf2),
                Margin = new Thickness(2, 9, 0, 3), VerticalContentAlignment = VerticalAlignment.Center };
            toggle.Click += (_, _) => { change(toggle.IsChecked == true); Refresh(); };
            panel.Children.Add(toggle);
        }
        var header = Label("动作与骨架", 17);
        header.FontWeight = FontWeights.Bold;
        header.Margin = new Thickness(0, 0, 0, 8);
        panel.Children.Add(header);
        var choose = new ComboBox { Foreground = Paint(0x112631), FontSize = 12, Margin = new Thickness(0,6,0,5) };
        var mapping = new CheckBox { Content = "重定向至预览角色", Foreground = Paint(0x94ead1), Margin = new Thickness(0,7,0,7) };
        var message = Label("", 12, 0x9cc6d3);
        var clips = new StackPanel { Visibility = Visibility.Collapsed };
        var load = Command("打开 GLB 动作", () => { });
        panel.Children.Add(load);
        panel.Children.Add(clips);
        panel.Children.Add(message);
        clips.Children.Add(choose); clips.Children.Add(mapping);
        var buttons = new UniformGrid { Columns = 2 };
        Button? pause = null;
        void Resume() { paused = false; pause!.Content = "暂停"; UpdateTimer(); }
        buttons.Children.Add(Command("上身挥刃", () => { rig.Attack(); Resume(); }, true));
        buttons.Children.Add(Command("受击倒地", () => { rig.Fall(); Resume(); }));
        pause = Command("暂停", () =>
        {
            if (paused) { Resume(); return; }
            paused = true; pause!.Content = "继续"; UpdateTimer();
        });
        buttons.Children.Add(pause);
        buttons.Children.Add(Command("起身复位", () => { rig.Rise(); Resume(); }));
        panel.Children.Add(buttons);
        var choices = new List<UIElement> { buttons.Children[0], buttons.Children[1], buttons.Children[3] };
        int first = panel.Children.Count;
        SliderRow("移动混合", 0, 3.6, rig.Speed, v => $"{v:0.00} m/s", v => rig.Speed = v);
        SliderRow("挥刃权重", 0, 1, rig.Weight, v => $"{v:P0}", v => rig.Weight = v);
        SliderRow("左脚台阶", 0, .27, rig.StepHeight, v => $"{v * 100:0} cm", v => rig.StepHeight = v);
        for (int i = first; i < panel.Children.Count; i++) choices.Add(panel.Children[i]);
        SliderRow("环绕视角", -180, 180, stage.Orbit, v => $"{v:0}°", v => stage.Orbit = v);
        first = panel.Children.Count;
        Toggle("双骨 IK 贴地", rig.FootIK, v => rig.FootIK = v);
        Toggle("提取根位移", rig.ExtractMotion, v => rig.ExtractMotion = v);
        choices.Add(panel.Children[first]); choices.Add(panel.Children[first+1]);
        Toggle("重定向至高个骨架", rig.Tall, v => { rig.Tall = v; rig.Rise(); });
        Toggle("显示骨骼", stage.Bones, v => stage.Bones = v);
        Toggle("右手挂载霜刃", armed, v => rig.Arm(armed = v));
        var costume = Command(armored ? "切换为赤铜衣" : "切换为翡翠甲", () => { armored = !armored; rig.Dress(armored); Refresh(); });
        costume.Click += (_, _) => costume.Content = armored ? "切换为赤铜衣" : "切换为翡翠甲";
        costume.Margin = new Thickness(1, 12, 1, 12);
        panel.Children.Add(costume);
        panel.Children.Add(Label("拖动移动混合，从待机过渡到行走和奔跑。挥刃只覆盖上身，双腿会保持步态。", 12, 0x9cb4c6));
        choices.Add(panel.Children[panel.Children.Count-1]);
        bool syncing = false;
        void Switch(bool fromFile)
        {
            if (fromFile && bank == null) savedStep = rig.StepHeight;
            rig.StepHeight = fromFile ? 0 : savedStep;
            rig.Rise();
            clips.Visibility = fromFile ? Visibility.Visible : Visibility.Collapsed;
            foreach (var el in choices) el.Visibility = fromFile ? Visibility.Collapsed : Visibility.Visible;
        }
        clips.Children.Add(Command("返回示例动作", () =>
        {
            modelBytes = null; sourceName = null; clipIndex = 0;
            imported = null; bank = null; choose.ItemsSource = null;
            message.Text = ""; Switch(false); Resume(); Refresh();
        }));
        mapping.Click += (_, _) =>
        {
            if (imported == null) return;
            imported.Retarget = mapping.IsChecked == true; Refresh();
        };
        void BindPlayback(GlbPlayback playback, int index)
        {
            imported = playback;
            clipIndex = index;
            mapping.IsEnabled = playback.CanMap;
            mapping.IsChecked = playback.Retarget;
            message.Text = sourceName + (playback.CanMap ? " · 已匹配人形关节" : " · 未匹配人形关节，播放原始骨线");
            Resume(); Refresh();
        }
        void BindFile(GlbClips source, GlbPlayback playback, byte[] bytes, string name, int index)
        {
            Switch(true);
            bank = source;
            // Treat choosing exactly the same file again as unchanged without comparing large arrays on each host poll.
            modelBytes = saved.Glb != null && saved.Glb.AsSpan().SequenceEqual(bytes) ? saved.Glb : bytes;
            sourceName = name;
            syncing = true;
            try { choose.ItemsSource = source.Names; choose.SelectedIndex = index; }
            finally { syncing = false; }
            BindPlayback(playback, index);
        }
        async Task SelectClip(int index)
        {
            if (syncing || index < 0 || bank == null) return;
            var source = bank;
            busy = true; panel.IsEnabled = false;
            message.Text = "采样骨骼动作…";
            try
            {
                var playback = await Task.Run(() => new GlbPlayback(source.Bake(index)));
                BindPlayback(playback, index);
            }
            catch (Exception ex)
            {
                syncing = true; choose.SelectedIndex = clipIndex; syncing = false;
                message.Text = "片段载入失败 · " + ex.GetBaseException().Message;
            }
            finally { panel.IsEnabled = true; busy = false; }
        }
        choose.SelectionChanged += async (_, _) => await SelectClip(choose.SelectedIndex);
        load.Click += async (_, _) =>
        {
            var dlg = new OpenFileDialog { Filter = "GLB 动作文件 (*.glb)|*.glb" };
            if (dlg.ShowDialog() != true) return;
            string path = dlg.FileName;
            busy = true; panel.IsEnabled = false;
            message.Text = "读取 GLB…";
            try
            {
                var result = await Task.Run(() =>
                {
                    if (new FileInfo(path).Length > 134217728) throw new InvalidDataException("GLB 超出 128 MiB。");
                    var bytes = File.ReadAllBytes(path);
                    var source = new GlbClips(bytes);
                    return (bytes, source, playback: new GlbPlayback(source.Bake(0)));
                });
                BindFile(result.source, result.playback, result.bytes, Path.GetFileName(path), 0);
            }
            catch (Exception ex) { message.Text = "打开失败 · " + ex.GetBaseException().Message; }
            finally { panel.IsEnabled = true; busy = false; }
        };
        if (data.Glb != null)
        {
            var source = new GlbClips(data.Glb);
            if (data.Clip >= source.Names.Count) throw new InvalidDataException("找不到保存的 GLB 动作片段。");
            var playback = new GlbPlayback(source.Bake(data.Clip));
            playback.Retarget = playback.CanMap && data.Retarget;
            BindFile(source, playback, data.Glb, data.SourceName ?? "GLB", data.Clip);
        }
        saved = Snapshot();
        timer.Tick += (_, _) =>
        {
            float dt = Math.Clamp((float)watch.Elapsed.TotalSeconds, 0, .067f);
            watch.Restart();
            Advance(dt); Draw();
        };
        Loaded += (_, _) => UpdateTimer();
        IsVisibleChanged += (_, _) => UpdateTimer();
        Unloaded += (_, _) => { timer.Stop(); watch.Reset(); };
        stage.View.SizeChanged += (_, _) => Draw();
        Draw();
    }
    void Advance(float dt)
    {
        if (imported == null) rig.Advance(dt);
        else imported.Advance(dt, rig.Body);
    }

    void UpdateTimer()
    {
        if (IsLoaded && IsVisible && !paused)
        {
            watch.Restart(); timer.Start();
        }
        else { timer.Stop(); watch.Reset(); }
    }
    void Draw()
    {
        stage.Frame(rig, imported);
        if (imported != null)
        {
            mode.Text = imported.Retarget ? "人形重定向" : "原始骨线";
            distance.Text = $"{imported.Original.Rig.Count} 个关节   ·   {imported.Phase:P0}";
            marker.Text = imported.Name;
            return;
        }
        mode.Text = rig.State;
        distance.Text = $"{(rig.Tall ? "高个" : "标准")}   ·   根位移 {rig.Travel.Z:0.00} m";
        marker.Text = $"动作事件  {rig.EventCount:000}     {rig.LastEvent}";
    }
}
