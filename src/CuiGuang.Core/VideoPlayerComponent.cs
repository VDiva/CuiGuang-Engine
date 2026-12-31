using System.Text.Json.Serialization;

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
    public float X { get; set; }
    public float Y { get; set; }
    public float WidthPercent { get; set; } = 100;
    public float HeightPercent { get; set; } = 100;

    public event Action? OnPrepared, OnCompleted, OnLoopPointReached;
    public event Action<double>? OnSeekCompleted;
    public event Action<double,double>? OnTimeChanged;
    public event Action<string>? OnError;

    bool commanded;
    [JsonIgnore] public VideoPlayback? Playback { get; private set; }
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
        global::FrameWork.FrameworkLauncher.NotifyUIChanged();
    }

    public override Component Clone() => new VideoPlayerComponent
    {
        Enabled=Enabled, File=File, PlayOnStart=PlayOnStart, Loop=Loop, Mute=Mute, Volume=Volume,
        PlaybackRate=PlaybackRate, X=X, Y=Y, WidthPercent=WidthPercent, HeightPercent=HeightPercent
    };

    public void Play() => Play(File,Loop);
    public void Play(string source, bool isLoop = false)
    {
        commanded = true;
        if (RelativePath(source) == null) { Raise(OnError,"视频必须是 Assets 下的本地 MP4、M4V、WMV 或 AVI 文件。"); return; }
        Loop = isLoop;
        Playback = new VideoPlayback(this,source);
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

    static string? RelativePath(string? source)
    {
        if (string.IsNullOrWhiteSpace(source) || source.Contains(':') || source.Contains('\0')) return null;
        var relative = source.Replace('\\','/');
        if (relative.Split('/').Any(p => p.Length == 0 || p is "." or ".." || p.EndsWith(' ') || p.EndsWith('.')))
            return null;
        if (Path.GetExtension(relative).ToLowerInvariant() is not (".mp4" or ".m4v" or ".wmv" or ".avi")) return null;
        return relative.StartsWith("Assets/",StringComparison.OrdinalIgnoreCase) ? relative : "Assets/StreamingAssets/" + relative;
    }

    public static string? ResolveFile(string? projectRoot, string? source)
    {
        if (string.IsNullOrWhiteSpace(projectRoot) || RelativePath(source) is not { } relative) return null;
        try
        {
            var path = Path.GetFullPath(projectRoot);
            if (path.StartsWith(@"\\",StringComparison.Ordinal)) return null;
            // Validate parents before accessing a child through a junction or symlink.
            foreach (var part in relative.Split('/'))
            {
                path = Path.Combine(path,part);
                if ((System.IO.File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
            }
            return System.IO.File.Exists(path) ? path : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return null; }
    }

    /// <summary>Include scene references and local StreamingAssets clips used directly by game scripts.</summary>
    public static void ExportVideos(Scene scene, string? root, string destination)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var owner in scene.Objects)
            foreach (var component in owner.Components)
                if (component is VideoPlayerComponent clip && !string.IsNullOrWhiteSpace(clip.File))
                    paths.Add(ResolveFile(root,clip.File) ??
                        throw new FileNotFoundException("视频不在项目中，请重新导入  ·  " + clip.File));
        if (string.IsNullOrWhiteSpace(root)) return;
        var assets = Path.Combine(root,"Assets");
        var folder = Path.Combine(assets,"StreamingAssets");
        if (Directory.Exists(assets) && !System.IO.File.GetAttributes(assets).HasFlag(FileAttributes.ReparsePoint) &&
            Directory.Exists(folder) && !System.IO.File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories=true, IgnoreInaccessible=false,
                AttributesToSkip=FileAttributes.Hidden | FileAttributes.ReparsePoint | FileAttributes.System
            };
            foreach (var path in Directory.EnumerateFiles(folder,"*",options))
                if (ResolveFile(root,Path.GetRelativePath(root,path)) is { } local) paths.Add(local);
        }
        foreach (var path in paths)
        {
            var target = Path.Combine(destination,Path.GetRelativePath(root,path));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            System.IO.File.Copy(path,target);
        }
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

        internal VideoPlayback(VideoPlayerComponent player, string source) { this.player=player; Source=source; }
        public string Source { get; }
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
