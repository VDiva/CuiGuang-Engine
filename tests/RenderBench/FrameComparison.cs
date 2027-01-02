using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using CuiGuang.Core;
using CuiGuang.Rendering;

// Run the same benchmark assembly against two compatible engine releases.
// The only data crossing the load-context boundary are BCL values and BGRA.
static class FrameComparison
{
    const int Frames = BenchmarkView.Frames;
    static readonly string[] Standard = ["Fly", "Drag", "SSR+DoF", "Instances", "StaticInstances"];

    sealed class EngineContext(string directory) : AssemblyLoadContext
    {
        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name is "CuiGuang.Core" or "CuiGuang.Rendering")
                return LoadFromAssemblyPath(Path.Combine(directory, name.Name + ".dll"));
            // Demos and Gameplay must bind to this context's Core as well.
            if (name.Name!.StartsWith("CuiGuang.", StringComparison.Ordinal))
                return LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, name.Name + ".dll"));
            return null;
        }

        protected override nint LoadUnmanagedDll(string name) =>
            name == "cuiguang_native" ? LoadUnmanagedDllFromPath(Path.Combine(directory, name + ".dll")) : 0;
    }

    sealed class View : IDisposable
    {
        readonly BenchmarkView scene;
        readonly Renderer gpu;
        readonly int[] frameIds = new int[Frames];

        public View(string mode)
        {
            if (!NativeEngine.Enabled) throw new InvalidOperationException("A compatible Rust backend is required.");
            scene = new BenchmarkView(mode);
            gpu = new Renderer { EnableGpuProfiling = true };
            if (gpu.IsSoftware)
            {
                gpu.Dispose();
                throw new InvalidOperationException("Hardware D3D11 required.");
            }
        }

        public string Setup() => $"{gpu.DeviceName} | {gpu.Samples}x MSAA | {scene.Width}x{scene.Height}";
        public (int Width, int Height) Dimensions() => (scene.Width, scene.Height);
        public (double Submit, double Total, double Wait, double Ready, int Misses) Render(int i, byte[] pixels)
        {
            var frame = scene.At(i);
            long start = Stopwatch.GetTimestamp();
            if (!gpu.TrySubmit(scene.Scene, frame)) throw new InvalidOperationException("Frame queue full");
            long sent = Stopwatch.GetTimestamp();
            long attempt = sent;
            int misses = 0;
            while (!gpu.TryReadLatest(pixels, scene.Width * 4, out _))
            {
                misses++;
                Thread.SpinWait(40);
                // Reuse the timeout timestamp. Only the successful poll includes a copy.
                attempt = Stopwatch.GetTimestamp();
                if (Stopwatch.GetElapsedTime(sent, attempt).TotalSeconds > 10) throw new TimeoutException();
            }
            long end = Stopwatch.GetTimestamp();
            if (i >= 0) frameIds[i] = gpu.FrameNumber;
            return (Stopwatch.GetElapsedTime(start, sent).TotalMilliseconds, Stopwatch.GetElapsedTime(start, end).TotalMilliseconds,
                Stopwatch.GetElapsedTime(sent, attempt).TotalMilliseconds, Stopwatch.GetElapsedTime(attempt, end).TotalMilliseconds, misses);
        }

        public double? Post(int i) => gpu.TimingFor(frameIds[i])?.Post;
        public void Dispose() => gpu.Dispose();
    }

    static Type Load(string path, string label, TextWriter log)
    {
        string directory = Path.GetFullPath(path);
        foreach (string file in new[] { "CuiGuang.Core.dll", "CuiGuang.Rendering.dll", "cuiguang_native.dll" })
        {
            string name = Path.Combine(directory, file);
            using var stream = File.OpenRead(name);
            log.WriteLine($"{label} {Convert.ToHexString(SHA256.HashData(stream))} {name}");
        }
        var context = new EngineContext(directory);
        return context.LoadFromAssemblyPath(typeof(FrameComparison).Assembly.Location)
            .GetType(typeof(View).FullName!, throwOnError: true)!;
    }

    static T Bind<T>(object view, string method) where T : Delegate =>
        view.GetType().GetMethod(method)!.CreateDelegate<T>(view);

    public static void Run(string[] args)
    {
        if (args.Length < 4)
            throw new ArgumentException("--pair <old-bridge> <new-bridge> <fresh-directory> [scenes...]");
        string[] modes = args.Length == 4 ? Standard : args[4..];
        if (modes.Distinct().Count() != modes.Length ||
            modes.Any(m => !Standard.Contains(m) && m is not ("SSR" or "DoF")))
            throw new ArgumentException("Choose distinct scenes: Fly, Drag, SSR, DoF, SSR+DoF, Instances, StaticInstances.");
        string path = Path.GetFullPath(args[3]);
        if (Directory.Exists(path)) throw new IOException($"Choose a fresh output directory: {path}");
        Directory.CreateDirectory(path);
        using var log = File.CreateText(Path.Combine(path, "inputs.txt"));
        var a = Load(args[1], "previous", log);
        var b = Load(args[2], "current", log);
        using var samples = File.CreateText(Path.Combine(path, "samples.csv"));
        using var summary = File.CreateText(Path.Combine(path, "summary.csv"));
        samples.WriteLine("scene,frame,first,oldSubmit,newSubmit,oldTotal,newTotal,oldPost,newPost,oldWait,newWait,oldReady,newReady,oldMisses,newMisses");
        summary.WriteLine("scene,stage,count,old50,new50,old95,new95,oldWins,newWins");
        foreach (string mode in modes)
        {
            using var before = (IDisposable)Activator.CreateInstance(a, mode)!;
            using var after = (IDisposable)Activator.CreateInstance(b, mode)!;
            var setup = Bind<Func<string>>(before, nameof(View.Setup))();
            if (setup != Bind<Func<string>>(after, nameof(View.Setup))())
                throw new InvalidOperationException("Device, MSAA or resolution mismatch");
            log.WriteLine($"{mode} {setup}");
            Compare(mode, [before, after], samples, summary);
        }
        string result = $"MATCH {modes.Length * (Frames + BenchmarkView.Warmup)} frame pairs including warmups";
        Console.WriteLine(result);
        File.WriteAllText(Path.Combine(path, "passed.txt"), result);
    }

    static void Compare(string mode, IDisposable[] views, TextWriter samples, TextWriter summary)
    {
        var render = views.Select(v => Bind<Func<int, byte[],
            (double Submit, double Total, double Wait, double Ready, int Misses)>>(v, nameof(View.Render))).ToArray();
        var post = views.Select(v => Bind<Func<int, double?>>(v, nameof(View.Post))).ToArray();
        var (w, h) = Bind<Func<(int, int)>>(views[0], nameof(View.Dimensions))();
        int bytes = checked(w * h * 4);
        byte[][] pixels = [new byte[bytes], new byte[bytes]];
        var submit = new (double Old, double New)[Frames];
        var total = new (double Old, double New)[Frames];
        var wait = new (double Old, double New)[Frames];
        var ready = new (double Old, double New)[Frames];
        var misses = new (int Old, int New)[Frames];
        var gpu = new List<(double Old, double New)>();
        for (int i = -BenchmarkView.Warmup; i < Frames; i++)
        {
            int first = i & 1;
            var x = render[first](i, pixels[first]);
            var y = render[1-first](i, pixels[1-first]);
            if (!pixels[0].AsSpan().SequenceEqual(pixels[1]))
            {
                int k = 0;
                while (pixels[0][k] == pixels[1][k]) k++;
                char channel = "BGRA"[k % 4];
                throw new InvalidDataException($"Pixel mismatch in {mode}, frame {i}, ({k / 4 % w},{k / 4 / w}) " +
                    $"{channel} {pixels[0][k]} -> {pixels[1][k]}");
            }
            if (i < 0) continue;
            if (first != 0) (x, y) = (y, x);
            submit[i] = (x.Submit, y.Submit);
            total[i] = (x.Total, y.Total);
            wait[i] = (x.Wait, y.Wait);
            ready[i] = (x.Ready, y.Ready);
            misses[i] = (x.Misses, y.Misses);
        }
        for (int i = 0; i < Frames; ++i)
        {
            double? x = post[0](i), y = post[1](i);
            if (x.HasValue && y.HasValue) gpu.Add((x.Value, y.Value));
            samples.WriteLine($"{mode},{i},{i & 1},{submit[i].Old},{submit[i].New},{total[i].Old},{total[i].New},{x},{y}," +
                $"{wait[i].Old},{wait[i].New},{ready[i].Old},{ready[i].New},{misses[i].Old},{misses[i].New}");
        }
        Report("submit", submit);
        Report("wait", wait);
        Report("ready", ready);
        Report("total", total);
        if (gpu.Count > 0) Report("post", gpu);

        void Report(string stage, IReadOnlyCollection<(double Old, double New)> pairs)
        {
            var a = pairs.Select(x => x.Old).Order().ToArray();
            var b = pairs.Select(x => x.New).Order().ToArray();
            int mid = (pairs.Count - 1) / 2, high = (int)Math.Ceiling(.95 * pairs.Count) - 1;
            string line = $"{mode},{stage},{pairs.Count},{a[mid]:F4},{b[mid]:F4},{a[high]:F4},{b[high]:F4}," +
                $"{pairs.Count(x => x.Old < x.New)},{pairs.Count(x => x.Old > x.New)}";
            summary.WriteLine(line);
            Console.WriteLine(line);
        }
    }
}
