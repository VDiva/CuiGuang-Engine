using CuiGuang.Core;
using CuiGuang.Core.Audio;
using CuiGuang.PlayKit.Effects;
using NAudio.Wave;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelAction
{
    // RMS envelope over the actual frame windows. Bound both decoded duration and allocation.
    public int GenerateMouth(string expression, int start, string wave, float gain, float threshold)
    {
        if (string.IsNullOrWhiteSpace(expression) || start < 0 || start >= EndFrame ||
            gain is not (>0 and <=10) || threshold is not (>=0 and <1))
            throw new InvalidDataException("请选口型表情，起点须早于末帧，增益大于 0 且不超过 10，底噪范围为 0 到 1 之间。");
        if (!Path.GetExtension(wave).Equals(".wav",StringComparison.OrdinalIgnoreCase) || new FileInfo(wave).Length > (64L << 20))
            throw new InvalidDataException("请选择不超过 64 MiB 的 WAV 文件。");
        using var input = new WaveFileReader(wave);
        int rate = input.WaveFormat.SampleRate, channels = input.WaveFormat.Channels;
        if (rate is < 8000 or > 192000 || channels is <1 or >2 ||
            input.WaveFormat.Encoding is not (WaveFormatEncoding.Pcm or WaveFormatEncoding.IeeeFloat))
            throw new InvalidDataException("请使用单声道或立体声 PCM / 浮点 WAV，采样率 8000 到 192000 Hz。");
        var samples = input.ToSampleProvider();
        var buffer = new float[(int)Math.Ceiling((double)rate/Fps)*channels];
        int duration = Math.Min(EndFrame-start, (int)Math.Ceiling(input.TotalTime.TotalSeconds*Fps));
        if (duration <= 0 || duration >= ModelDocument.MaxKeys || duration > 180*Fps)
            throw new InvalidOperationException("请裁剪至三分钟、16383 帧以内。");
        var energy = new float[duration];
        for (int i = 0; i < duration; ++i)
        {
            int count = (int)(((long)(i+1)*rate/Fps) - ((long)i*rate/Fps))*channels;
            int n = 0;
            while (n < count)
            {
                int received = samples.Read(buffer,n,count-n);
                if (received == 0) break;
                n += received;
            }
            double sum = 0;
            for (int k = 0; k < n; k++)
            {
                if (!float.IsFinite(buffer[k])) throw new InvalidDataException("音频数据无效。");
                sum += (double)buffer[k]*buffer[k];
            }
            if (n > 0) energy[i] = (float)Math.Sqrt(sum/n);
        }
        float peak = energy.Max();
        if (!(peak > 1e-5f)) throw new InvalidDataException("选中区间内未检测到声音。");
        int last = start+duration;
        if (Expressions.TryGetValue(expression,out var old))
            foreach (int at in old.Keys.Where(f => f >= start && f <= last).ToArray()) old.Remove(at);
        if (start > 0 && !(old?.ContainsKey(start-1) ?? false)) SetExpression(expression,start-1,0);
        float v = 0;
        for (int i = 0; i < duration; ++i)
        {
            float target = Math.Clamp(gain*(energy[i]/peak-threshold)/(1-threshold),0,1);
            float response = 1-MathF.Exp(-(target > v ? 60 : 22)/(float)Fps);
            v = float.Lerp(v,target,response);
            SetExpression(expression,start+i,v < .01f ? 0 : v);
        }
        SetExpression(expression,last,0);
        return last;
    }
}

internal sealed partial class ModelStudio
{
    AudioEngine? cueAudio;
    bool eventPreview;
    int? voiceFrame;
    string? cachedGraph;
    FxGraph? graphCue;

    void ReleaseEventPreview()
    {
        cueAudio?.Dispose();
        cueAudio = null;
        eventPreview = false;
        graphCue = null;
        cachedGraph = null;
        voiceFrame = null;
    }

