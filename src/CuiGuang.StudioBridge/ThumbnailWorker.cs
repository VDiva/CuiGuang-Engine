using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.PlayKit.Effects;
using CuiGuang.Rendering;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace CuiGuang.StudioBridge;

// This process never opens a writable project database or starts a scene.
// It owns a separate D3D device, so a slow model import cannot block the viewport.
internal sealed class ThumbnailWorker : IDisposable
{
    const int Size = 176;
    // The worker handles one request at a time. Keep a single project and
    // resume its lazy directory walk instead of rereading every earlier ID.
    readonly Dictionary<string,string> parents = [];
    string? parentRoot;
    IEnumerator<string>? remainingParents;
    Renderer? renderer;
    int uploads;

    public static int Run()
    {
        var thread = new Thread(() =>
        {
            using var worker = new ThumbnailWorker();
            var output = Console.Out;
            Console.SetOut(TextWriter.Null); // Keep the reply stream free of importer diagnostics.
            while (Console.ReadLine() is { } line)
            {
                try
                {
                    using var request = JsonDocument.Parse(line);
                    string root = request.RootElement.GetProperty("root").GetString()!;
                    string source = request.RootElement.GetProperty("source").GetString()!;
                    string file = worker.Get(root, source);
                    output.WriteLine(JsonSerializer.Serialize(new { path = file }));
                }
                catch (Exception e)
                {
                    output.WriteLine(JsonSerializer.Serialize(new { error = e.GetBaseException().Message }));
                }
                output.Flush();
            }
        }) { Name = "Thumbnail renderer" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return 0;
    }

    void EndParentScan()
    {
        remainingParents?.Dispose();
        remainingParents = null;
    }

    internal string Parent(string root, string id)
    {
        id = Guid.Parse(id).ToString("N");
        if (parentRoot != root)
        {
            EndParentScan();
            parents.Clear();
            parentRoot = root;
        }
        try
        {
            if (parents.TryGetValue(id,out string? existing))
            {
                // Validate the actual sidecar even if an editor restored its
                // timestamp. A corrupt previously linked sidecar still throws.
                if (File.Exists(existing) && ResourceFiles.ReadId(existing) == id) return existing;
                parents.Remove(id);
                EndParentScan();
            }
            if (remainingParents != null && ScanParents(id) is {} next) return next;
            // A move or a new file can land before the previous cursor. Check
            // the entire tree afresh before reporting any resumed miss.
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
            };
            remainingParents = Directory.EnumerateFiles(root,"*.cgmat.meta",options).GetEnumerator();
            return ScanParents(id) ?? throw new InvalidDataException("找不到实例的父材质。");
        }
        catch
        {
            EndParentScan();
            throw;
        }
    }

    string? ScanParents(string id)
    {
        while (remainingParents!.MoveNext())
        {
            string parent = remainingParents.Current[..^5];
            if (!File.Exists(parent)) continue;
            try
            {
                if (ResourceFiles.ReadId(parent) is not { } guid) continue;
                parents[guid] = parent;
                if (guid == id) return parent;
            }
            catch (InvalidDataException) { continue; }
        }
        EndParentScan();
        return null;
    }

