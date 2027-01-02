using System.Text.Json.Serialization;
using CuiGuang.Runtime;

namespace CuiGuang.Core;

/// <summary>Persistent playback settings. Only the currently bound host owns a decoder.</summary>
public sealed class VideoPlayerComponent : GameComponent
{
    public string File { get; set; } = "";
    public bool PlayOnStart { get; set; } = true;
    public bool Loop { get; set; }
    public bool Mute { get; set; }
    float volume = 1, rate = 1;
    public float Volume { get => volume; set => volume = float.IsFinite(value) ? Math.Clamp(value,0,1) : 0; }
    public float PlaybackRate { get => rate; set => rate = float.IsFinite(value) ? Math.Clamp(value,.25f,4) : 1; }
    /// <summary>Named render texture shared by RawImage and CaptureDisplay. Blank draws the screen overlay.</summary>
    public string TargetTexture { get; set => field = value?.Trim() ?? ""; } = "";
    /// <summary>Limit the longer edge of the next playback's output in pixels. Zero keeps the source resolution.</summary>
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public int MaxTextureSize { get; set => field = value <= 0 ? 0 : Math.Clamp(value,16,16384); }
    public float X { get; set; }
    public float Y { get; set; }
    public float WidthPercent { get; set; } = 100;
    public float HeightPercent { get; set; } = 100;

    public event Action? OnPrepared, OnCompleted, OnLoopPointReached;
    public event Action<double>? OnSeekCompleted;
    public event Action<double,double>? OnTimeChanged;
    public event Action<string>? OnError;

    internal void RemoveListeners(ScriptLibrary library)
    {
        OnPrepared = library.Detach(OnPrepared);
        OnCompleted = library.Detach(OnCompleted);
        OnLoopPointReached = library.Detach(OnLoopPointReached);
        OnSeekCompleted = library.Detach(OnSeekCompleted);
        OnTimeChanged = library.Detach(OnTimeChanged);
        OnError = library.Detach(OnError);
    }

    bool commanded;
    VideoPlayback? playback;
    [JsonIgnore] public VideoPlayback? Playback
    {
        get => playback;
        private set
        {
            var previous = playback;
            playback = value;
            previous?.ReleaseStream();
        }
    }
    [JsonIgnore] public string InitialSource => File;
    [JsonIgnore] public string CurrentSource => Playback?.Source ?? "";
    [JsonIgnore] public bool IsPlaying => Playback is { Paused:false, Suspended:false };
    [JsonIgnore] public bool IsLooping => Loop;
    [JsonIgnore] public bool IsPrepared => Playback?.Prepared == true;
    [JsonIgnore] public int VideoWidth => Playback?.Width ?? 0;
    [JsonIgnore] public int VideoHeight => Playback?.Height ?? 0;
    [JsonIgnore] public double DurationSeconds => Playback?.Duration ?? 0;
    [JsonIgnore] public double CurrentTimeSeconds => Playback?.Position ?? 0;
    [JsonIgnore] public float Progress => DurationSeconds > .001
        ? Math.Clamp((float)(CurrentTimeSeconds / DurationSeconds),0,1) : 0;

    public override void Start(GameObject owner)
    {
        if (!commanded && PlayOnStart && !string.IsNullOrWhiteSpace(File)) Play();
        // Includes components created or enabled after the scene was bound.
        PlaySession.NotifyUIChanged();
    }

    public override Component Clone() => new VideoPlayerComponent
    {
        Enabled=Enabled, File=File, PlayOnStart=PlayOnStart, Loop=Loop, Mute=Mute, Volume=Volume,
        PlaybackRate=PlaybackRate, TargetTexture=TargetTexture, MaxTextureSize=MaxTextureSize,
        X=X, Y=Y, WidthPercent=WidthPercent, HeightPercent=HeightPercent
    };

    public void Play() => Play(File,Loop);
    public void Play(string source, bool isLoop = false)
    {
        commanded = true;
        if (!ValidSource(source)) { Raise(OnError,"请使用 Assets 下支持的本地视频文件。"); return; }
        Loop = isLoop;
        Playback = new VideoPlayback(this,source);
    }
    /// <summary>The playback holds the original buffer. Keep its contents unchanged until playback stops.</summary>
    public void Play(byte[]? data, bool isLoop = false)
    {
        commanded = true;
        if (data is not { Length: > 0 }) { Raise(OnError,"视频数据不能为空。"); return; }
        Loop = isLoop;
        Playback = new VideoPlayback(this,"",data);
    }
    /// <summary>Transfers ownership of a readable, seekable stream to the player.
    /// Playback starts at offset zero and closes the stream on stop, failure or replacement.</summary>
    public void Play(Stream? stream, bool isLoop = false)
    {
        commanded = true;
        if (stream is not { CanRead:true, CanSeek:true })
        {
            stream?.Dispose();
            Raise(OnError,"视频流必须可读取并支持定位。");
            return;
        }
        Loop = isLoop;
        Playback = new VideoPlayback(this,"",stream:stream);
        Playback.TrackStream(PlaySession.Current);
    }
    public void Pause() { if (Playback is { } p) p.Paused = true; }
    public void Resume() { if (Playback is { } p) p.Paused = false; }
    public void Stop() { commanded = true; Playback = null; }
    public void Seek(float normalizedProgress)
    {
        if (Playback is { } p && float.IsFinite(normalizedProgress))
            p.RequestSeek(Math.Clamp(normalizedProgress,0,1),true);
    }
    public void SetTimeMs(long timeMs) => Playback?.RequestSeek(Math.Max(0,timeMs) * .001,false);
    public void SetVolume(float value01) => Volume = value01;
    public void SetMute(bool isMuted) => Mute = isMuted;
    public void SetPlaybackRate(float rate) => PlaybackRate = rate;
    public void SetLoop(bool isLoop) => Loop = isLoop;

