using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;

namespace CuiGuang;

internal sealed class GameSurface : Grid, IDisposable
{
    static readonly (Key Key, string Name)[] Keys = Enum.GetValues<Key>().Distinct()
        .Where(k => k >= Key.Cancel && k <= Key.OemClear && k != Key.ImeProcessed && k != Key.System)
        .Select(k => (k,k.ToString())).ToArray();
    readonly List<string> pressed = [];
    readonly Canvas ui = new();
    readonly Canvas movies = new() { IsHitTestVisible = false, ClipToBounds = true };
    readonly Dictionary<VideoPlayerComponent,VideoFrame> video = [];
    readonly Effects effects = new() { IsHitTestVisible = false };
    readonly List<(GameObject owner, HudComponent spec, FrameworkElement control, TextBlock label)> hud = [];
    readonly List<MediaPlayer> voices = [];
    int hudVersion;
    PlaySession? game;
    public Func<int,bool>? ClickFilter { get; set; }
    public void ActivateButton(int index)
    {
        if ((uint)index >= hud.Count || game == null) throw new InvalidDataException("回放按钮不存在");
        var (owner,spec,_,_) = hud[index];
        if (spec.Kind != HudKind.Button || !owner.ActiveInHierarchy || !spec.Enabled || (spec.OnlyOnWin && !game.Won))
            throw new InvalidDataException("回放时界面状态不匹配");
        game.ClickHud(owner,spec);
    }
    string? root;

    public GameSurface()
    {
        Children.Add(effects); Children.Add(movies); Children.Add(ui);
        IsVisibleChanged += (_,_) =>
        {
            if (!IsVisible) foreach (var frame in video.Values) frame.Suspend();
        };
        ClipToBounds = true;
        TextElement.SetFontFamily(this, new FontFamily("Microsoft YaHei UI"));
    }

    public void SampleInput(bool active)
    {
        pressed.Clear();
        if (active && Keyboard.FocusedElement is not TextBox)
        {
            foreach (var key in Keys) if (Keyboard.IsKeyDown(key.Key)) pressed.Add(key.Name);
            if (Mouse.LeftButton == MouseButtonState.Pressed) pressed.Add("Mouse0");
            if (Mouse.RightButton == MouseButtonState.Pressed) pressed.Add("Mouse1");
            if (Mouse.MiddleButton == MouseButtonState.Pressed) pressed.Add("Mouse2");
        }
        var p = Mouse.GetPosition(this);
        Input.Sample(pressed, new((float)p.X, (float)p.Y));
    }

