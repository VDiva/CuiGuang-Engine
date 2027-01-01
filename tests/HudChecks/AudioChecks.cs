using CuiGuang.Core;
using CuiGuang.Core.Audio;
using CuiGuang.Runtime;
using CuiGuang.StudioBridge;
using NAudio.Wave;

static class AudioChecks
{
    // No hardware or OS mixer calls. A change to use device volume fails the test.
    sealed class TestSink : IWavePlayer
    {
        public PlaybackState PlaybackState { get; private set; }
        public WaveFormat OutputWaveFormat { get; private set; } = null!;
        public float Volume { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public event EventHandler<StoppedEventArgs>? PlaybackStopped { add { } remove { } }
        public void Init(IWaveProvider source) => OutputWaveFormat = source.WaveFormat;
        public void Play() => PlaybackState = PlaybackState.Playing;
        public void Pause() => PlaybackState = PlaybackState.Paused;
        public void Stop() => PlaybackState = PlaybackState.Stopped;
        public void Dispose() => Stop();
    }

    static void Assert(bool condition, string text)
    {
        if (!condition) throw new Exception(text);
        Console.WriteLine("PASS  " + text);
    }

    public static void Run()
    {
        var project = Directory.CreateTempSubdirectory("cg-audio-");
        List<string> logs = [];
        CuiGuang.Debug.Sink = logs.Add;
        try
        {
            var assets = project.CreateSubdirectory("Assets");
            string wave = Path.Combine(assets.FullName, "测试.wav");
            using (var writer = new WaveFileWriter(wave, new WaveFormat(44100, 16, 1)))
                writer.WriteSamples(new short[] { 16384, -16384 }, 0, 2);
            File.Copy(wave, Path.Combine(project.FullName, "outside.wav"));
            using var session = new PlaySession(new Scene());
            var sink = new TestSink();
            using (var audio = new GameAudio(session, project.FullName, () => sink))
            {
                void Play(string path, float level = .5f, bool loop = false) => session.PlayAudio!(
                    new AudioSourceComponent { File = path, Loop = loop, Volume = level });
                Play("Assets/../outside.wav");
                Play("https://invalid.local/file.wav");
                Play(wave);
                Play("Assets/测试.wav:hidden.wav");
                Play("Assets/测试.wav", 0);
                Assert(logs.Count == 4 && sink.PlaybackState == PlaybackState.Stopped, "reject external paths, skip volume zero");
                logs.Clear();
                Play("Assets/测试.wav");
                var data = new float[16];
                audio.Read(data, 2, 10);
                Assert(logs.Count == 0 && sink.PlaybackState == PlaybackState.Playing &&
                    data[2] == .25f && data[3] == .25f && data[4] == -.25f && data[6] == 0, "mono to stereo and software gain");
                Play("Assets/测试.wav", .25f, true);
                Play("Assets/测试.wav", .5f);
                audio.Paused = true;
                audio.Read(data, 0, data.Length);
                Assert(data.All(x => x == 0), "editor pause silences mixer");
                audio.Paused = false;
                audio.Read(data, 0, data.Length);
                Assert(data[0] == .375f && data[4] == .125f && data[14] == -.125f, "mixing, looping and one-shot release");
            }
            Assert(session.PlayAudio == null && sink.PlaybackState == PlaybackState.Stopped, "audio callback and sink disposed");
            using (var mixed = new GameAudio(session, project.FullName, () => sink))
            {
                session.SetAudioMix(new AudioMix(.5f,0,1,1));
                session.PlayAudio!(new AudioSourceComponent { File="Assets/测试.wav", Bus=CuiGuang.Core.Audio.AudioBus.Music, Volume=1, Loop=true });
                session.PlayAudio!(new AudioSourceComponent { File="Assets/测试.wav", Volume=1 });
                var samples = new float[8];
                mixed.Read(samples,0,samples.Length);
                Assert(samples[0]==.25f && samples[4]==0, "music muted independently of one-shot effects");
                session.SetAudioMix(new AudioMix(1,.5f,0,1));
                mixed.Sync(new FlyCamera(),false);
                mixed.Read(samples,0,samples.Length);
                Assert(samples[0]==.25f && samples[4]==.25f, "runtime gain applied to playing loop");
                session.SetAudioMix(new AudioMix(0,0,1,1));
                session.PlayAudio!(new AudioSourceComponent { File="Assets/测试.wav", Volume=1 });
                mixed.Read(samples,0,samples.Length);
                session.SetAudioMix(new AudioMix(.5f,0,1,1));
                mixed.Sync(new FlyCamera(),false);
                mixed.Read(samples,0,samples.Length);
                Assert(samples.All(s=>s==0), "master mute consumes one-shots without delayed playback");
                session.SetAudioMix(new AudioMix(.5f,0,0,0));
                session.PlayAudio!(new AudioSourceComponent { File="Assets/测试.wav", Bus=CuiGuang.Core.Audio.AudioBus.Master, Volume=1 });
                mixed.Read(samples,0,samples.Length);
                Assert(samples[0]==.25f, "direct master route applies gain once");
                session.SetAudioMix(new AudioMix());
            }
            using (var stormSession = new PlaySession(World.Create(true)))
            {
                var weather = stormSession.Scene.Objects[0].Add(ClimateComponent.CreateWeather());
                weather.Weather=SkyWeather.Thunderstorm;
                weather.Density=.5f;
                using (var thunder = new GameAudio(stormSession, project.FullName, () => sink))
                {
                    stormSession.Start();
                    void Step(int count) { for(int i=0;i<count;i++) stormSession.Step(.05f); }
                    Step(64);
                    Assert(sink.PlaybackState == PlaybackState.Stopped, "thunder waits after lightning");
                    Step(2);
                    var pcm = new float[44100*8];
                    thunder.Read(pcm,0,pcm.Length);
                    var peak=pcm.Max(x=>Math.Abs(x));
                    Assert(sink.PlaybackState == PlaybackState.Playing && peak is >.32f and <.33f &&
                        pcm.All(float.IsFinite) && pcm.Skip(44100*7+9000).All(x=>x==0),
                        "thunder uses density gain and drains a finite one-shot without an asset");
                    Step(140);
                    weather.Weather=SkyWeather.Clear;
                    Step(24);
                    thunder.Read(pcm,0,pcm.Length);
                    Assert(pcm.All(x=>x==0),"clear weather cancels delayed thunder");
                }
                Assert(stormSession.PlayThunder==null,"thunder callback disposed");
            }
            using (var spatial = new GameAudio(session, project.FullName, () => sink))
            {
                var emitter = new GameObject("Emitter") { Position = new(2, 0, 0) };
                var sound = new AudioSourceComponent
                {
                    File = "Assets/测试.wav", Spatial = true, MinDistance = 2, MaxDistance = 5, Loop = true, Volume = 1
                };
                emitter.Add(sound);
                session.Scene.Objects.Add(emitter);
                session.PlayAudio!(sound);
                var listener = new FlyCamera { Position = new(0, 0, 0) };
                var data = new float[4];
                spatial.Sync(listener, false);
                spatial.Read(data, 0, data.Length);
                Assert(data[0] == 0 && data[1] == .5f, "3D source right of listener");
                emitter.Position = new(-2, 0, 0);
                spatial.Sync(listener, false);
                spatial.Read(data, 0, data.Length);
                Assert(data[0] == .5f && data[1] == 0, "3D emitter follows its object");
                listener.Position = new(10, 0, 0);
                spatial.Sync(listener, false);
                spatial.Read(data, 0, data.Length);
                Assert(data.All(x => x == 0), "3D sound attenuates beyond range");
                session.Scene.Objects.Remove(emitter);
                listener.Position = new(0, 0, 0);
                spatial.Sync(listener, false);
                spatial.Read(data, 0, data.Length);
                Assert(data.All(x => x == 0), "detached looping emitter stops");
            }
            CheckPackedWave(project, wave, session);
            File.Delete(wave);
            using (var writer = new WaveFileWriter(wave, new WaveFormat(22050, 16, 1)))
                writer.WriteSamples(Enumerable.Repeat((short)8192, 400).ToArray(), 0, 400);
            using var resampled = new GameAudio(session, project.FullName, () => sink);
            session.PlayAudio!(new AudioSourceComponent { File = "Assets/测试.wav", Volume = 1, Loop = true });
            var output = new float[8192];
            resampled.Read(output, 0, output.Length);
            Assert(output.Count(i => i > .1f) > 8000 && logs.Count == 0, "sample-rate conversion across loop boundaries");
        }
        finally { CuiGuang.Debug.Sink = null; project.Delete(true); }
    }