    static bool ValidSource(string? source) => !string.IsNullOrWhiteSpace(source) &&
        RuntimeAssets.IsRuntimePath("Assets/" + source.Replace('\\','/')) &&
        RuntimeAssets.Video(Path.GetExtension(source).ToLowerInvariant());

    public static string? ResolveFile(string? projectRoot, string? source) => RuntimeAssets.VideoPath(projectRoot,source);

    /// <summary>Include all playable local clips, even those used only by game scripts.</summary>
    public static void ExportVideos(Scene scene, string? root, string destination)
    {
        foreach (var owner in scene.Objects)
            foreach (var component in owner.Components)
                if (component is VideoPlayerComponent clip && !string.IsNullOrWhiteSpace(clip.File) && ResolveFile(root,clip.File)==null)
                    throw new FileNotFoundException("视频不在项目中，请重新导入  ·  " + clip.File);
        if (string.IsNullOrWhiteSpace(root)) return;
        foreach (var entry in RuntimeAssets.Enumerate(Path.GetFullPath(root)).Where(e=>ValidSource(e.Relative)).ToArray())
            entry.CopyTo(destination);
    }

    static void Raise(Action? callback)
    {
        try { callback?.Invoke(); } catch (Exception e) { Debug.Log(e.GetBaseException().Message); }
    }
    static void Raise<T>(Action<T>? callback,T value)
    {
        try { callback?.Invoke(value); } catch (Exception e) { Debug.Log(e.GetBaseException().Message); }
    }

    /// <summary>One decoder request. Late callbacks from stopped or replaced sources are ignored.</summary>
    public sealed class VideoPlayback
    {
        readonly VideoPlayerComponent player;
        double? seek;
        bool normalized;
        double lastReport = -1;

        IDisposable? streamOwner;
        PlaySession? session;
        internal VideoPlayback(VideoPlayerComponent player, string source, byte[]? data = null, Stream? stream = null)
        {
            this.player=player; Source=source; Data=data; streamOwner=stream;
            MaxTextureSize=player.MaxTextureSize;
        }
        public string Source { get; }
        public int MaxTextureSize { get; }
        [JsonIgnore] public byte[]? Data { get; }
        public bool HasStream => streamOwner != null;
        // Before the first frame the request owns the stream. Once bound, the
        // decoder must stop its read callbacks before closing the stream.
        public Stream BindStream(IDisposable decoder)
        {
            if (streamOwner is not Stream input) throw new InvalidOperationException("视频流已绑定或已关闭。");
            streamOwner = decoder;
            return input;
        }
        internal void TrackStream(PlaySession? current)
        {
            if (!HasStream || current == null || session == current) return;
            session?.VideoStreams.Remove(this);
            session = current;
            session.VideoStreams.Add(this);
        }
        internal void ReleaseStream()
        {
            if (streamOwner == null) return;
            session?.VideoStreams.Remove(this);
            session = null;
            var owner = streamOwner;
            streamOwner = null;
            try { owner.Dispose(); }
            catch (Exception error) { Debug.Log(error.GetBaseException().Message); }
        }
        internal void StopStream(bool stopping)
        {
            if (Current && (stopping || streamOwner is Stream &&
                !session!.Scene.Objects.Any(o => o.Components.Contains(player)))) player.Stop();
        }
        public bool Current => player.Playback == this;
        public bool Paused { get; internal set; }
        public bool Suspended { get; set; }
        public bool Prepared { get; private set; }
        public int Width { get; private set; }
        public int Height { get; private set; }
        public double Duration { get; private set; }
        public double Position { get; private set; }
        internal void RequestSeek(double value,bool fraction) { seek=value; normalized=fraction; }

        public void Opened(int width,int height,double duration)
        {
            if (!Current || Prepared) return;
            if (width <= 0 || height <= 0) { Failed("视频没有可解码的图像轨道。"); return; }
            Width=width; Height=height;
            Duration=double.IsFinite(duration) ? Math.Max(0,duration) : 0;
            Prepared=true;
            Raise(player.OnPrepared);
        }
        public bool TryGetSeek(out double seconds)
        {
            seconds = 0;
            if (!Current || !Prepared || seek == null || Duration <= 0) return false;
            seconds = Math.Clamp(normalized ? seek.Value * Duration : seek.Value,0,Duration);
            seek = null;
            return true;
        }
        public void ReportPosition(double seconds,bool sought = false)
        {
            if (!Current || !double.IsFinite(seconds)) return;
            Position = Math.Max(0,seconds);
            if (sought) Raise(player.OnSeekCompleted,Position);
            if (!Current || (!sought && Math.Abs(lastReport - Position) < .03)) return;
            lastReport=Position;
            try { player.OnTimeChanged?.Invoke(Position,Duration); }
            catch (Exception e) { Debug.Log(e.GetBaseException().Message); }
        }
        public bool Ended()
        {
            if (!Current) return false;
            if (player.Loop)
            {
                Position=0;
                Raise(player.OnLoopPointReached);
                return Current;
            }
            player.Playback = null;
            Raise(player.OnCompleted);
            return false;
        }
        public void Failed(string error)
        {
            if (!Current) return;
            player.Playback = null;
            Debug.Log(error);
            Raise(player.OnError,error);
        }
    }
}
