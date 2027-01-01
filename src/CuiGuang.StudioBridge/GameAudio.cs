using System.IO;
using CuiGuang.Core;
using CuiGuang.Core.Audio;
using CuiGuang.Runtime;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace CuiGuang.StudioBridge;

/// <summary>One shared stereo output per play session. All gain is applied to decoded
/// samples in memory. The system mixer, device volume and mute state are never changed.</summary>
internal sealed class GameAudio : ISampleProvider, IDisposable
{
    const int Rate = AudioEngine.SampleRate;
    static readonly Lazy<float[]> Thunder = new(AudioEngine.CreateThunder);
    const long MaxCachedWavBytes = 4 * 1024 * 1024;
    const int MaxCachedSamples = Rate * 2 * 15;
    const long MaxCacheTotalSamples = 16 * 1024 * 1024;
    readonly PlaySession session;
    readonly string root;
    readonly Func<IWavePlayer> createDevice;
    readonly AudioEngine mixer = new(headless: true);
    AudioMix? mix;
    readonly List<(AudioVoiceHandle Handle, GameObject Owner, AudioSourceComponent Sound)> attached = [];
    readonly Dictionary<string, CachedClip> wavCache = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> wavCacheOrder = [];
    long cachedTotalSamples;
    internal long CachedBytes { get { lock (wavCache) return cachedTotalSamples * sizeof(float); } }
    IWavePlayer? device;
    bool closed;
    volatile bool paused;
    public bool Paused { get => paused; set => paused = value; }
    public WaveFormat WaveFormat => mixer.WaveFormat;

    readonly record struct CachedClip(long LastWriteTicks, long Length, float[] Samples);

    public GameAudio(PlaySession session, string projectRoot, Func<IWavePlayer>? outputFactory = null)
    {
        this.session = session;
        root = projectRoot;
        createDevice = outputFactory ?? (() => new WaveOutEvent { DesiredLatency = 85, NumberOfBuffers = 3 });
        if (World.FindMainCamera(session.Scene) is { } main)
        {
            var camera = new FlyCamera();
            camera.Match(main);
            Sync(camera, false);
        }
        session.PlayAudio += Play;
        session.PlayThunder += PlayThunder;
    }

    // Never hand an unvalidated URL, command or path to a media application.
    // Only local files below this project's Assets, without junctions or symlinks.
    static string LocalPath(string root, string file)
    {
        if (RuntimeAssets.AudioPath(root,file) is not { } path)
            throw new InvalidDataException("找不到项目内的 WAV、MP3、M4A 或 WMA 文件。");
        return path;
    }

