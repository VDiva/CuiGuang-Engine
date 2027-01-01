using System.Numerics;
using CuiGuang.Runtime;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace CuiGuang.Core.Audio;

/// <summary>Audio mixing bus categories.</summary>
public enum AudioBus
{
    Master,
    Music,
    Sfx,
    Voice
}

/// <summary>Opaque handle referencing an active voice inside an <see cref="AudioEngine"/>.</summary>
public readonly record struct AudioVoiceHandle(int Id)
{
    public bool IsValid => Id > 0;
    public static readonly AudioVoiceHandle Invalid = new(0);
}

/// <summary>Playback parameters for starting a 2D or 3D spatialized sound.</summary>
public sealed class AudioPlayOptions
{
    public AudioBus Bus { get; set; } = AudioBus.Sfx;
    /// <summary>World position for 3D spatialized playback; null plays 2D centered.</summary>
    public Vector3? Position { get; set; }
    public float Volume { get; set; } = 1f;
    public float Pitch { get; set; } = 1f;
    public bool Loop { get; set; }
    public bool Occluded { get; set; }
    public float MinDistance { get; set; } = 1.5f;
    public float MaxDistance { get; set; } = 45f;
    public float Rolloff { get; set; } = 1f;
    /// <summary>Force streaming from the audio source instead of preloading into PCM cache.</summary>
    public bool Stream { get; set; }
}

/// <summary>
/// Pure, WPF-free NAudio 3D runtime audio engine with preloaded PCM SFX caching,
/// streaming .wav/.mp3 playback, true 3D listener-basis spatialization with low-pass occlusion,
/// mixing buses (Master/Music/Sfx/Voice), voice pooling, soft limiting, and headless no-op safety.
/// </summary>
public sealed class AudioEngine : ISampleProvider, IDisposable
{
    public const int SampleRate = 44100;
    public const int MaxVoices = 64;
    const long PreloadByteLimit = 2 * 1024 * 1024; // 2 MB threshold for auto-streaming

    sealed class Voice
    {
        public int Id;
        public AudioBus Bus;
        public float[]? CachedPcm;
        public AudioInput? StreamReader;
        public ISampleProvider? StreamProvider;
        public bool StreamStereo;
        public double Cursor;
        public bool Is3D;
        public Vector3 Position;
        public float Volume = 1f;
        public float Pitch = 1f;
        public bool Loop;
        public bool Paused;
        public bool Occluded;
        public float MinDistance = 1.5f;
        public float MaxDistance = 45f;
        public float Rolloff = 1f;
        public float FilterL, FilterR;
        public int FadeRemaining = -1;
        public int FadeTotal = 1;
        public bool Finished;

        public void Reset()
        {
            DisposeStream();
            Id = 0;
            CachedPcm = null;
            Cursor = 0;
            Is3D = false;
            Position = default;
            Volume = 1f;
            Pitch = 1f;
            Loop = false;
            Paused = false;
            Occluded = false;
            MinDistance = 1.5f;
            MaxDistance = 45f;
            Rolloff = 1f;
            FilterL = FilterR = 0f;
            FadeRemaining = -1;
            FadeTotal = 1;
            Finished = false;
        }

        public void DisposeStream()
        {
            StreamProvider = null;
            try { StreamReader?.Dispose(); } catch { }
            StreamReader = null;
            StreamStereo = false;
        }
    }

    readonly object sync = new();
    readonly List<Voice> activeVoices = [];
    readonly Stack<Voice> voicePool = new();
    readonly Dictionary<string, float[]> pcmCache = new(StringComparer.OrdinalIgnoreCase);
    readonly float[] busVolumes = [1f, 0.8f, 1f, 1f]; // Master, Music, Sfx, Voice
    readonly bool[] busMuted = new bool[4];
    float[] streamScratch = new float[2048];

