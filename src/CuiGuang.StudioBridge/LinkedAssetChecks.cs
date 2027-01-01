using System.Numerics;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.PlayKit.Effects;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckLinkedAssets(string output)
    {
        var doc = new StudioDocument();
        doc.CreateProject(Path.Combine(output, "LinkedAssets"));
        var db = ProjectDatabase.Open(doc.ProjectFile);
        var folder = Path.Combine(db.AssetRoot, "Materials");
        Directory.CreateDirectory(folder);
        string parent = Path.Combine(folder, "青瓷.cgmat");
        string child = Path.Combine(folder, "灯罩.cgmi");
        string state = Path.Combine(folder, "行走.cgstate");
        string effect = Path.Combine(folder, "萤火.cgfx");
        var material = new MaterialAsset(Vector4.One, .28f, .62f, []);
        material.Save(parent);
        db.Refresh();
        new MaterialInstanceAsset { ParentId = db.At(parent)!.Id, Metallic = .84f }.Save(child);
        new StateMachineAsset { Clip = 0 }.Save(state);
        var graph = new FxGraph();
        var emitter = graph.Add("金色", FxStyle.Glow);
        emitter.Emit.Rate = 17;
        graph.Save(effect);

        void Change(string op, object args) => doc.Change(op, JsonSerializer.SerializeToElement(args), new FlyCamera());
        Change("create", new { shape = "cube" });
        Change("rename", new { name = "庭院灯" });
        Change("material", new { path = child });
        Change("effect", new { path = effect });
        Change("applyAsset", new { path = state });
        string instanceId = doc.Object.MaterialId;
        PrefabAsset.Save(doc.Scene, doc.Object, Path.Combine(db.AssetRoot, "石灯.prefab"));
        SceneFile.Save(doc.Scene, Path.Combine(db.AssetRoot, "庭院.cgs"));
        Change("duplicate", new { });
        Change("rename", new { name = "桥头灯" });
        doc.Save(Path.Combine(db.AssetRoot, "夜景.cgs"), false);
        var next = material with { Tint = new(.15f, .55f, .41f, 1), Roughness = .44f };
        using (var done = new ManualResetEventSlim())
        using (var watcher = new LinkedAssetWatcher(doc.ProjectRoot, paths =>
        {
            if (paths.Contains(parent)) done.Set();
        }))
        {
            next.Save(parent);
            if (!done.Wait(TimeSpan.FromSeconds(6))) throw new InvalidDataException("Missing atomic save notification");
        }
        emitter.Emit.Rate = 43;
        graph.Save(effect);
        new StateMachineAsset { Clip = 0, Speed = .52f }.Save(state);
        var viewId=doc.ViewId(doc.Object);
        var ids = doc.RefreshLinkedAssets([parent, parent, effect, state]);
        if (doc.ViewId(doc.Object)!=viewId) throw new InvalidDataException("Linked save lost viewport visibility");
        if (ids.Length != 2 || !doc.Dirty || doc.Object.Name != "桥头灯" ||
            ids.Select(i => doc.Scene.Objects[i]).Any(o => o.Tint != next.Tint || o.MaterialId != instanceId ||
                o.Metallic != .84f || o.Get<AnimatorComponent>()?.Speed != .52f || o.Get<ParticlesComponent>()?.Rate != 43))
            throw new InvalidDataException("Linked material override, controller or effect failed");
        var synchronized = doc.Scene;
        if (doc.RefreshLinkedAssets([parent,effect,state]).Length!=0 || doc.Scene!=synchronized)
            throw new InvalidDataException("Duplicate save did not reuse the linked scene");
        doc.History(false);
        if (doc.Dirty || doc.Object.Tint != material.Tint || doc.Object.Get<ParticlesComponent>()?.Rate != 17)
            throw new InvalidDataException("Asset batch did not undo atomically");
        material.Save(parent);
        File.WriteAllText(state, "{");
        try { doc.RefreshLinkedAssets([parent, state]); throw new Exception("Broken asset accepted"); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException) { }
        if (doc.Dirty || !doc.CanRedo || doc.RefreshLinkedAssets([doc.FilePath]).Length != 0)
            throw new InvalidDataException("Failed refresh changed history");
        doc.History(true);
        if (!doc.Dirty || doc.Object.Tint != next.Tint) throw new InvalidDataException("Asset batch redo");
        Console.WriteLine("PASS file watcher, linked material inheritance, effect, controller, undo, redo and malformed batch rollback");

        var snapshot = new ReferenceSnapshot(doc.ProjectRoot, doc.FilePath, doc.Scene.Clone());
        string loose = Path.Combine(db.AssetRoot, "无元数据.txt");
        File.WriteAllText(loose, "keep");
        var map = snapshot.Scan(default);
        var refs = map.Neighbors(snapshot.Key(child), true, "");
        var deps = map.Neighbors(snapshot.Key(child), false, "");
        if (refs.Length != 3 || map.Neighbors(snapshot.Key(child), true, "桥头灯").Length != 1 ||
            deps.Length != 1 || deps[0].Other != snapshot.Key(parent) || File.Exists(loose + ".meta"))
            throw new InvalidDataException($"Reference graph missing edges: {string.Join(", ", refs)}");
        Exception? failure = null;
        var worker = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                var window = new ReferenceExplorer
                {
                    ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth + 50, Top = 0
                };
                var handle = new WindowInteropHelper(window);
                var id = handle.EnsureHandle();
                ReferenceMap WaitForMap()
                {
                    var elapsed = System.Diagnostics.Stopwatch.StartNew();
                    var frame = new DispatcherFrame();
                    var poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
                    poll.Tick += (_, _) =>
                    {
                        if (window.CurrentMap != null || elapsed.Elapsed.TotalSeconds > 8) frame.Continue = false;
                    };
                    poll.Start();
                    Dispatcher.PushFrame(frame);
                    poll.Stop();
                    return window.CurrentMap ?? throw new InvalidDataException("Reference scan did not complete");
                }
                if (window.IsVisible || window.CurrentMap != null) throw new InvalidDataException("Unexpected reference prewarm");
                window.OpenOrActivate(snapshot, child);
                var firstMap = WaitForMap();
                window.OpenOrActivate(snapshot, child);
                if (!window.IsVisible || window.CurrentMap != firstMap || handle.Handle != id)
                    throw new InvalidDataException("Duplicate open replaced the reference graph");
                var body = (FrameworkElement)window.Content;
                body.Measure(new Size(1040, 600));
                body.Arrange(new Rect(0, 0, 1040, 600));
                body.UpdateLayout();
                var pixels = new RenderTargetBitmap(1040, 600, 96, 96, PixelFormats.Pbgra32);
                pixels.Render(body);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(pixels));
                using var stream = File.Create(Path.Combine(output, "references.png"));
                encoder.Save(stream);
                window.Close();
                if (window.IsVisible || window.CurrentMap != null || handle.Handle != id)
                    throw new InvalidDataException("Reference close did not retain an empty window");
                window.OpenOrActivate(snapshot, child);
                window.Reset();
                var fresh = snapshot with { File = null };
                window.OpenOrActivate(fresh, parent);
                if (WaitForMap().Active != fresh.ActiveKey || handle.Handle != id || !window.Title.Contains(Path.GetFileName(parent)))
                    throw new InvalidDataException("A previous scan replaced the new reference snapshot");
                window.Shutdown();
                if (handle.Handle != IntPtr.Zero) throw new InvalidDataException("Reference window not released on shutdown");
            }
            catch (Exception e) { failure = e; }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        worker.Join();
        if (failure != null) throw new InvalidOperationException("Reference UI", failure);
        Console.WriteLine("PASS prewarmed reference window, duplicate activation, hide, reset, reopen and shutdown");
        Console.WriteLine("PASS reference graph, live scene, prefab, parent, owner filter and read-only project index");
        // Repeated events from an atomic editor save must not duplicate a large scene or its undo entry.
        new StateMachineAsset { Clip = 0, Speed = .65f }.Save(state);
        while (doc.Scene.Objects.Count<10000) doc.Scene.Objects.Add(new GameObject("无关联对象"));
        var sw=System.Diagnostics.Stopwatch.StartNew();
        if(doc.RefreshLinkedAssets([state]).Length!=2) throw new InvalidDataException("Large scene links");
        double first=sw.Elapsed.TotalMilliseconds;
        var live=doc.Scene;
        var timings=Enumerable.Range(0,100).Select(_=>{
            sw.Restart();
            if(doc.RefreshLinkedAssets([state]).Length!=0 || doc.Scene!=live) throw new InvalidDataException("重复同步改变了场景。");
            return sw.Elapsed.TotalMilliseconds;
        }).Order().ToArray();
        Console.WriteLine($"PASS 10000 objects, 2 owners, first {first:F2} ms, duplicate notification p95 {timings[94]:F3} ms");
        doc.History(false);
        if(doc.Object.Get<AnimatorComponent>()?.Speed!=.52f) throw new InvalidDataException("Repeated events polluted undo");
        if(doc.RefreshLinkedAssets([state]).Length!=2) throw new InvalidDataException("Undo must invalidate saved contents");
        var models = new StudioDocument();
        models.CreateProject(Path.Combine(output,"ModelRefresh"));
        string obj=Path.Combine(models.ProjectRoot,"Assets","bridge.obj");
        File.WriteAllText(obj,"v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3");
        models.Change("import",JsonSerializer.SerializeToElement(new {path=obj}),new FlyCamera());
        models.Object.Position = new(2,3,4);
        models.Object.Add(new BobComponent{Height=3});
        models.Object.MaterialSlots[0]=new MaterialSlot{Roughness=.27f};
        models.Change("duplicate",JsonSerializer.SerializeToElement(new {}),new FlyCamera());
        File.WriteAllText(obj,"v 0 0 0\nv 1 0 0\nv 0 1 0\nv 1 1 0\nf 1 2 3\nf 2 4 3");
        int[] BackgroundRefresh(string path, bool manual = false)
        {
            var task = models.PrepareLinkedAssets([path], manual, default, out var files)
                ?? throw new InvalidDataException("Expected a background model read.");
            return models.ApplyLinkedAssets(files, manual, task.GetAwaiter().GetResult());
        }
        var modelIds = BackgroundRefresh(obj);
        if(modelIds.Length!=2 || modelIds.Select(i=>models.Scene.Objects[i]).Any(o=>
            o.Position!=new Vector3(2,3,4) || o.Get<BobComponent>()?.Height!=3 || o.Meshes[0].Indices.Length!=6 ||
            o.MaterialSlots[0].Roughness!=.27f) || BackgroundRefresh(obj).Length!=0)
            throw new InvalidDataException("模型重载覆盖实例数据或未更新。");
        models.History(false);
        if(modelIds.Any(i=>models.Scene.Objects[i].Meshes[0].Indices.Length!=3)) throw new InvalidDataException("模型重载撤销失败。");
        File.WriteAllText(obj,"# empty");
        try { BackgroundRefresh(obj); throw new Exception("Accepted an empty OBJ"); }
        catch (InvalidDataException) {}
        if(!models.CanRedo) throw new InvalidDataException("模型重载失败污染历史。");
        Console.WriteLine("PASS model reimport across instances, local overrides, undo, deduplication and failure rollback");
        string gltf=Path.ChangeExtension(obj,".gltf"), bin=Path.ChangeExtension(obj,".bin");
        File.WriteAllText(gltf,"""
            {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],"nodes":[{"mesh":0}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0}}]}],
             "buffers":[{"byteLength":36,"uri":"bridge.bin"}],"bufferViews":[{"buffer":0,"byteLength":36}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[2,1,0]}]}
            """);
        void WriteBuffer(float x)
        {
            using var writer = new BinaryWriter(File.Create(bin));
            foreach (float n in new float[] {0,0,0,x,0,0,0,1,0}) writer.Write(n);
        }
        WriteBuffer(1);
        models.Change("import",JsonSerializer.SerializeToElement(new {path=gltf}),new FlyCamera());
        _ = BackgroundRefresh(gltf);
        var stale = models.PrepareLinkedAssets([bin],true,default,out var files)!.GetAwaiter().GetResult();
        var oldRevision = models.EditRevision;
        WriteBuffer(2);
        File.SetLastWriteTimeUtc(bin,File.GetLastWriteTimeUtc(bin).AddSeconds(3));
        try { models.ApplyLinkedAssets(files,true,stale); throw new InvalidDataException("Stale glTF dependencies accepted"); }
        catch (IOException) { }
        if (models.EditRevision != oldRevision) throw new InvalidDataException("Stale update modified history");
        if (BackgroundRefresh(bin).Length!=1 || models.Object.Meshes[0].Vertices[1].Position.X!=2 ||
            BackgroundRefresh(bin).Length!=0)
            throw new InvalidDataException("glTF 外部缓冲变化没有刷新模型。");
        Console.WriteLine("PASS glTF external buffer update and repeated upload suppression");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try
        {
            _ = models.PrepareLinkedAssets([gltf],true,cancel.Token,out _)!.GetAwaiter().GetResult();
            throw new InvalidDataException("Cancelled model request was not dropped");
        }
        catch (OperationCanceledException) { }
        Modeling.ModelImports.Save(models.ProjectRoot,gltf,new(normals:true));
        if (BackgroundRefresh(gltf,true).Length != 1) throw new InvalidDataException("No cooked GLB update");
        string runtimeId = models.Object.AssetId;
        WriteBuffer(1);
        if (BackgroundRefresh(bin).Length != 1 || models.Object.AssetId != runtimeId ||
            models.Object.Meshes[0].Vertices[1].Position.X != 1)
            throw new InvalidDataException("Cooked GLB was not refreshed");
        models.History(false);
        if (models.Object.Meshes[0].Vertices[1].Position.X != 2) throw new InvalidDataException("Cooked model undo");
        Console.WriteLine("PASS background decode, cancellation, stale dependency rejection, cooked update and undo");
    }
}
