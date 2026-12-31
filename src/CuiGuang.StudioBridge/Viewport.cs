using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Rendering;
using CuiGuang.Editor;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    sealed class Viewport(nint hwnd,bool checkFlight) : IDisposable
    {
        readonly Renderer renderer = new();
        readonly FlyCamera gameCamera = new();
        FlyCamera camera = new();
        FlyCamera? before2D;
        readonly CameraFlight flight = new();
        readonly Stopwatch time = Stopwatch.StartNew();
        public double Clock => time.Elapsed.TotalSeconds;
        readonly StudioDocument doc = new();
        readonly HashSet<string> keys = new(StringComparer.OrdinalIgnoreCase);
        Renderer.WindowOutput? chain;
        Renderer.ViewHandles? handles;
        readonly SceneParticles particles = new();
        GameObject? previewEmitter;
        double lastPreview;
        string tool = "move";
        int axis = -1;
        ScriptLibrary? scripts;
        PlaySession? session;
        GameObject[] initial=[];
        GameObject[]? multi;
        GameAudio? audio;
        GameVideo? video;
        MediaPreviewHost? preview;
        Scene? scene;
        Task? savingBackup;
        Task? building;
        WorkbookWatcher? workbooks;
        readonly FrameHistory history = new();
        bool profiling;

        static void Diagnostics(GameCompiler.Issue[] issues, int count, double? ms=null)
        {
            Reply(new { kind="diagnostics", count, ms,
                issues=issues.Select(x=>new {file=x.File, line=x.Line, message=x.Message}) });
        }

        static string[] ExportSources(string? project,bool includeScripts)
        {
            if (!includeScripts || project == null) return [];
            ProjectTables.Sync(project);
            return Directory.GetFiles(Path.Combine(project,"Assets"),"*.cs",StudioDocument.ScanOptions);
        }

        static Task<string> Export(Scene snapshot, string folder, string? project, bool includeScripts)
        {
            var sources = ExportSources(project,includeScripts);
            return GameExport.BuildAsync(folder, snapshot, project, sources, issues => Diagnostics(issues,sources.Length));
        }

        static async Task BuildGame(Scene snapshot, string folder, string? project, bool includeScripts)
        {
            try
            {
                if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("游戏输出目录不存在。");
                var output = await Export(snapshot, folder, project, includeScripts);
                Reply(new {kind="built",path=Path.Combine(output,"Game.exe")});
            }
            catch(Exception error) { Reply(new {kind="error",message="导出失败，"+error.GetBaseException().Message}); }
        }

        async Task WriteBackup(bool automatic)
        {
            try
            {
                string path = await doc.Backup().ConfigureAwait(false);
                Reply(new { kind="log",message=(automatic?"已自动备份场景   ":"已备份场景   ")+Path.GetFileName(path) });
            }
            catch (Exception ex)
            {
                Reply(new { kind="backupError",message="场景备份失败，"+ex.GetBaseException().Message });
            }
        }
        GameObject sun = null!, mainCamera = null!;
        int width, height, frames, score;
        bool grid, wire, live, dirty, game, paused;
        bool framePending, retryPresent;
        double sampleStart, lastStep;
        float animationTime;
        Vector3? pivot;
        bool hasRects;
        UiView SceneView => new(scene!,width,height,camera.View,camera.Projection((float)Math.Max(1,width)/Math.Max(1,height)),true);

        Vector3 SelectionCenter() => SceneView.TryProject(doc.Object,out var quad)
            ? quad.WorldCenter : doc.Scene.BoundsOf(doc.Object).Center;

        bool FrameUi(bool creation)
        {
            if (game || width == 0 || height == 0) return false;
            var owner = doc.Object;
            var view = SceneView;
            if (!view.TryProject(owner,out var quad)) return false;
            if (creation)
            {
                // Keep an existing composition if the new control is already in view.
                float span = Vector2.Distance(quad.A,quad.B);
                var center = quad.Pixel((quad.TopLeft+quad.BottomRight)*.5f);
                if (owner.Get<CanvasComponent>() == null && quad.Visible && span > 4 && span < width*3 &&
                    center.X >= 0 && center.X < width && center.Y >= 0 && center.Y < height) return true;
                while (owner.Parent?.Get<RectTransformComponent>() != null) owner = owner.Parent;
                if (!view.TryProject(owner,out quad)) return false;
            }
            view.Frame(camera,quad);
            pivot = quad.WorldCenter;
            framePending = true;
            return true;
        }

        float NavigationScale
        {
            get
            {
                if (!hasRects || !SceneView.TryProject(doc.Object,out var quad)) return 1;
                var depth = Vector3.Dot(quad.WorldCenter-camera.Position,camera.Forward);
                return Math.Max(1,(camera.Orthographic ? camera.OrthoHeight : depth)/10);
            }
        }
        GameObject? SelectedEmitter => session==null && !game && scene!=null && doc.Object.Get<ParticlesComponent>() is {Rate: > 0}
            && doc.Object.ActiveInHierarchy ? doc.Object : null;
        bool Continuous => flight.Moving || live || profiling || session != null && !paused || SelectedEmitter!=null;
        // A skipped Present must not leave an on-demand view waiting forever
        // for a new edit. Wait on the command queue so input stays responsive.
        int VideoTimeout => video?.NeedsTick == true ? 25 : Timeout.Infinite;
        public int CommandTimeout => scene == null || width == 0 || height == 0 ? VideoTimeout
            : retryPresent ? 80 : Continuous ? 0 : VideoTimeout;
        string Device => $"{renderer.DeviceName}      {NativeEngine.Backend}";

        void Bind(Scene value)
        {
            particles.Reset();
            previewEmitter=null;
            multi=null;
            framePending=true;
            scene = value;
            hasRects = value.Objects.Any(o => o.Get<RectTransformComponent>() != null);
            sun = value.Objects.Single(o => o.Source == World.Light);
            mainCamera = value.Objects.Single(o => o.Source == World.Camera);
            pivot = null;
        }

        void Mode()
        {
            framePending=true;
            flight.Reset();
            history.Reset();
            if (audio != null) audio.Paused = paused;
            frames = 0;
            sampleStart = lastStep = time.Elapsed.TotalSeconds;
            Reply(new { kind="mode", playing = session != null, paused, game });
        }

        void Begin()
        {
            if (session != null) return;
            try
            {
                if (doc.ExplicitProject)
                {
                    ProjectTables.Sync(doc.ProjectRoot);
                    var sources = Directory.GetFiles(Path.Combine(doc.ProjectRoot, "Assets"), "*.cs", StudioDocument.ScanOptions);
                    if (sources.Length != 0)
                    {
                        var result = GameCompiler.Compile(sources);
                        if (result.Issues.Length!=0) Diagnostics(result.Issues,sources.Length);
                        if (result.Assembly == null) throw new InvalidDataException("脚本编译失败，请检查控制台。");
                        scripts = new ScriptLibrary(result.Assembly);
                        CuiGuang.Debug.Log($"已编译 {sources.Length} 个脚本文件。");
                    }
                }
                else if (doc.Scene.Objects.Any(o => o.Components.Any(c => c is ScriptComponent)))
                    CuiGuang.Debug.Log("单独打开场景仅运行内置组件。请打开可信的 .cgproject 项目以运行 C# 脚本。");
                StartScene();
            }
            catch
            {
                Stop();
                throw;
            }
        }

        void StartScene()
        {
            video?.Dispose();
            video = null;
            audio?.Dispose();
            session?.Dispose();
            Bind(doc.Scene.Clone());
            initial=scene!.Objects.ToArray();
            session = new PlaySession(scene!) { Burst=particles.Burst };
            session.SceneChanged += () => Bind(session.Scene);
            audio = new GameAudio(session, doc.ProjectRoot);
            CuiGuang.Input.HostWindow = hwnd;
            session.Start(scripts, doc.ProjectRoot.Length == 0 ? null : doc.ProjectRoot);
            score = 0;
            keys.Clear();
            game = true;
            paused = false;
            Mode();
        }

        void Stop()
        {
            video?.Dispose();
            video = null;
            audio?.Dispose();
            audio = null;
            try { session?.Dispose(); }
            finally
            {
                session = null;
                initial=[];
                scripts?.Dispose();
                scripts = null;
                keys.Clear();
                Bind(doc.Scene);
                game = paused = false;
                Mode();
            }
        }

        void Step(float dt)
        {
            if (session == null) return;
            CuiGuang.Input.Sample(keys,CuiGuang.Input.MousePosition);
            session.Step(dt);
            if (session.RestartRequested) { StartScene(); return; }
            if (!session.Paused) particles.Step(session.Scene,dt);
            if (session.Score != score)
            {
                score = session.Score;
                CuiGuang.Debug.Log($"得分 {score} / {session.Goal}" + (session.Won ? "    挑战完成" : ""));
            }
        }

        public void Handle(JsonElement data,double received)
        {
            string op = data.GetProperty("op").GetString()!;
            int Int(string key) => data.GetProperty(key).GetInt32();
            float Float(string key)
            {
                float n = data.GetProperty(key).GetSingle();
                return float.IsFinite(n) ? n : throw new InvalidDataException("无效数值。");
            }
            bool Bool(string key) => data.TryGetProperty(key, out var node) && node.GetBoolean();
            string PathArg() => data.GetProperty("path").GetString()!;
            if (op == "mediaPreview")
            {
                if (data.TryGetProperty("path", out _))
                {
                    preview ??= new MediaPreviewHost(hwnd);
                    preview.Show(PathArg(), Int("x"), Int("y"), Int("width"), Int("height"));
                }
                else preview?.Hide();
                return;
            }
            if (op=="flight")
            {
                if (scene==null || game || width==0 || height==0) return;
                bool idle=!Continuous;
                flight.SpeedScale=NavigationScale;
                if (flight.Set(camera,Int("mask"),received))
                {
                    dirty=true;
                    pivot=null;
                    if (idle) { sampleStart=received; frames=0; }
                }
                return;
            }
            if (op is "load" or "new" or "newProject" or "restoreBackup" or "home" or "focus" or "play" or "planeView")
                flight.Reset();
            dirty = true;
            if (op == "size")
            {
                history.Reset();
                width = Math.Clamp(Int("width"), 0, 16384);
                height = Math.Clamp(Int("height"), 0, 16384);
                if (width==0 || height==0) flight.Reset();
                framePending = true;
                return;
            }
            if (op is "load" or "new" or "newProject")
            {
                if (session != null) throw new InvalidOperationException("请先停止运行。");
                CuiGuang.Debug.Sink = message => Reply(new { kind = "log", message });
                if (op == "newProject") doc.CreateProject(PathArg(),
                    data.TryGetProperty("template",out var template) ? template.GetString() ?? "3d" : "3d");
                else doc.Open(op == "new" ? "" : PathArg(), op == "new");
                Bind(doc.Scene);
                history.Reset();
                game = false;
                camera.Match(mainCamera);
                before2D = null;
                framePending = true;
                Reply(doc.Message("loaded", Device));
                workbooks?.Dispose();
                workbooks = null;
                if (doc.ExplicitProject)
                {
                    try
                    {
                        workbooks = new WorkbookWatcher(doc.ProjectRoot, (count, error) =>
                            Reply(new { kind = "workbooks", count, error }));
                    }
                    catch (Exception ex) { Reply(new { kind = "log", message = "无法监听 Assets/Xlsx  ·  " + ex.Message }); }
                }
                return;
            }
            if (op == "contextPick" && scene == null)
            {
                Reply(new { kind = "contextPicked", id = -1 });
                return;
            }
            if (scene == null) throw new InvalidOperationException("请先打开场景。");
            switch (op)
            {
                case "refreshTables": workbooks?.Refresh(); return;
                case "openScript":
                case "openCodeProject":
                    string? script = op=="openScript" ? PathArg() : null;
                    int line = data.TryGetProperty("line",out var location) && location.TryGetInt32(out var number) ? number : 0;
                    try
                    {
                        string? notice = script == null ? ScriptIde.OpenProject(doc.ProjectRoot) :
                            ScriptIde.Open(doc.ProjectRoot,script,line);
                        Reply(new { kind="scriptEditor", ok=true, message=notice ??
                            (script == null ? "已打开 C# 工程。" : $"已在 C# 工程中打开 {Path.GetFileName(script)}") });
                    }
                    catch (Exception error)
                    {
                        Reply(new { kind="scriptEditor", ok=false, path=script, line, message=error.GetBaseException().Message });
                    }
                    return;
                case "keepTransforms":
                    if(session==null) throw new InvalidOperationException("请先开始运行。");
                    var selected=data.GetProperty("ids").Deserialize<int[]>() ?? [];
                    bool changed=doc.KeepTransforms(scene,initial,selected,Bool("positionOnly"));
                    Reply(doc.Message("changed",Device));
                    Reply(new {kind="log",message=changed ? "已取回当前局部变换，停止后可撤销。" : "选中的变换与编辑场景一致。"});
                    return;
                case "profile":
                    profiling=Bool("value");
                    history.Reset();
                    sampleStart=time.Elapsed.TotalSeconds;
                    frames=0;
                    return;
                case "play": Begin(); return;
                case "stop": Stop(); return;
                case "pause":
                    if (session != null) paused = !paused;
                    Mode(); return;
                case "step":
                    if (session != null) { paused = true; Step(1f/60); }
                    Mode(); return;
                case "view": game = Bool("game"); keys.Clear(); Mode(); return;
                case "pointer": case "click":
                    if (session != null && game)
                    {
                        var point = new Vector2(Float("x")*width,Float("y")*height);
                        CuiGuang.Input.PointerMoved(point);
                        if (op == "click") chain?.ClickHud(session,point.X,point.Y);
                    }
                    return;
                case "tool":
                    tool = data.GetProperty("tool").GetString() ?? "move";
                    axis = data.TryGetProperty("axis",out var a) && a.TryGetInt32(out int value) ? value : -1;
                    return;
                case "key":
                    string key = data.GetProperty("key").GetString()!;
                    if (game && session != null && Bool("down")) keys.Add(key); else keys.Remove(key);
                    return;
                case "select":
                    framePending = true;
                    int index = Int("id");
                    if ((uint)index < doc.Scene.Objects.Count) doc.Selected = index;
                    multi=data.TryGetProperty("ids",out var ids)&&ids.GetArrayLength()>1
                        ? ids.EnumerateArray().Select(id=>doc.Scene.Objects[id.GetInt32()]).ToArray() : null;
                    pivot = null;
                    return;
                case "home": camera.Match(mainCamera); before2D = null; pivot = null; return;
                case "planeView":
                    if (Bool("value") && before2D == null)
                    {
                        before2D = camera;
                        var center2D = doc.Object.Source is World.Camera or World.Light
                            ? Vector3.Zero : SelectionCenter();
                        camera = new FlyCamera
                        {
                            Orthographic = true,
                            OrthoHeight = before2D.Orthographic ? before2D.OrthoHeight : 10,
                            Position = Bool("initial") ? before2D.Position : center2D + Vector3.UnitZ * 10
                        };
                        if (Bool("initial")) before2D.Orthographic = false;
                        else FrameUi(false);
                    }
                    else if (!Bool("value") && before2D != null)
                    {
                        camera = before2D;
                        before2D = null;
                    }
                    pivot = null;
                    return;
                case "focus":
                    if (FrameUi(false)) return;
                    var (center, radius) = doc.Scene.BoundsOf(doc.Object);
                    pivot = center;
                    camera.Position = center - camera.Forward * Math.Clamp(radius * 2.3f, 1, 300);
                    camera.OrthoHeight = Math.Clamp(radius * 2.4f, .015f, 300);
                    return;
                case "projection": camera.Orthographic = Bool("ortho"); return;
                case "look": flight.Look(camera,camera.Yaw + Float("x"), camera.Pitch - Float("y"),received); return;
                case "fly": camera.Position += (camera.Right * Float("x") + Vector3.UnitY * Float("y") + camera.Forward * Float("z")) * NavigationScale; return;
                case "orbit":
                    pivot ??= SelectionCenter();
                    Vector3 offset = camera.Position - pivot.Value;
                    float yaw = camera.Yaw, pitch = camera.Pitch;
                    flight.Look(camera,yaw + Float("x"), pitch - Float("y"),received);
                    var rotation = Quaternion.CreateFromYawPitchRoll(-camera.Yaw, camera.Pitch, 0) *
                        Quaternion.Inverse(Quaternion.CreateFromYawPitchRoll(-yaw, pitch, 0));
                    camera.Position = pivot.Value + Vector3.Transform(offset, rotation);
                    return;
                case "pan": camera.Position += (camera.Up * Float("y") - camera.Right * Float("x")) * NavigationScale; return;
                case "zoom":
                    if (camera.Orthographic) camera.OrthoHeight = Math.Clamp(camera.OrthoHeight * MathF.Exp(-Float("delta") * .2f), .015f, 65536);
                    else camera.Position += camera.Forward * (Float("delta") * NavigationScale);
                    return;
                case "pick": case "contextPick":
                    GameObject? picked = null;
                    if (!game && session == null && width > 0 && height > 0)
                    {
                        float x = Float("x"), y = Float("y"), aspect = (float)width / height;
                        if (hasRects)
                            picked = chain?.PickUi(scene, x * width, y * height);
                        picked ??= World.Pick(scene, camera.RayOrigin(x, y, aspect), camera.Ray(x, y, aspect));
                    }
                    if (op == "contextPick")
                        Reply(new { kind = "contextPicked", id = picked == null ? -1 : scene.Objects.IndexOf(picked) });
                    else if (picked != null)
                    {
                        framePending = true;
                        doc.Selected = scene.Objects.IndexOf(picked);
                        multi=null;
                        pivot = null;
                        Reply(new { kind = "selected", id = doc.Selected });
                    }
                    return;
                case "wire": wire = Bool("value"); return;
                case "grid": grid = Bool("value"); return;
                case "live":
                    live = Bool("value");
                    sampleStart = time.Elapsed.TotalSeconds;
                    frames = 0;
                    return;
            }
            if (op == "backup")
            {
                bool automatic = Bool("auto");
                if (automatic && (session != null || !doc.NeedsBackup)) return;
                if (savingBackup is { IsCompleted:false })
                {
                    if (!automatic) Reply(new {kind="log",message="上一次场景备份正在写入。"});
                    return;
                }
                savingBackup = WriteBackup(automatic);
                return;
            }
            if (session != null) throw new InvalidOperationException("请先停止游戏再修改或保存场景。");
            switch (op)
            {
                case "dialog":
                    if (building is { IsCompleted:false }) throw new InvalidOperationException("正在导出游戏。");
                    flight.Reset();
                    string? root = doc.ProjectRoot.Length > 0 ? doc.ProjectRoot : null;
                    var message = SettingsHost.Show(hwnd,data,doc,root,
                        (destination,choice) => Task.Run(() => Export(ProjectSettings.ResolveScene(root,choice,doc.Scene.Clone()),
                            destination,root,doc.ExplicitProject)),
                        (destination,choice,baseline) => Task.Run(() =>
                        {
                            if (!doc.ExplicitProject || root == null) throw new InvalidOperationException("请先打开游戏项目。");
                            var snapshot = ProjectSettings.ResolveScene(root,choice,doc.Scene.Clone());
                            var files = ExportSources(root,true);
                            return GameExport.ExportDeltaAsync(destination,snapshot,root,files,
                                issues=>Diagnostics(issues,files.Length),baseline);
                        }));
                    Reply(new { kind="dialogClosed", message, preferences=EditorPreferences.Message() });
                    return;
                case "diagnose":
                    if(doc.ProjectRoot.Length==0) throw new InvalidOperationException("请先打开项目，再用 F6 检查 Assets 下的脚本。");
                    if (doc.ExplicitProject) ProjectTables.Sync(doc.ProjectRoot);
                    var clock = Stopwatch.StartNew();
                    var sources = Directory.GetFiles(Path.Combine(doc.ProjectRoot, "Assets"), "*.cs", StudioDocument.ScanOptions);
                    // Emit to memory only. Never load the assembly or invoke user code during F6.
                    Diagnostics(GameCompiler.Compile(sources).Issues,sources.Length,clock.Elapsed.TotalMilliseconds);
                    return;
                case "componentMenu":
                    Reply(new { kind="componentMenu", scripts=doc.ScriptCatalog().Menu });
                    return;
                case "assetMenu":
                    Reply(new {kind="assetMenu",configs=AssetTemplates.Configs(doc.ProjectRoot).Select(c=>new {c.title,c.file,c.type})});
                    return;
                case "uiMove": case "edit":
                    bool record = Bool("record");
                    if (op == "uiMove")
                    {
                        if (game || multi != null) throw new InvalidOperationException("请在场景中选择单个 UI 控件。");
                        doc.MoveUi(Int("id"),new(Float("x"),Float("y")),record,data.TryGetProperty("z",out _) ? Float("z") : null);
                        framePending = true;
                    }
                    else doc.Edit(data, record);
                    pivot = null;
                    if (record) Reply(new {kind="history",canUndo=doc.CanUndo,canRedo=doc.CanRedo,dirty=doc.Dirty});
                    return;
                case "save":
                    doc.Save(PathArg(), Bool("overwrite"));
                    Reply(new {kind="saved",path=doc.FilePath,canUndo=doc.CanUndo,canRedo=doc.CanRedo,dirty=doc.Dirty,
                        projectRoot=doc.ProjectRoot,projectFile=doc.ProjectFile,projectExplicit=doc.ExplicitProject});
                    return;
                case "build":
                    if (building is { IsCompleted:false }) throw new InvalidOperationException("正在导出游戏。");
                    string folder=Path.GetFullPath(PathArg());
                    string? project=doc.ProjectRoot.Length > 0 ? doc.ProjectRoot : null;
                    bool scripts=doc.ExplicitProject;
                    var snapshot=doc.Scene.Clone();
                    building=Task.Run(()=>BuildGame(snapshot,folder,project,scripts));
                    return;
                case "restoreBackup":
                    doc.RestoreBackup(data.GetProperty("name").GetString() ?? "");
                    Bind(doc.Scene);
                    game = false;
                    camera.Match(mainCamera);
                    before2D = null;
                    framePending = true;
                    Reply(doc.Message("loaded",Device));
                    return;
                case "undo": case "redo": doc.History(op == "redo"); break;
                default:
                    try { doc.Change(op, data, camera); }
                    finally { Bind(doc.Scene); }
                    break;
            }
            Bind(doc.Scene);
            if (op == "create") FrameUi(true);
            else if (op == "property" && data.GetProperty("name").GetString() == "RenderMode") FrameUi(false);
            Reply(doc.Message("changed", Device));
        }

        public void Draw()
        {
            if (scene == null) return;
            if (width == 0 || height == 0)
            {
                // Finish priming a clip if the viewport disappeared before its first frame.
                video?.Tick(game:false,paused:true);
                return;
            }
            if (!Continuous && !dirty && video?.NeedsTick != true) return;
            if (chain == null)
            {
                chain = new(renderer, hwnd, width, height);
                handles = new(renderer);
                chain.DrawOverlay = handles.Draw;
            }
            chain.Navigating=flight.Moving;
            double now = time.Elapsed.TotalSeconds;
            flight.Frame(camera,now);
            if (session != null && !paused)
            {
                try { Step((float)Math.Clamp(now - lastStep, 0, .1)); }
                catch (Exception e) { Stop(); Reply(new { kind = "error", message = e.GetBaseException().Message }); }
                lastStep = now;
            }
            double simulated = profiling ? time.Elapsed.TotalSeconds : 0;
            if (session != null) animationTime = session.Elapsed;
            else if (live) animationTime = (float)now;
            if (game) gameCamera.Match(mainCamera);
            var view = game ? gameCamera : camera;
            var frame = new RenderFrame(width, height, view.View, view.Projection((float)width / height),
                view.Position, World.Sun(sun), sun.ActiveInHierarchy ? scene.SunIntensity : 0,
                animationTime, scene.Shadows && sun.ActiveInHierarchy, !game && wire, !game && grid,
                game ? null : session==null ? doc.Object : initial[doc.Selected])
                { Selection=game || session!=null ? null : multi };
            var ui = new UiView(scene,width,height,frame.View,frame.Projection,!game);
            handles!.Prepare(frame, session != null ? "pan" : tool, axis, ui, game ? null : scene);
            if (session == null)
            {
                var emitter = SelectedEmitter;
                if (emitter != previewEmitter)
                {
                    previewEmitter = emitter;
                    particles.Reset();
                    lastPreview = now;
                }
                if (emitter != null)
                {
                    particles.Step(scene,(float)Math.Clamp(now-lastPreview,0,.1),emitter);
                    lastPreview = now;
                }
            }
            if (session != null)
            {
                video ??= new GameVideo(session,doc.ProjectRoot,chain);
                video.Tick(game,paused);
            }
            bool previewUi = session == null ? hasRects : !game;
            retryPresent = !chain.Present(scene, frame, game ? session : null, previewUi, particles, ui);
            if (retryPresent) { history.Reset(); return; }
            if (checkFlight)
                Reply(new { kind="flightFrame", x=camera.Position.X, y=camera.Position.Y, z=camera.Position.Z, mask=flight.Mask, time=now });
            if (profiling && history.Add(now, simulated, time.Elapsed.TotalSeconds))
                Reply(history.Report());
            frames++;
            double elapsed = time.Elapsed.TotalSeconds - sampleStart;
            // The host reveals its child HWND on a successful frame of this
            // size, including while live mode is still accumulating FPS data.
            if (framePending || !Continuous || elapsed >= 1)
            {
                Reply(new { kind = "stats", width, height, triangles = renderer.VisibleTriangleCount,
                    uiRect = previewUi && !game && session == null && multi == null ? doc.ProjectedRect(ui) : null,
                    handles = handles.Segments, draws = renderer.DrawCalls, fps = Continuous && elapsed >= 1 ? (int)Math.Round(frames / elapsed) : 0 });
                framePending = false;
                if (!Continuous || elapsed >= 1)
                {
                    frames = 0;
                    sampleStart = time.Elapsed.TotalSeconds;
                }
            }
            dirty = false;
        }

        public void Dispose()
        {
            video?.Dispose();
            preview?.Dispose();
            workbooks?.Dispose();
            savingBackup?.GetAwaiter().GetResult();
            building?.GetAwaiter().GetResult();
            audio?.Dispose();
            session?.Dispose();
            scripts?.Dispose();
            CuiGuang.Debug.Sink = null;
            chain?.Dispose();
            renderer.Dispose();
        }
    }
}