    static string Digest(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 128L * 1024 * 1024) throw new InvalidDataException("资源过大。");
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal string Get(string root, string source)
    {
        root = Path.GetFullPath(root);
        source = ProjectDatabase.Inside(root, source);
        string ext = Path.GetExtension(source).ToLowerInvariant();
        var instance = ext == ".cgmi" ? MaterialInstanceAsset.Load(source) : null;
        string? parent = instance is { ParentId.Length: > 0 } ? Parent(root, instance.ParentId) : null;
        // Hash the actual parent too: an editor may preserve a file's timestamp and size.
        string key = "studio-v1|" + ext + "|" + Digest(source) + (parent == null ? "" : "|" + Digest(parent));
        if (ext == ".cgmodel")
            key += "|" + System.Text.Json.JsonSerializer.Serialize(
                Modeling.ModelImports.Read(Path.GetDirectoryName(root),source));
        // Prefabs and glTF can reference external geometry. Render them again after
        // invalidation and never reuse another project's relative references.
        bool external = ext is ".prefab" or ".gltf" or ".fbx" or ".cgrig2d";
        if (external) key += "|" + source;
        string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CuiGuang", "Studio", "Thumbnails");
        string output = Path.Combine(cache, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".png");
        if (!external && File.Exists(output))
        {
            try
            {
                using var file = File.OpenRead(output);
                var image = new PngBitmapDecoder(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                if (image.PixelWidth == Size && image.PixelHeight == Size) return output;
            }
            catch (Exception) { /* Regenerate incomplete cache entries. */ }
        }

        BitmapSource preview;
        if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp") preview = Texture(source);
        else if (ext == ".cgfx") preview = Particles(FxGraph.Load(source));
        else if (ext == ".cgrig2d")
        {
            var rig = Rig2D.Load(source);
            preview = Rig2DPreview.Render(rig, Path.GetDirectoryName(root)!, rig.Clips[0], 0, rig.Slots.Count == 0, Size);
        }
        else if (ext == ".cgstate") preview = StateGraph((StateMachineAsset)LogicAsset.Load(source));
        else
        {
            var scene = new Scene();
            GameObject model;
            var asset = new ProjectAsset("thumbnail", source, false, 0, 0);
            bool sphere = ext is ".cgmat" or ".cgmi";
            if (sphere)
            {
                var material = instance == null ? MaterialAsset.Load(source)
                    : parent == null ? instance.Resolve(null) : instance.ResolveFrom(MaterialAsset.Load(parent));
                model = World.Primitive("球体");
                material.Apply(model, "");
            }
            else if (ext == ".prefab")
            {
                var prefab = PrefabAsset.Load(asset);
                scene = prefab.Tree;
                model = prefab.Root;
            }
            else if (ext == ".cganim")
            {
                model = new GameObject("Animation");
                SceneAssetApplication.ApplyMotion(asset, model);
                if (model.Get<AnimatorComponent>() is { } animator)
                {
                    animator.Start(model);
                    animator.Update(model, animator.ClipDuration(animator.Clip) * .34f);
                }
            }
            else if (ext is ".fbx" or ".cgmodel") model = Modeling.ModelImports.Load(Path.GetDirectoryName(root), source, out _);
            else if (asset.IsModel) model = ModelLoader.Load(source);
            else throw new InvalidDataException("不支持的预览格式。");

            if (ext != ".prefab") scene.AddObject(model);
            preview = Render(scene, model, sphere);
        }
        Directory.CreateDirectory(cache);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(preview));
        string temporary = output + "." + Environment.ProcessId + ".tmp";
        try
        {
            using (var file = File.Create(temporary)) encoder.Save(file);
            File.Move(temporary, output, true);
        }
        finally { File.Delete(temporary); }
        return output;
    }

    BitmapSource Render(Scene scene, GameObject model, bool sphere)
    {
        if (!scene.Objects.Any(o => o.Meshes.Count > 0)) throw new InvalidDataException("没有网格。");
        var camera = new GameObject("Studio");
        camera.Add(new CameraComponent { SolidBackground = true, ClearColor = new(.17f, .18f, .20f, 1) });
        camera.Add(new EnvironmentComponent { FogDensity = 0, Vignette = .35f, Ambient = 1.2f });
        scene.Objects.Insert(0, camera);
        var (center, radius) = scene.BoundsOf(model);
        if (!float.IsFinite(radius) || !float.IsFinite(center.Length())) throw new InvalidDataException("模型尺寸无效。");
        float span = sphere ? 1.13f : radius * 2.12f;
        var eye = center + Vector3.Normalize(new Vector3(.48f, .30f, 1)) * (radius * 4);
        var frame = new RenderFrame(Size, Size, Matrix4x4.CreateLookAt(eye, center, Vector3.UnitY),
            Matrix4x4.CreateOrthographic(span, span, .001f, radius * 8), eye,
            Vector3.Normalize(new Vector3(-.42f, .84f, .62f)), 1.2f, 0, false, false, false, null);
        // The interactive renderer normally keeps meshes for many frames.
        // A browser visits unrelated files, so release old uploads in small batches.
        if (uploads >= 12 || renderer?.DeviceLost == true)
        {
            renderer?.Dispose();
            renderer = null;
            uploads = 0;
        }
        renderer ??= new Renderer();
        uploads++;
        var pixels = renderer.Render(scene, frame);
        return BitmapSource.Create(Size, Size, 96, 96, PixelFormats.Bgra32, null, pixels, Size * 4);
    }

