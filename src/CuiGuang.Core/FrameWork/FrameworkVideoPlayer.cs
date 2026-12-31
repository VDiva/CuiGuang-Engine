using CuiGuang.Core;

namespace FrameWork.Video;

/// <summary>Script API for project clips, seekable streams and in-memory video.</summary>
public sealed class FrameworkVideoPlayer : UnityEngine.Component
{
    public VideoPlayerComponent Player => (VideoPlayerComponent)Backing!;
    public string BackendName => "LibVLC";
    public bool IsPlaying => Player.IsPlaying;
    public bool IsLooping => Player.IsLooping;
    public bool IsPrepared => Player.IsPrepared;
    public string InitialSource => Player.InitialSource;
    public string CurrentSource => Player.CurrentSource;
    public int VideoWidth => Player.VideoWidth;
    public int VideoHeight => Player.VideoHeight;
    public double DurationSeconds => Player.DurationSeconds;
    public double CurrentTimeSeconds => Player.CurrentTimeSeconds;
    public float Progress => Player.Progress;
    public event Action? OnPrepared { add => Player.OnPrepared += value; remove => Player.OnPrepared -= value; }
    public event Action? OnCompleted { add => Player.OnCompleted += value; remove => Player.OnCompleted -= value; }
    public event Action? OnLoopPointReached { add => Player.OnLoopPointReached += value; remove => Player.OnLoopPointReached -= value; }
    public event Action<double>? OnSeekCompleted { add => Player.OnSeekCompleted += value; remove => Player.OnSeekCompleted -= value; }
    public event Action<double,double>? OnTimeChanged { add => Player.OnTimeChanged += value; remove => Player.OnTimeChanged -= value; }
    public event Action<string>? OnError { add => Player.OnError += value; remove => Player.OnError -= value; }
    public void Play() => Player.Play();
    public void Play(UnityEngine.Video.VideoClip? clip, bool isLoop = false) => Player.Play(clip,isLoop);
    public void Play(string source, bool isLoop = false) => Player.Play(source,isLoop);
    public void Play(byte[]? data, bool isLoop = false) => Player.Play(data,isLoop);
    /// <summary>The player takes ownership of the stream, including while it is paused.</summary>
    public void Play(Stream stream, bool isLoop = false) => Player.Play(stream,isLoop);
    public void Pause() => Player.Pause();
    public void Resume() => Player.Resume();
    public void Stop() => Player.Stop();
    public void Seek(float normalizedProgress) => Player.Seek(normalizedProgress);
    public void SetTimeMs(long timeMs) => Player.SetTimeMs(timeMs);
    public void SetVolume(float value01) => Player.SetVolume(value01);
    public void SetMute(bool isMuted) => Player.SetMute(isMuted);
    public void SetPlaybackRate(float rate) => Player.SetPlaybackRate(rate);
    public void SetLoop(bool isLoop) => Player.SetLoop(isLoop);
}