    string ResolveCue(string asset)
    {
        if (projectRoot == null || !AnimatorComponent.IsClipAsset(asset))
            throw new InvalidOperationException("需要当前项目 Assets 目录下的音效或特效文件。");
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
        string file = Path.GetFullPath(asset,root);
        if (!File.Exists(file) || !Path.GetRelativePath(root,file).Replace('\\','/').Equals(asset,StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException("事件资源缺失或路径无效。",asset);
        for (var path = file; path != null && !path.Equals(root,StringComparison.OrdinalIgnoreCase); path = Path.GetDirectoryName(path))
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("事件资源不能引用链接目录或链接文件。");
        return file;
    }

    static bool Wave(ModelActionEvent e) => e.Asset?.EndsWith(".wav",StringComparison.OrdinalIgnoreCase) == true;
    static bool IsEffectCue(ModelActionEvent e) => e.Asset?.EndsWith(".cgfx",StringComparison.OrdinalIgnoreCase) == true;

    void PreviewCueAudio(IEnumerable<ModelActionEvent> cues)
    {
        if (!eventPreview) return;
        foreach (var e in cues.Where(e => e.Asset != null && !IsEffectCue(e)).Take(4))
        {
            try
            {
                string file = ResolveCue(e.Asset!);
                if (Path.GetExtension(file).ToLowerInvariant() is not (".wav" or ".mp3" or ".m4a"))
                    throw new InvalidDataException("试听支持 WAV、MP3 与 M4A。");
                cueAudio ??= new AudioEngine(headless:checking);
                var sound = cueAudio.Play(file,new() { Volume=.55f, Stream=true });
                if (!sound.IsValid) throw new InvalidDataException("无法解码事件音频。");
            }
            catch (Exception ex) { Tell(ex.GetBaseException().Message,true); }
        }
    }

    void PrepareCues()
    {
        var events = CurrentAction.Events;
        if (events.Count == 0) return;
        view.CueBone = CurveBone;
        var active = events.Where(e => e.Frame <= frame && frame-e.Frame <= .45f*model.Fps).MaxBy(e => e.Frame);
        if (active != null) view.Cue = (active.Name, (frame-active.Frame)/(.45f*model.Fps));
        if (!eventPreview) return;
        var effect = events.Where(e => IsEffectCue(e) && e.Frame <= frame && frame-e.Frame <= 3*model.Fps).MaxBy(e => e.Frame);
        if (effect?.Asset is not {} path) return;
        try
        {
            if (cachedGraph != path)
            {
                cachedGraph = path;
                graphCue = null;
                graphCue = FxGraph.Load(ResolveCue(path));
            }
            if (graphCue != null)
                view.CueParticles = FxSampler.At(graphCue,(frame-effect.Frame)/(float)model.Fps).Take(384).ToArray();
        }
        catch (Exception ex) { graphCue = null; Tell("特效预览  ·  "+ex.GetBaseException().Message,true); }
    }

    void CueTools()
    {
        inspector.Children.Add(Wrap(eventPreview ? "关闭声音与粒子预览" : "启用声音与粒子预览", () =>
        {
            if (eventPreview) ReleaseEventPreview();
            else eventPreview = true;
            Refresh();
        },eventPreview));
        inspector.Children.Add(Note("视口在所选骨尾提示事件。开启后，播放经过事件帧会试听 WAV、MP3、M4A，拖动可预览最近的 .cgfx 粒子。"));
    }

    void LipTools()
    {
        var cues = CurrentAction.Events.Where(Wave).OrderBy(e => e.Frame).ToArray();
        Section(inspector, "对白口型");
        if (cues.Length == 0)
        {
            inspector.Children.Add(Note("把项目中的 WAV 拖到时间轴，再选择张嘴形态键，即可按声音强弱生成口型。"));
            return;
        }
        int index = Array.FindIndex(cues,e => e.Frame == (voiceFrame ?? frame));
        var source = new System.Windows.Controls.ComboBox
        {
            ItemsSource = cues.Select(e => $"{e.Frame} f    {e.Name}").ToArray(), SelectedIndex = Math.Max(0,index)
        };
        source.SelectionChanged += (_,_) => { if (source.SelectedIndex >= 0) voiceFrame = cues[source.SelectedIndex].Frame; };
        inspector.Children.Add(source);
        var gain = Numeric(inspector,"张嘴增益",1.25f,"mouth.gain");
        var noise = Numeric(inspector,"底噪",.06f,"mouth.noise");
        inspector.Children.Add(Wrap("从 WAV 生成选中表情曲线", () =>
        {
            if (selectedExpression == null || expressions?.Names.Contains(selectedExpression) != true)
                throw new InvalidOperationException("请先选择已有的张嘴形态键。");
            var e = cues[source.SelectedIndex];
            string file = ResolveCue(e.Asset!);
            Edit(() =>
            {
                if (model.Keys.Count == 0) model.SetPose(0,model.SamplePose(0));
                CurrentAction.GenerateMouth(selectedExpression,e.Frame,file,gain(),noise());
                frame = e.Frame;
            }, "已按对白音量生成口型。按播放并启用声音预览可检查同步。");
        }));
        inspector.Children.Add(Note("从事件帧起覆盖选中表情在音频范围内的强度，最长到片段末尾。可撤销或在时间轴微调。"));
    }
}