    static BitmapSource Draw(Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(34, 35, 39)), null, new Rect(0, 0, Size, Size));
            draw(dc);
        }
        var bitmap = new RenderTargetBitmap(Size, Size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    static BitmapSource Texture(string path)
    {
        // Decode into a bounded frame on the worker. GPUI only retains the
        // small PNG, even when the source is an 8K texture.
        using var stream = File.OpenRead(path);
        var header = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation,
            BitmapCacheOption.None).Frames[0];
        int width = header.PixelWidth, height = header.PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > 268435456)
            throw new InvalidDataException("纹理尺寸无效。");
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        if (width >= height) image.DecodePixelWidth = Math.Min(Size, width);
        else image.DecodePixelHeight = Math.Min(Size, height);
        image.EndInit();
        double scale = (double)Size / Math.Max(image.PixelWidth, image.PixelHeight);
        double w = image.PixelWidth * scale, h = image.PixelHeight * scale;
        return Draw(dc => dc.DrawImage(image, new Rect((Size - w) / 2, (Size - h) / 2, w, h)));
    }

    static BitmapSource Particles(FxGraph graph)
    {
        // The engine's analytical sampler also handles delayed bursts. Pick the
        // liveliest sample and draw it offscreen without the player's HWND.
        var points = new[] { .12f, .35f, .55f, .78f }
            .Select(t => FxSampler.At(graph, graph.Duration * t).Where(p => p.Opacity > .01f && p.Radius > 0).ToArray())
            .MaxBy(items => items.Sum(p => p.Opacity))!;
        if (points.Length == 0) throw new InvalidDataException("没有可见粒子。");
        static Vector2 Project(Vector3 v) => new(v.X + v.Z * .32f, -v.Y + v.Z * .18f);
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var p in points)
        {
            var pos = Project(p.Position());
            min = Vector2.Min(min, pos);
            max = Vector2.Max(max, pos);
        }
        float scale = (Size - 36) / Math.Max(.01f, Math.Max(max.X - min.X, max.Y - min.Y));
        Point Map(Vector3 v)
        {
            var xy = (Project(v) - (max + min) * .5f) * scale;
            return new Point(Size * .5 + xy.X, Size * .5 + xy.Y);
        }
        return Draw(dc =>
        {
            int previous = -1;
            Point last = default;
            foreach (var p in points)
            {
                var xy = Map(p.Position());
                var color = Color.FromArgb((byte)Math.Clamp(p.Opacity * 255, 0, 255),
                    (byte)(p.Color >> 16), (byte)(p.Color >> 8), (byte)p.Color);
                double r = Math.Clamp(p.Radius * 7, 1.5, 18);
                if (p.Output.Style == FxStyle.Streak || (p.Output.Style == FxStyle.Ribbon && p.Layer == previous))
                {
                    var tail = p.Output.Style == FxStyle.Streak ? Map(p.Position(p.Output.Tail)) : last;
                    dc.DrawLine(new Pen(new SolidColorBrush(color), r), tail, xy);
                }
                else dc.DrawEllipse(new RadialGradientBrush(color, Color.FromArgb(0, color.R, color.G, color.B)),
                    null, xy, r * 1.6, r * 1.6);
                previous = p.Layer;
                last = xy;
            }
        });
    }

    static BitmapSource StateGraph(StateMachineAsset state)
    {
        var clips = state.ReferencedClips().Take(64).ToArray();
        var nodes = state.Nodes.ToDictionary(n => n.Clip);
        var layout = clips.Select((clip, i) => nodes.TryGetValue(clip, out var node)
            ? node : new AnimationStateNode(clip, i % 3 * 240, i / 3 * 120)).ToArray();
        double x = layout.Min(n => n.X), y = layout.Min(n => n.Y);
        double width = layout.Max(n => n.X) - x, height = layout.Max(n => n.Y) - y;
        double scale = Math.Min(1, (Size - 54) / Math.Max(1, Math.Max(width, height)));
        var pos = layout.ToDictionary(n => n.Clip, n => new Point(
            Size * .5 + (n.X - x - width * .5) * scale, Size * .5 + (n.Y - y - height * .5) * scale));
        return Draw(dc =>
        {
            var line = new Pen(new SolidColorBrush(Color.FromRgb(203, 205, 222)), 3);
            foreach (var edge in state.Transitions.Take(256))
                if (pos.TryGetValue(edge.From, out var a) && pos.TryGetValue(edge.To, out var b))
                    dc.DrawLine(line, a, b);
            foreach (var (id, p) in pos)
            {
                var fill = new SolidColorBrush(id == state.Clip ? Color.FromRgb(243, 166, 57) : Color.FromRgb(142, 117, 208));
                dc.DrawRoundedRectangle(fill, null, new Rect(p.X - 20, p.Y - 13, 40, 26), 5, 5);
            }
        });
    }

    public void Dispose()
    {
        EndParentScan();
        renderer?.Dispose();
    }
}