    static void CheckPackedWave(DirectoryInfo project, string wave, PlaySession session)
    {
        var output = project.CreateSubdirectory("Game").FullName;
        GameFiles.Build(World.Create(false), project.FullName, output, null);
        using var locked = File.Open(wave, FileMode.Open, FileAccess.Read, FileShare.None);
        using var mount = GameFiles.Mount(output);
        string path = RuntimeAssets.AudioPath(output, "测试.wav") ?? throw new Exception("Missing packed WAV");
        Assert(!File.Exists(path) && GameFiles.IsPacked(path), "packed WAV resolves without a loose file");
        var samples = new float[8];
        using (var audio = new GameAudio(session, output, () => new TestSink()))
        {
            session.PlayAudio!(new AudioSourceComponent { File = "Assets/测试.wav", Volume = 1 });
            audio.Read(samples, 0, samples.Length);
            Assert(samples[0] == .5f && samples[2] == -.5f && samples[4] == 0, "packed WAV in host cache");
        }
        using var mixer = new AudioEngine(headless: true);
        Assert(mixer.Preload(path), "packed WAV preloads into PCM cache");
        var handle = mixer.Play(path, new AudioPlayOptions { Stream = true, Loop = true });
        mixer.Read(samples, 0, samples.Length);
        Assert(handle.IsValid && samples[0] == .5f && samples[2] == -.5f && samples[4] == .5f &&
            samples[6] == -.5f, "packed WAV streaming seeks while looping");
        mixer.Stop(handle);
    }
}
