using CuiGuang.Core;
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
}