    static Brush BrushFor(string hex)
    {
        try
        {
            if (hex.StartsWith('#') && hex.Length is 7 or 9)
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); brush.Freeze(); return brush;
            }
        }
        catch (Exception) { }
        return Brushes.White;
    }

    public void Bind(PlaySession session, string? projectRoot)
    {
        Dispose();
        game = session; root = projectRoot;
        game.PlayAudio = PlaySound;
        game.Burst = effects.Burst;
        BindHud(session.Scene);
    }

    void BindHud(Scene scene)
    {
        hudVersion = FrameWork.FrameworkLauncher.UiVersion;
        ui.Children.Clear();
        hud.Clear();
        foreach (var owner in scene.Objects)
        {
            if (game == null && owner.Get<RectTransformComponent>() == null) continue;
            foreach (var component in owner.Components)
                if (game != null && component is VideoPlayerComponent clip && !video.ContainsKey(clip))
                    video.Add(clip,new VideoFrame(owner,clip,movies,root));
            foreach (var spec in owner.Components.OfType<HudComponent>())
            {
                var text = new TextBlock { FontWeight = FontWeights.SemiBold, Foreground = BrushFor(spec.Color),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 5, 12, 6) };
                var frame = new Border { Child = text, Background = BrushFor("#CE101C2B"), CornerRadius = new(5),
                    BorderThickness = new(3,0,0,0), BorderBrush = BrushFor(spec.Color), IsHitTestVisible = spec.Kind == HudKind.Button };
                if (spec.Kind == HudKind.Label && owner.Get<RectTransformComponent>() != null)
                {
                    frame.Background = null;
                    frame.BorderThickness = new(0);
                    text.Margin = new(0);
                    text.TextWrapping = TextWrapping.Wrap;
                }
                if (spec.Kind == HudKind.Button)
                {
                    text.TextAlignment = TextAlignment.Center;
                    frame.Cursor = Cursors.Hand; frame.Background = BrushFor("#F52E4A60");
                    frame.MouseEnter += (_, _) => frame.Background = BrushFor("#FF42647B");
                    frame.MouseLeave += (_, _) => frame.Background = BrushFor("#F52E4A60");
                    int index = hud.Count;
                    frame.MouseLeftButtonDown += (_, e) =>
                    {
                        e.Handled = true;
                        if (ClickFilter?.Invoke(index) != false && game!=null) UiInput.Activate(game,owner,spec);
                    };
                }
                FrameworkElement control=frame;
                if(spec.Widget is { } widget)
                {
                    var host = game != null ? UnityEngine.GameObject.Wrap(owner) : null;
                    switch(widget.Kind)
                    {
                        case UiKind.Image:
                        case UiKind.RawImage:
                            frame.Child=null;
                            frame.Background=game != null && widget.Kind==UiKind.RawImage && widget.Picture==null ? null : BrushFor(spec.Color);
                            break;
                        case UiKind.Slider:
                            var slider=new Slider { IsMoveToPointEnabled=true,Focusable=false };
                            if (host?.GetComponent<UnityEngine.UI.Slider>() is { } range)
                                slider.ValueChanged+=(_,_)=> { if(!syncing && range.IsInteractable())range.value=(float)slider.Value; };
                            control=slider;
                            break;
                        case UiKind.Toggle:
                            var toggle=new CheckBox { Foreground=text.Foreground,Focusable=false,VerticalContentAlignment=VerticalAlignment.Center };
                            if (host?.GetComponent<UnityEngine.UI.Toggle>() is { } check)
                                toggle.Click+=(_,_)=> { if(check.IsInteractable())check.isOn=toggle.IsChecked==true; };
                            control=toggle;
                            break;
                        case UiKind.InputField:
                            var edit=new TextBox { VerticalContentAlignment=VerticalAlignment.Center, Focusable=host!=null };
                            if (host?.GetComponent<UnityEngine.UI.InputField>() is { } field)
                            {
                                edit.TextChanged+=(_,_)=> { if(!syncing && !field.readOnly)field.text=edit.Text; };
                                edit.LostKeyboardFocus+=(_,_)=>field.onEndEdit.Invoke(field.text);
                                edit.KeyDown+=(_,e)=> {if(e.Key==Key.Return) {e.Handled=true; Keyboard.ClearFocus();}};
                                edit.GotKeyboardFocus+=(_,_)=>field.Select();
                            }
                            control=edit;
                            break;
                    }
                }
                hud.Add((owner,spec,control,text));
                Panel.SetZIndex(control, FrameWork.UiManager.GetLayer(owner));
                ui.Children.Add(control);
            }
        }
    }

    bool syncing;
    void SyncControl(FrameworkElement control,GameObject owner,HudComponent spec,UiWidget widget)
    {
        control.IsEnabled=spec.Interactable && UiInput.Allows(owner);
        syncing=true;
        try
        {
            switch(control)
            {
                case Slider slider:
                    slider.Minimum=widget.Min;slider.Maximum=widget.Max;
                    slider.IsSnapToTickEnabled=widget.WholeNumbers;
                    slider.Orientation=widget.Direction>1?Orientation.Vertical:Orientation.Horizontal;
                    slider.IsDirectionReversed=widget.Direction is 1 or 3;
                    slider.Value=widget.Value;
                    break;
                case CheckBox toggle:
                    toggle.Content=spec.Text;toggle.IsChecked=widget.Checked;
                    break;
                case TextBox edit:
                    edit.MaxLength=Math.Max(0,widget.CharacterLimit);edit.IsReadOnly=widget.ReadOnly;
                    if(edit.Text!=spec.Text)edit.Text=spec.Text;
                    break;
                case Border frame when widget.Kind is UiKind.Image or UiKind.RawImage:
                    if(frame.Tag==widget.Picture)break;
                    frame.Tag=widget.Picture;
                    frame.Background=widget.Kind==UiKind.RawImage?null:BrushFor(spec.Color);
                    if(widget.Picture==null)break;
                    try
                    {
                        using var stream=new MemoryStream(widget.Picture,false);
                        var image=new System.Windows.Media.Imaging.BitmapImage();
                        image.BeginInit();image.CacheOption=System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                        image.StreamSource=stream;image.EndInit();image.Freeze();
                        var uv=widget.UV;
                        frame.Background=new ImageBrush(image) {
                            Viewbox=new(uv.X,1-uv.Y-uv.W,Math.Abs(uv.Z),Math.Abs(uv.W)),
                            Stretch=widget.PreserveAspect?Stretch.Uniform:Stretch.Fill };
                    }
                    catch(Exception ex) when(ex is IOException or ArgumentException or NotSupportedException or FormatException)
                    { CuiGuang.Debug.Log(ex.Message); }
                    break;
            }
        }
        finally {syncing=false;}
    }

    public void Draw(FlyCamera camera, float dt)
    {
        if (game == null || ActualWidth <= 1 || ActualHeight <= 1) return;
        if (hudVersion != FrameWork.FrameworkLauncher.UiVersion) BindHud(game.Scene);
        foreach (var (clip,frame) in video)
        {
            // The editor's pause button freezes scene time independently of PlaySession.Paused.
            if (frame.Attached(game.Scene)) frame.Step(ActualWidth,ActualHeight,game.Paused || dt <= 0);
            else { frame.Close(); video.Remove(clip); }
        }
        DrawHud();
        effects.Step(game.Scene, camera.View * camera.Projection((float)(ActualWidth / ActualHeight)), game.Paused ? 0 : dt);
    }

    // A separate, non-interactive instance previews canvas controls without creating
    // a play session, binding scripts or opening media files.
    public void DrawPreview(Scene scene, bool rebuild)
    {
        if (game != null) return;
        if (rebuild) BindHud(scene);
        if (ActualWidth > 0 && ActualHeight > 0) DrawHud();
    }

    public GameObject? PickPreview(Point point)
    {
        GameObject? hit = null;
        int top = int.MinValue;
        foreach (var (owner, _, control, _) in hud)
        {
            int layer = Panel.GetZIndex(control);
            if (layer < top || !control.IsVisible || !double.IsFinite(control.Width)) continue;
            if (new Rect(Canvas.GetLeft(control), Canvas.GetTop(control), control.Width, control.Height).Contains(point))
            {
                top = layer;
                hit = owner;
            }
        }
        return hit;
    }

    void DrawHud()
    {
        foreach (var (owner, spec, control, label) in hud)
        {
            bool visible = owner.ActiveInHierarchy && spec.Enabled && (!spec.OnlyOnWin || game?.Won == true);
            bool anchored = UiLayout.TryResolve(owner,(float)ActualWidth,(float)ActualHeight,out var box);
            if (anchored) visible &= box.Visible && box.Width > 0 && box.Height > 0;
            control.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible) continue;
            control.Opacity=UiLayout.Opacity(owner);
            if(spec.Widget is {} widget)SyncControl(control,owner,spec,widget);
            label.FontSize = anchored ? Math.Clamp(spec.FontSize * box.Scale, 1, 256) :
                Math.Clamp(spec.FontSize * Math.Min(1, ActualWidth / 1050), 10, 140);
            var text = spec.Text ?? "";
            if (game != null && text.Contains('{'))
            {
                if (text.Contains("{score}")) text = text.Replace("{score}",game.Score.ToString());
                if (text.Contains("{goal}")) text = text.Replace("{goal}",game.Goal.ToString());
                if (text.Contains("{time}")) text = text.Replace("{time}",(game.CompletionTime ?? game.Elapsed).ToString("0.0"));
                if (text.Contains("{state}")) text = text.Replace("{state}", game.Paused ? "暂停" : "运行");
            }
            if (game != null && spec.Kind == HudKind.Progress && spec.Widget==null)
            {
                int n = Math.Clamp((int)(12f * game.Score / Math.Max(1, game.Goal)), 0, 12);
                text += "   " + new string('▰', n) + new string('▱', 12 - n);
            }
            if (label.Text != text) label.Text = text;
            if (anchored)
            {
                Canvas.SetLeft(control,box.X);
                Canvas.SetTop(control,box.Y);
                control.Width = box.Width;
                control.Height = box.Height;
                if (spec.Widget is { Kind: UiKind.Image } image)
                {
                    if (image.Fill >= 1) control.Clip = null;
                    else
                    {
                        var clip = new Rect(0, 0, box.Width * Math.Max(0, image.Fill), box.Height);
                        if (control.Clip is not RectangleGeometry geometry || geometry.Rect != clip)
                            control.Clip = new RectangleGeometry(clip);
                    }
                }
                Panel.SetZIndex(control,box.SortingOrder + FrameWork.UiManager.GetLayer(owner));
            }
            else
            {
                if (!double.IsNaN(control.Width))
                {
                    control.Width = control.Height = double.NaN;
                    Panel.SetZIndex(control,FrameWork.UiManager.GetLayer(owner));
                }
                Canvas.SetLeft(control, Math.Clamp(spec.X,0,100) * ActualWidth / 100);
                Canvas.SetTop(control, Math.Clamp(spec.Y,0,100) * ActualHeight / 100);
            }
        }
    }

    sealed class VideoFrame(GameObject owner, VideoPlayerComponent clip, Canvas host, string? root)
    {
        MediaElement? element;
        VideoPlayerComponent.VideoPlayback? playback;
        bool playing;
        public bool Attached(Scene scene) => owner.Components.Contains(clip) && scene.Objects.Contains(owner);

        public void Suspend()
        {
            if (playback != null) playback.Suspended = true;
            if (!playing || element == null) return;
            playing = false;
            element.Pause();
        }

        public void Close()
        {
            playback = null;
            if (element == null) return;
            var control = element;
            element = null;
            playing = false;
            control.Close();
            host.Children.Remove(control);
        }

        void Open(VideoPlayerComponent.VideoPlayback request)
        {
            if (Runtime.RuntimeAssets.VideoPath(root,request.Source) is not { } file)
            {
                request.Failed("找不到项目视频  ·  " + request.Source);
                return;
            }
            playback = request;
            var control = element = new MediaElement
            {
                LoadedBehavior=MediaState.Manual, UnloadedBehavior=MediaState.Manual,
                Stretch=Stretch.Uniform, ScrubbingEnabled=true, IsMuted=clip.Mute, Volume=clip.Volume
            };
            control.MediaOpened += (_,_) =>
            {
                if (element != control || !request.Current) return;
                var duration = control.NaturalDuration;
                request.Opened(control.NaturalVideoWidth,control.NaturalVideoHeight,
                    duration.HasTimeSpan ? duration.TimeSpan.TotalSeconds : 0);
            };
            control.MediaFailed += (_,e) =>
            {
                if (element != control) return;
                request.Failed("视频解码失败  ·  " + e.ErrorException.Message);
                Close();
            };
            control.MediaEnded += (_,_) =>
            {
                if (element != control) return;
                if (!request.Ended()) { Close(); return; }
                control.Position = TimeSpan.Zero;
                if (clip.IsPlaying) control.Play();
            };
            host.Children.Add(control);
            control.Source = new Uri(file,UriKind.Absolute);
            if (request.Paused || request.Suspended) control.Pause();
        }

        static double Scale(float value,double extent) => float.IsFinite(value) ? Math.Clamp(value,0,100) * extent / 100 : 0;

        public void Step(double width, double height, bool paused)
        {
            var request = clip.Playback;
            if (request != playback) Close();
            if (request == null) return;
            var visible = clip.Enabled && owner.ActiveInHierarchy;
            request.Suspended = !visible || paused;
            try
            {
                if (element == null && visible) Open(request);
                if (element is not { } control || !request.Current) return;
                control.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                Canvas.SetLeft(control,Scale(clip.X,width));
                Canvas.SetTop(control,Scale(clip.Y,height));
                control.Width=Scale(clip.WidthPercent,width);
                control.Height=Scale(clip.HeightPercent,height);
                control.Volume=clip.Volume;
                control.IsMuted=clip.Mute;
                control.SpeedRatio=clip.PlaybackRate;
                if (playing != clip.IsPlaying)
                {
                    playing = clip.IsPlaying;
                    if (playing) control.Play(); else control.Pause();
                }
                if (request.TryGetSeek(out var seconds))
                {
                    control.Position=TimeSpan.FromSeconds(seconds);
                    request.ReportPosition(control.Position.TotalSeconds,true);
                }
                else if (request.Prepared && playing) request.ReportPosition(control.Position.TotalSeconds);
            }
            catch (Exception error)
            {
                request.Failed(error.GetBaseException().Message);
                Close();
            }
        }
    }

    internal static string? AudioPath(string? root, string relative) => Runtime.RuntimeAssets.AudioPath(root,relative);

    void PlaySound(AudioSourceComponent sound)
    {
        try
        {
            if (AudioPath(root,sound.File) is not { } path) { Debug.Log("音频文件缺失  ·  " + sound.File); return; }
            if (voices.Count >= 32) { voices[0].Close(); voices.RemoveAt(0); }
            var player = new MediaPlayer { Volume = Math.Clamp(sound.Volume, 0, 1) };
            voices.Add(player);
            player.MediaEnded += (_, _) =>
            {
                if (sound.Loop && voices.Contains(player)) { player.Position = TimeSpan.Zero; player.Play(); }
                else { player.Close(); voices.Remove(player); }
            };
            player.MediaFailed += (_, e) => { Debug.Log(e.ErrorException.Message); voices.Remove(player); player.Close(); };
            player.Open(new Uri(path)); player.Play();
        }
        catch (Exception ex) { Debug.Log(ex.Message); }
    }
    public void Dispose()
    {
        if (game != null) { game.PlayAudio = null; game.Burst = null; game = null; }
        foreach (var frame in video.Values) frame.Close();
        video.Clear();
        foreach (var sound in voices.ToArray()) sound.Close();
        voices.Clear(); ui.Children.Clear(); hud.Clear(); effects.Reset();
    }

    sealed class Effects : FrameworkElement
    {
        readonly SceneParticles particles = new();
        readonly Dictionary<string, Brush> colors = [];
        Matrix4x4 vp;

        public void Reset() { particles.Reset(); colors.Clear(); InvalidateVisual(); }
        public void Burst(Vector3 p) => particles.Burst(p);
        public void Step(Scene scene, Matrix4x4 viewProjection, float dt)
        {
            vp = viewProjection;
            bool redraw = particles.Items.Count != 0;
            particles.Step(scene,dt);
            if (redraw || particles.Items.Count > 0) InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc)
        {
            for (int i=0; i<particles.Items.Count; i++)
            {
                var p = particles.Items[i];
                var pt = Vector4.Transform(new Vector4(p.Position,1),vp);
                if (pt.W <= .01f || pt.Z < 0 || pt.Z > pt.W) continue;
                if (!colors.TryGetValue(p.Color,out var color)) colors[p.Color] = color = BrushFor(p.Color);
                double r = p.Size * (1 - p.Age/p.Life) * Math.Clamp(ActualWidth / 1500, .4, 1.8);
                dc.DrawEllipse(color,null,new Point((1+pt.X/pt.W)*ActualWidth*.5,(1-pt.Y/pt.W)*ActualHeight*.5),r,r);
            }
        }
    }
}