    float[]? TryGetCachedWav(string file)
    {
        if (!Path.GetExtension(file).Equals(".wav", StringComparison.OrdinalIgnoreCase)) return null;
        long length = GameFiles.Length(file);
        if (length > MaxCachedWavBytes) return null;
        // The mounted package is immutable for this play session.
        long ticks = GameFiles.IsPacked(file) ? 0 : File.GetLastWriteTimeUtc(file).Ticks;
        lock (wavCache)
        {
            if (wavCache.TryGetValue(file, out var hit) && hit.LastWriteTicks == ticks && hit.Length == length)
                return hit.Samples;
        }
        float[] decoded;
        using (var stream = GameFiles.OpenRead(file))
        using (var reader = new WaveFileReader(stream))
        {
            var format = reader.WaveFormat;
            if (format.Channels is not (1 or 2) || format.SampleRate is < 8000 or > 192000)
                throw new InvalidDataException("请使用 8 至 192 kHz 单声道或双声道音频。");
            var source = reader.ToSampleProvider();
            if (format.Channels == 1) source = source.ToStereo();
            if (format.SampleRate != Rate) source = new WdlResamplingSampleProvider(source, Rate);
            var chunk = new float[8192];
            var buffer = new List<float>((int)Math.Min(MaxCachedSamples, Math.Max(4096L, length)));
            int read;
            while ((read = source.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (buffer.Count + read > MaxCachedSamples) return null;
                for (int i = 0; i < read; i++) buffer.Add(chunk[i]);
            }
            decoded = buffer.ToArray();
        }
        lock (wavCache)
        {
            if (wavCache.TryGetValue(file, out var existing))
            {
                cachedTotalSamples -= existing.Samples.Length;
                wavCacheOrder.Remove(file);
            }
            while (cachedTotalSamples + decoded.Length > MaxCacheTotalSamples && wavCacheOrder.Count > 0)
            {
                string oldest = wavCacheOrder[0];
                wavCacheOrder.RemoveAt(0);
                if (wavCache.Remove(oldest, out var removed))
                    cachedTotalSamples -= removed.Samples.Length;
            }
            if (decoded.Length <= MaxCacheTotalSamples)
            {
                wavCache[file] = new CachedClip(ticks, length, decoded);
                wavCacheOrder.Add(file);
                cachedTotalSamples += decoded.Length;
            }
        }
        return decoded;
    }

    void EnsureOutput()
    {
        if (device != null) return;
        var player = createDevice();
        try
        {
            player.Init(new SampleToWaveProvider16(this));
            player.Play();
            device = player;
        }
        catch { player.Dispose(); throw; }
    }

    void PlayThunder(float volume)
    {
        if (closed || !float.IsFinite(volume) || volume<=0) return;
        AudioVoiceHandle handle = default;
        try
        {
            SyncMixer();
            handle = mixer.PlayPcm(Thunder.Value, new AudioPlayOptions { Volume=Math.Min(1,volume) });
            if (handle.IsValid) EnsureOutput();
        }
        catch (Exception error)
        {
            if (handle.IsValid) mixer.Stop(handle);
            CuiGuang.Debug.Log("雷声播放失败 · " + error.Message);
        }
    }

    void Play(AudioSourceComponent sound)
    {
        if (closed || !float.IsFinite(sound.Volume) || sound.Volume <= 0) return;
        AudioVoiceHandle handle = default;
        try
        {
            string path = LocalPath(root, sound.File);
            SyncMixer();
            var owner = sound.Spatial || sound.Loop
                ? session.Scene.Objects.FirstOrDefault(o => o.Components.Contains(sound))
                : null;
            var options = new AudioPlayOptions
            {
                Bus = sound.Bus,
                Position = sound.Spatial ? owner?.WorldPosition : null,
                MinDistance = sound.MinDistance,
                MaxDistance = sound.MaxDistance,
                Loop = sound.Loop,
                Volume = Math.Min(sound.Volume, 1),
                // The host caches small WAVs by file version. Other files stream directly.
                Stream = true
            };
            handle = TryGetCachedWav(path) is { Length: > 0 } cached
                ? mixer.PlayStereoPcm(cached, options)
                : mixer.Play(path, options);
            if (!handle.IsValid) throw new InvalidDataException("不支持的音频编码或文件损坏。");
            EnsureOutput();
            if (owner != null) attached.Add((handle, owner, sound));
        }
        catch (Exception error)
        {
            if (handle.IsValid) mixer.Stop(handle);
            CuiGuang.Debug.Log($"音频 {sound.File} · {error.Message}");
        }
    }

    // Scene data is read only on the main thread. The device callback receives
    // PCM and cached listener/emitter positions, never live GameObjects.
    public void Sync(FlyCamera listener, bool pause)
    {
        SyncMixer();
        Paused = pause;
        mixer.SetListener(listener.Position, listener.Forward, listener.Up);
        for (int i = attached.Count - 1; i >= 0; i--)
        {
            var (handle, owner, sound) = attached[i];
            if (!mixer.IsPlaying(handle)) attached.RemoveAt(i);
            else if (!owner.Components.Contains(sound) || !session.Scene.Objects.Contains(owner))
            {
                mixer.Stop(handle);
                attached.RemoveAt(i);
            }
            else if (sound.Spatial) mixer.SetPosition(handle, owner.WorldPosition);
        }
    }

    void SyncMixer()
    {
        if (mix == session.Mixer) return;
        mix = session.Mixer;
        mixer.SetBusVolume(AudioBus.Master, mix.Master);
        mixer.SetBusVolume(AudioBus.Music, mix.Music);
        mixer.SetBusVolume(AudioBus.Sfx, mix.Effects);
        mixer.SetBusVolume(AudioBus.Voice, mix.Voice);
    }

    public int Read(float[] buffer, int offset, int count)
    {
        if (!paused) return mixer.Read(buffer, offset, count);
        Array.Clear(buffer, offset, count);
        return count;
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        session.PlayAudio -= Play;
        session.PlayThunder -= PlayThunder;
        try { device?.Dispose(); }
        catch (Exception error) { CuiGuang.Debug.Log("关闭音频失败 · " + error.Message); }
        mixer.Dispose();
        attached.Clear();
        wavCache.Clear();
        wavCacheOrder.Clear();
        cachedTotalSamples = 0;
    }
}