    WaveOutEvent? output;
    Vector3 listenerPos;
    Vector3 listenerForward = -Vector3.UnitZ;
    Vector3 listenerRight = Vector3.UnitX;
    int nextVoiceId = 1;
    bool disposed;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 2);
    public bool IsHeadless { get; private set; }
    public string? DeviceError { get; private set; }
    public int ActiveVoiceCount { get { lock (sync) return activeVoices.Count; } }
    public int CachedClipCount { get { lock (sync) return pcmCache.Count; } }

    public AudioEngine(bool headless = false, bool autoStart = true)
    {
        IsHeadless = headless || !OperatingSystem.IsWindows();
        if (autoStart && !IsHeadless) Start();
    }

    public void Start()
    {
        if (disposed || IsHeadless || output != null) return;
        try
        {
            output = new WaveOutEvent { DesiredLatency = 75, NumberOfBuffers = 3 };
            output.Init(new SampleToWaveProvider16(this));
            output.Play();
        }
        catch (Exception ex)
        {
            // Gracefully degrade to headless stub when no audio device exists (e.g. dedicated server / CI).
            DeviceError = ex.Message;
            IsHeadless = true;
            try { output?.Dispose(); } catch { }
            output = null;
        }
    }

    public void SetListener(Vector3 position, Vector3 forward, Vector3? up = null)
    {
        var fwd = forward.LengthSquared() > 1e-10f ? Vector3.Normalize(forward) : -Vector3.UnitZ;
        var upVec = up is { } u && u.LengthSquared() > 1e-10f ? Vector3.Normalize(u) : Vector3.UnitY;
        var right = Vector3.Cross(fwd, upVec);
        if (right.LengthSquared() < 1e-10f)
            right = Vector3.Cross(fwd, MathF.Abs(fwd.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
        right = Vector3.Normalize(right);
        lock (sync)
        {
            listenerPos = position;
            listenerForward = fwd;
            listenerRight = right;
        }
    }

    public void SetBusVolume(AudioBus bus, float volume)
    {
        lock (sync) busVolumes[(int)bus] = Math.Clamp(float.IsFinite(volume) ? volume : 0f, 0f, 2f);
    }

    public float GetBusVolume(AudioBus bus) { lock (sync) return busVolumes[(int)bus]; }

    public void SetBusMuted(AudioBus bus, bool muted) { lock (sync) busMuted[(int)bus] = muted; }

    public bool IsBusMuted(AudioBus bus) { lock (sync) return busMuted[(int)bus]; }

    public bool Preload(string filePath)
    {
        if (disposed || string.IsNullOrWhiteSpace(filePath) || !GameFiles.Exists(filePath)) return false;
        lock (sync)
            if (pcmCache.ContainsKey(filePath)) return true;

        var decoded = TryDecodeMonoPcm(filePath);
        if (decoded == null || decoded.Length == 0) return false;
        lock (sync) pcmCache[filePath] = decoded;
        return true;
    }

    public void UnloadClip(string filePath)
    {
        lock (sync) pcmCache.Remove(filePath);
    }

    public void ClearCache()
    {
        lock (sync) pcmCache.Clear();
    }

    // Preserve the original public signature for existing compiled scripts.
    public AudioVoiceHandle Play(AudioSourceComponent source, Vector3? position, AudioBus bus) =>
        Play(source, position, (AudioBus?)bus);

    public AudioVoiceHandle Play(AudioSourceComponent source, Vector3? position = null, AudioBus? bus = null)
    {
        if (source == null || string.IsNullOrWhiteSpace(source.File)) return AudioVoiceHandle.Invalid;
        return Play(source.File, new AudioPlayOptions
        {
            Bus = bus ?? source.Bus,
            Position = position,
            Volume = source.Volume,
            Loop = source.Loop,
            MinDistance = source.MinDistance,
            MaxDistance = source.MaxDistance,
            Stream = (bus ?? source.Bus) == AudioBus.Music
        });
    }

    public AudioVoiceHandle Play(string filePath, AudioPlayOptions? options = null)
    {
        if (disposed || string.IsNullOrWhiteSpace(filePath) || !GameFiles.Exists(filePath))
            return AudioVoiceHandle.Invalid;

        options ??= new AudioPlayOptions();
        bool shouldStream = options.Stream || options.Bus == AudioBus.Music;
        if (!shouldStream)
        {
            try
            {
                if (GameFiles.Length(filePath) > PreloadByteLimit) shouldStream = true;
            }
            catch { return AudioVoiceHandle.Invalid; }
        }

        if (shouldStream)
        {
            if (!TryOpenStream(filePath, options.Position == null, out var reader, out var provider, out bool stereo))
                return AudioVoiceHandle.Invalid;
            lock (sync)
            {
                if (disposed)
                {
                    reader?.Dispose();
                    return AudioVoiceHandle.Invalid;
                }
                var voice = RentVoice(options);
                voice.StreamReader = reader;
                voice.StreamProvider = provider;
                voice.StreamStereo = stereo;
                activeVoices.Add(voice);
                return new AudioVoiceHandle(voice.Id);
            }
        }

        float[]? pcm;
        lock (sync) pcmCache.TryGetValue(filePath, out pcm);
        if (pcm == null)
        {
            pcm = TryDecodeMonoPcm(filePath);
            if (pcm == null || pcm.Length == 0) return AudioVoiceHandle.Invalid;
            lock (sync) pcmCache[filePath] = pcm;
        }
        return PlayPcm(pcm, options);
    }

    public AudioVoiceHandle PlayPcm(float[] monoSamples, AudioPlayOptions? options = null) =>
        PlaySamples(monoSamples, false, options);

    /// <summary>Interleaved 44.1 kHz stereo samples. The buffer is shared until playback stops.</summary>
    public AudioVoiceHandle PlayStereoPcm(float[] samples, AudioPlayOptions? options = null) =>
        PlaySamples(samples, true, options);

    AudioVoiceHandle PlaySamples(float[] samples, bool stereo, AudioPlayOptions? options)
    {
        if (disposed || samples == null || samples.Length == 0 || stereo && samples.Length % 2 != 0)
            return AudioVoiceHandle.Invalid;
        options ??= new AudioPlayOptions();
        lock (sync)
        {
            var voice = RentVoice(options);
            voice.CachedPcm = samples;
            voice.StreamStereo = stereo;
            activeVoices.Add(voice);
            return new AudioVoiceHandle(voice.Id);
        }
    }

    public void Pause(AudioVoiceHandle handle)
    {
        lock (sync) if (FindVoice(handle) is { } v) v.Paused = true;
    }

    public void Resume(AudioVoiceHandle handle)
    {
        lock (sync) if (FindVoice(handle) is { } v) v.Paused = false;
    }

    public void Stop(AudioVoiceHandle handle, float fadeSeconds = 0f)
    {
        lock (sync)
        {
            if (FindVoice(handle) is not { } v) return;
            if (fadeSeconds <= 0.001f)
            {
                v.Finished = true;
                activeVoices.Remove(v);
                ReleaseVoice(v);
            }
            else
            {
                StartFade(v, fadeSeconds);
            }
        }
    }

    public void FadeOut(AudioVoiceHandle handle, float seconds) => Stop(handle, MathF.Max(0.01f, seconds));

    public void StopAll(AudioBus? bus = null, float fadeSeconds = 0f)
    {
        lock (sync)
        {
            for (int i = activeVoices.Count - 1; i >= 0; i--)
            {
                var v = activeVoices[i];
                if (bus.HasValue && bus.Value != AudioBus.Master && v.Bus != bus.Value) continue;
                if (fadeSeconds <= 0.001f)
                {
                    activeVoices.RemoveAt(i);
                    ReleaseVoice(v);
                }
                else
                {
                    StartFade(v, fadeSeconds);
                }
            }
        }
    }

    public void SetVolume(AudioVoiceHandle handle, float volume)
    {
        lock (sync) if (FindVoice(handle) is { } v) v.Volume = Math.Clamp(float.IsFinite(volume) ? volume : 0f, 0f, 2f);
    }

    public void SetPitch(AudioVoiceHandle handle, float pitch)
    {
        lock (sync) if (FindVoice(handle) is { } v) v.Pitch = Math.Clamp(float.IsFinite(pitch) ? pitch : 1f, 0.25f, 4f);
    }

    public void SetPosition(AudioVoiceHandle handle, Vector3 position, bool? occluded = null)
    {
        lock (sync)
        {
            if (FindVoice(handle) is not { } v) return;
            v.Is3D = true;
            v.Position = position;
            if (occluded.HasValue) v.Occluded = occluded.Value;
        }
    }

    public bool IsPlaying(AudioVoiceHandle handle)
    {
        lock (sync) return FindVoice(handle) is { Paused: false, Finished: false };
    }

    /// <summary>Generate a short procedural impact or pickup cue (44.1 kHz mono float PCM).</summary>
    public static float[] CreateCue(bool impact)
    {
        var data = new float[SampleRate / 4];
        var rng = new Random(21);
        for (int i = 0; i < data.Length; i++)
        {
            float t = (float)i / SampleRate;
            data[i] = MathF.Exp(-t * 22f) * 0.56f * (impact
                ? 0.6f * MathF.Sin(640f * t) + 0.4f * (rng.NextSingle() * 2f - 1f)
                : MathF.Sin(t * (4220f + 2900f * t)));
        }
        return data;
    }

    /// <summary>A short crack and receding rolls of filtered noise, 44.1 kHz mono.</summary>
    public static float[] CreateThunder()
    {
        var samples = new float[SampleRate * 36 / 10];
        var random = new Random(9173);
        // Two low-pass stages and a DC blocker keep the long tail in the
        // audible bass range. Only the initial crack has a bright component.
        float high = 0, low = 0, roll = 0, sub = 0, peak = 0;
        float crack = 1, tail = 1;
        float crackDecay = MathF.Exp(-16f / SampleRate), tailDecay = MathF.Exp(-.93f / SampleRate);
        for (int i = 0; i < samples.Length; i++)
        {
            float t = (float)i / SampleRate;
            float noise = 2*random.NextSingle()-1;
            high += .19f*(noise-high);
            low += .023f*(high-low);
            roll += .012f*(low-roll);
            sub += .0038f*(roll-sub);
            float attack = Math.Min(1,t*180);
            float fade = Math.Min(1,(samples.Length-1-i)/(.45f*SampleRate));
            float echo = Math.Max(0,1-Math.Abs(t-.36f)*4) + Math.Max(0,1-Math.Abs(t-1.12f)*2);
            float value = (high-low)*.14f*crack + (roll-sub)*tail*(.8f+.72f*echo);
            samples[i] = value*attack*fade;
            peak = Math.Max(peak, Math.Abs(samples[i]));
            crack *= crackDecay;
            tail *= tailDecay;
        }
        float gain = .9f/Math.Max(peak,.001f);
        for (int i = 0; i < samples.Length; i++) samples[i] *= gain;
        return samples;
    }

    Voice RentVoice(AudioPlayOptions options)
    {
        if (activeVoices.Count >= MaxVoices)
        {
            // Steal oldest non-music / non-looping voice first, else oldest voice.
            int steal = activeVoices.FindIndex(v => v.Bus != AudioBus.Music && !v.Loop);
            if (steal < 0) steal = 0;
            var old = activeVoices[steal];
            activeVoices.RemoveAt(steal);
            ReleaseVoice(old);
        }
        var voice = voicePool.Count > 0 ? voicePool.Pop() : new Voice();
        voice.Reset();
        voice.Id = nextVoiceId++;
        voice.Bus = Enum.IsDefined(options.Bus) ? options.Bus : AudioBus.Sfx;
        voice.Is3D = options.Position.HasValue;
        voice.Position = options.Position ?? Vector3.Zero;
        voice.Volume = Math.Clamp(float.IsFinite(options.Volume) ? options.Volume : 1f, 0f, 2f);
        voice.Pitch = Math.Clamp(float.IsFinite(options.Pitch) ? options.Pitch : 1f, 0.25f, 4f);
        voice.Loop = options.Loop;
        voice.Occluded = options.Occluded;
        voice.MinDistance = float.IsFinite(options.MinDistance) ? MathF.Max(0.1f, options.MinDistance) : 1.5f;
        voice.MaxDistance = MathF.Max(voice.MinDistance + 0.1f, float.IsFinite(options.MaxDistance) ? options.MaxDistance : 45f);
        voice.Rolloff = float.IsFinite(options.Rolloff) ? MathF.Max(0f, options.Rolloff) : 1f;
        return voice;
    }

    void ReleaseVoice(Voice voice)
    {
        voice.Reset();
        if (voicePool.Count < MaxVoices) voicePool.Push(voice);
    }

    Voice? FindVoice(AudioVoiceHandle handle)
    {
        if (!handle.IsValid) return null;
        for (int i = 0; i < activeVoices.Count; i++)
            if (activeVoices[i].Id == handle.Id) return activeVoices[i];
        return null;
    }

    static void StartFade(Voice v, float seconds)
    {
        int frames = Math.Max(1, (int)(seconds * SampleRate));
        v.FadeRemaining = frames;
        v.FadeTotal = frames;
    }

    // NAudio leaves caller-provided streams open. Keep the source alive until the
    // decoder has stopped, including during loop seeks and voice reuse.
    sealed class AudioInput(WaveStream decoder, Stream? source) : IDisposable
    {
        public WaveStream Decoder { get; } = decoder;
        public void Dispose()
        {
            try { Decoder.Dispose(); }
            finally { source?.Dispose(); }
        }
    }

    static AudioInput? OpenWaveStream(string filePath)
    {
        Stream? source = null;
        WaveStream? reader = null;
        try
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext is ".mp3" or ".m4a" or ".wma" && !OperatingSystem.IsWindows()) return null;
            if (ext is ".m4a" or ".wma" && !GameFiles.IsPacked(filePath))
                reader = new MediaFoundationReader(filePath);
            else
            {
                source = GameFiles.OpenRead(filePath);
                reader = ext switch
                {
                    ".mp3" => new Mp3FileReaderBase(source, wf => new AcmMp3FrameDecompressor(wf)),
                    ".m4a" or ".wma" => new StreamMediaFoundationReader(source),
                    _ => new WaveFileReader(source)
                };
            }
            if (reader.WaveFormat.Channels is >= 1 and <= 2 && reader.WaveFormat.SampleRate is >= 8000 and <= 192000)
                return new AudioInput(reader, source);
        }
        catch { }
        try { reader?.Dispose(); } catch { }
        source?.Dispose();
        return null;
    }

    static bool TryOpenStream(string filePath, bool preserveStereo, out AudioInput? reader,
        out ISampleProvider? provider, out bool isStereo)
    {
        provider = null;
        isStereo = false;
        reader = OpenWaveStream(filePath);
        if (reader == null) return false;
        try
        {
            ISampleProvider src = reader.Decoder.ToSampleProvider();
            if (!preserveStereo && src.WaveFormat.Channels == 2)
                src = new StereoToMonoSampleProvider(src);
            if (src.WaveFormat.SampleRate != SampleRate)
                src = new WdlResamplingSampleProvider(src, SampleRate);
            provider = src;
            isStereo = src.WaveFormat.Channels == 2;
            return true;
        }
        catch
        {
            try { reader.Dispose(); } catch { }
            reader = null;
            provider = null;
            return false;
        }
    }

    static float[]? TryDecodeMonoPcm(string filePath)
    {
        var reader = OpenWaveStream(filePath);
        if (reader == null) return null;
        using (reader)
        {
            try
            {
                ISampleProvider src = reader.Decoder.ToSampleProvider();
                if (src.WaveFormat.Channels == 2) src = new StereoToMonoSampleProvider(src);
                if (src.WaveFormat.SampleRate != SampleRate)
                    src = new WdlResamplingSampleProvider(src, SampleRate);
                var data = new List<float>();
                var buf = new float[4096];
                const int maxSamples = SampleRate * 180;
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0 && data.Count < maxSamples)
                    data.AddRange(buf.AsSpan(0, Math.Min(n, maxSamples - data.Count)));
                return data.ToArray();
            }
            catch
            {
                return null;
            }
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        Array.Clear(buffer, offset, count);
        int frames = count / 2;
        if (frames <= 0) return count;

        lock (sync)
        {
            float masterGain = busMuted[(int)AudioBus.Master] ? 0f : busVolumes[(int)AudioBus.Master];
            // A muted output must still consume voices. Otherwise a pickup or a line of
            // speech that occurred while muted would play much later when unmuting.
            if (activeVoices.Count > 0)
            {
                for (int vi = activeVoices.Count - 1; vi >= 0; vi--)
                {
                    var v = activeVoices[vi];
                    if (v.Paused || v.Finished) continue;

                    float busGain = v.Bus == AudioBus.Master ? 1f : busMuted[(int)v.Bus] ? 0f : busVolumes[(int)v.Bus];
                    ComputeSpatialGains(v, busGain, out float gainL, out float gainR);
                    float filterCoeff = v.Occluded ? 0.085f : 1f;

                    if (v.CachedPcm != null)
                        MixCachedVoice(v, buffer, offset, frames, gainL, gainR, filterCoeff);
                    else if (v.StreamProvider != null)
                    {
                        try { MixStreamingVoice(v, buffer, offset, frames, gainL, gainR, filterCoeff); }
                        catch (Exception error) when (error is not OutOfMemoryException)
                        {
                            // Keep other voices live after a truncated/invalid stream.
                            v.Finished = true;
                            Debug.Log("音频解码失败 · " + error.Message);
                        }
                    }
                    else
                        v.Finished = true;

                    if (v.Finished)
                    {
                        activeVoices.RemoveAt(vi);
                        ReleaseVoice(v);
                    }
                }
            }

            // Apply master gain and soft tanh limiter to prevent digital clipping.
            for (int i = offset; i < offset + count; i++)
                buffer[i] = SoftLimit(buffer[i] * masterGain);
        }
        return count;
    }

    void ComputeSpatialGains(Voice v, float busGain, out float gainL, out float gainR)
    {
        float gain = v.Volume * busGain;
        if (!v.Is3D || v.Bus == AudioBus.Music)
        {
            if (v.Occluded) gain *= 0.42f;
            gainL = gain;
            gainR = gain;
            return;
        }

        var delta = v.Position - listenerPos;
        float dist = delta.Length();
        if (dist >= v.MaxDistance)
        {
            gainL = gainR = 0f;
            return;
        }

        float pan = dist > 1e-4f
            ? Math.Clamp(Vector3.Dot(delta / MathF.Max(dist, v.MinDistance), listenerRight), -1f, 1f)
            : 0f;
        float atten = 1f / (1f + v.Rolloff * MathF.Max(0f, dist - v.MinDistance) / MathF.Max(0.1f, v.MinDistance));
        float edgeFade = dist > v.MaxDistance * 0.85f
            ? Math.Clamp((v.MaxDistance - dist) / MathF.Max(0.01f, v.MaxDistance * 0.15f), 0f, 1f)
            : 1f;
        float finalGain = gain * atten * edgeFade * (v.Occluded ? 0.42f : 1f);
        gainL = finalGain * MathF.Sqrt(0.5f * (1f - pan));
        gainR = finalGain * MathF.Sqrt(0.5f * (1f + pan));
    }

    static void MixCachedVoice(Voice v, float[] buffer, int offset, int frames, float gainL, float gainR, float filterCoeff)
    {
        var samples = v.CachedPcm!;
        int channels = v.StreamStereo ? 2 : 1;
        int len = samples.Length / channels;
        double pitch = v.Pitch;

        for (int f = 0; f < frames; f++)
        {
            if (v.FadeRemaining == 0) { v.Finished = true; break; }
            if (v.Cursor >= len)
            {
                if (!v.Loop) { v.Finished = true; break; }
                v.Cursor %= len;
            }

            int idx0 = (int)v.Cursor;
            int idx1 = idx0 + 1 < len ? idx0 + 1 : (v.Loop ? 0 : idx0);
            float frac = (float)(v.Cursor - idx0);
            idx0 *= channels;
            idx1 *= channels;
            float left = samples[idx0] + (samples[idx1] - samples[idx0]) * frac;
            float right = v.StreamStereo ? samples[idx0 + 1] + (samples[idx1 + 1] - samples[idx0 + 1]) * frac : left;
            if (v.Is3D) left = right = (left + right) * .5f;
            v.Cursor += pitch;

            float env = 1f;
            if (v.FadeRemaining > 0)
            {
                env = (float)v.FadeRemaining / v.FadeTotal;
                v.FadeRemaining--;
            }

            v.FilterL += (left - v.FilterL) * filterCoeff;
            v.FilterR += (right - v.FilterR) * filterCoeff;
            int dst = offset + f * 2;
            buffer[dst] += v.FilterL * env * gainL;
            buffer[dst + 1] += v.FilterR * env * gainR;
        }
    }

    void MixStreamingVoice(Voice v, float[] buffer, int offset, int frames, float gainL, float gainR, float filterCoeff)
    {
        int channels = v.StreamStereo ? 2 : 1;
        int needed = frames * channels;
        if (streamScratch.Length < needed) streamScratch = new float[needed];

        int readTotal = 0;
        while (readTotal < needed)
        {
            int n = v.StreamProvider!.Read(streamScratch, readTotal, needed - readTotal);
            if (n > 0)
            {
                readTotal += n;
                continue;
            }
            if (v.Loop && v.StreamReader != null)
            {
                v.StreamReader.Decoder.Position = 0;
                int retry = v.StreamProvider.Read(streamScratch, readTotal, needed - readTotal);
                if (retry <= 0) { v.Finished = true; break; }
                readTotal += retry;
            }
            else
            {
                v.Finished = true;
                break;
            }
        }

        int readFrames = readTotal / channels;
        for (int f = 0; f < readFrames; f++)
        {
            if (v.FadeRemaining == 0) { v.Finished = true; break; }
            float env = 1f;
            if (v.FadeRemaining > 0)
            {
                env = (float)v.FadeRemaining / v.FadeTotal;
                v.FadeRemaining--;
            }

            float rawL = v.StreamStereo ? streamScratch[f * 2] : streamScratch[f];
            float rawR = v.StreamStereo ? streamScratch[f * 2 + 1] : rawL;
            v.FilterL += (rawL - v.FilterL) * filterCoeff;
            v.FilterR += (rawR - v.FilterR) * filterCoeff;
            int dst = offset + f * 2;
            buffer[dst] += v.FilterL * env * gainL;
            buffer[dst + 1] += v.FilterR * env * gainR;
        }
    }

    static float SoftLimit(float x)
    {
        if (!float.IsFinite(x)) return 0;
        const float threshold = 0.85f;
        float ax = MathF.Abs(x);
        if (ax <= threshold) return x;
        float excess = ax - threshold;
        float limited = threshold + (1f - threshold) * MathF.Tanh(excess / (1f - threshold));
        return MathF.CopySign(MathF.Min(1f, limited), x);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { output?.Stop(); } catch { }
        try { output?.Dispose(); } catch { }
        output = null;
        lock (sync)
        {
            foreach (var v in activeVoices) v.DisposeStream();
            activeVoices.Clear();
            voicePool.Clear();
            pcmCache.Clear();
        }
    }
}
