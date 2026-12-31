using CuiGuang.Core;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace CuiGuang.StudioBridge;

/// <summary>One shared stereo output per play session. All gain is applied to decoded
/// samples in memory. The system mixer, device volume and mute state are never changed.</summary>
internal sealed class GameAudio : ISampleProvider, IDisposable
{
    const int Rate = 44100;
    readonly PlaySession session;
    readonly string root;
    readonly Func<IWavePlayer> createDevice;
    readonly List<Voice> voices = [];
    IWavePlayer? device;
    float[] scratch = [];
    bool closed;
    volatile bool paused;
    public bool Paused { get => paused; set => paused = value; }
    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);

    public GameAudio(PlaySession session, string projectRoot, Func<IWavePlayer>? outputFactory = null)
    {
        this.session = session;
        root = projectRoot;
        createDevice = outputFactory ?? (() => new WaveOutEvent { DesiredLatency = 85, NumberOfBuffers = 3 });
        session.PlayAudio += Play;
    }

    // Never hand an unvalidated URL, command or path to a media application.
    // Only local files below this project's Assets, without junctions or symlinks.
    static string LocalPath(string root, string file)
    {
        if (CuiGuang.Runtime.RuntimeAssets.AudioPath(root,file) is not { } path ||
            Path.GetExtension(path).ToLowerInvariant() is not (".wav" or ".mp3"))
            throw new InvalidDataException("找不到项目内的 WAV 或 MP3 文件。");
        return path;
    }

    void Play(AudioSourceComponent sound)
    {
        if (closed || !float.IsFinite(sound.Volume) || sound.Volume <= 0) return;
        Voice? pending = null;
        try
        {
            pending = new Voice(LocalPath(root, sound.File), sound.Loop, Math.Min(sound.Volume, 1));
            if (device == null)
            {
                var player = createDevice();
                try
                {
                    player.Init(new SampleToWaveProvider16(this));
                    player.Play();
                    device = player;
                }
                catch { player.Dispose(); throw; }
            }
            lock (voices)
            {
                if (voices.Count == 32) Remove(0);
                voices.Add(pending);
                pending = null;
            }
        }
        catch (Exception error)
        {
            CuiGuang.Debug.Log($"音频 {sound.File} · {error.Message}");
        }
        finally { pending?.Dispose(); }
    }

    sealed class Voice : IDisposable
    {
        readonly WaveStream stream;
        readonly ISampleProvider samples;
        readonly bool loop;
        public Voice(string file, bool loop, float volume)
        {
            this.loop = loop;
            stream = Path.GetExtension(file).Equals(".wav", StringComparison.OrdinalIgnoreCase)
                ? new WaveFileReader(file)
                : new Mp3FileReaderBase(file, static format => new AcmMp3FrameDecompressor(format));
            try
            {
                var format = stream.WaveFormat;
                if (format.Channels is not (1 or 2) || format.SampleRate is < 8000 or > 192000)
                    throw new InvalidDataException("请使用 8 至 192 kHz 单声道或双声道音频。");
                var source = stream.ToSampleProvider();
                if (format.Channels == 1) source = source.ToStereo();
                if (format.SampleRate != Rate) source = new WdlResamplingSampleProvider(source, Rate);
                samples = new VolumeSampleProvider(source) { Volume = volume };
            }
            catch { stream.Dispose(); throw; }
        }

        public int Read(float[] buffer, int count)
        {
            int written = 0;
            while (written < count)
            {
                int n = samples.Read(buffer, written, count - written);
                if (n == 0 && loop)
                {
                    stream.Position = 0;
                    n = samples.Read(buffer, written, count - written);
                }
                if (n == 0) break; // avoid spinning if a looping clip is empty
                written += n;
            }
            return written;
        }
        public void Dispose() => stream.Dispose();
    }

    void Remove(int index)
    {
        var voice = voices[index];
        voices.RemoveAt(index);
        voice.Dispose();
    }

    // Runs on the audio callback thread. Stream in bounded chunks, without
    // loading an entire soundtrack into memory or blocking the graphics thread.
    public int Read(float[] buffer, int offset, int count)
    {
        Array.Clear(buffer, offset, count);
        if (paused) return count;
        lock (voices)
        {
            if (scratch.Length < count) scratch = new float[count];
            for (int i = voices.Count - 1; i >= 0; --i)
            {
                int read;
                try { read = voices[i].Read(scratch, count); }
                catch (Exception error)
                {
                    CuiGuang.Debug.Log("音频解码失败 · " + error.Message);
                    read = 0;
                }
                for (int j = 0; j < read; j++) buffer[offset + j] += scratch[j];
                if (read < count) Remove(i);
            }
        }
        return count;
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        session.PlayAudio -= Play;
        try { device?.Dispose(); }
        catch (Exception error) { CuiGuang.Debug.Log("关闭音频失败 · " + error.Message); }
        lock (voices)
            while (voices.Count > 0) Remove(voices.Count - 1);
    }
}
