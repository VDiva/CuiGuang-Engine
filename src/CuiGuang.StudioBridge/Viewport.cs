using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Rendering;
using CuiGuang.Editor;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    sealed partial class Viewport(nint hwnd,bool checkFlight) : IDisposable
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern uint GetDpiForWindow(nint window);

        float viewportDpi = 1;
        Renderer renderer = new();
        readonly SettingsHost tools = new(hwnd);
        RenderPipelineAsset? renderPipeline => ViewPipeline();
        int deviceFailures;
        readonly FlyCamera gameCamera = new();
        FlyCamera camera = new();
        FlyCamera? before2D;
        readonly CameraFlight flight = new();
        readonly Stopwatch time = Stopwatch.StartNew();
        public double Clock => time.Elapsed.TotalSeconds;
        public bool Profiling => profiling;
        public void ProfileCommand(string name,double start)
        {
            if (profiling) history.Command(name,(Clock-start)*1000);
        }
        readonly StudioDocument doc = new();
        readonly GameInput input = new();
        bool cursorLocked;
        ScriptReload? reload;
        Renderer.WindowOutput? chain;
        Renderer.ViewHandles? handles;
        readonly SceneParticles particles = new();
        InspectorColors.Preview? colorPreview;
        GameObject? previewEmitter;
        double lastPreview;
        string tool = "move";
        int axis = -1;
        ScriptLibrary? scripts;
        PlaySession? session;
        AnimationWatch.Server? animationWatch;
        readonly BlueprintWatch.Runtime blueprints=new();
        BlueprintWatch.Server? blueprintServer;
        string? blueprintBanner;
        PlayInspector? play;
        GameObject[]? multi;
        GameAudio? audio;
        GameVideo? video;
        MediaPreviewHost? preview;
        Scene? scene;
        Task? savingBackup;
        Task? building;
        readonly CancellationTokenSource shutdown = new();
        WorkbookWatcher? workbooks;
        readonly FrameHistory history = new();
        bool profiling;
        (int index,GameObject owner)? trackedAgent;
        long? lastStepBytes;

        static object Diagnostics(GameCompiler.Issue[] issues, int count, double? ms=null, ulong? reqId=null, int? total=null)
        {
            var result = new { kind="diagnostics", count, ms, total=total ?? issues.Length,
                issues=issues.Select(x=>new {file=x.File, line=x.Line, message=x.Message}).ToArray() };
            Reply(result, reqId);
            return result;
        }

        object Diagnose(ulong? reqId = null)
        {
            if(doc.ProjectRoot.Length==0) throw new InvalidOperationException("请先打开项目，再用 F6 检查 Assets 下的脚本。");
            if (doc.ExplicitProject)
            {
                ProjectTables.Sync(doc.ProjectRoot);
                UiPrefabScripts.Sync(doc.ProjectRoot);
            }
            var clock = Stopwatch.StartNew();
            var sources = Runtime.RuntimeAssets.GameScripts(doc.ProjectRoot);
            // Emit to memory only. Never load the assembly or invoke user code during F6.
            var result = GameCompiler.Compile(sources, projectRoot:doc.ProjectRoot);
            return Diagnostics(result.Issues,sources.Length,clock.Elapsed.TotalMilliseconds, reqId, result.TotalErrors);
        }

        static string[] ExportSources(string? project,bool includeScripts)
        {
            if (!includeScripts || project == null) return [];
            ProjectTables.Sync(project);
            UiPrefabScripts.Sync(project);
            return Runtime.RuntimeAssets.GameScripts(project);
        }

        static Task<string> Export(Scene snapshot, string folder, string? project, bool includeScripts, string platform)
        {
            var sources = ExportSources(project,includeScripts);
            return GameExport.BuildAsync(folder, snapshot, project, sources, issues => Diagnostics(issues,sources.Length),platform);
        }

        static async Task BuildGame(Scene snapshot, string folder, string? project, bool includeScripts, ulong? reqId, CancellationToken token, string platform)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("游戏输出目录不存在。");
                var output = await Export(snapshot, folder, project, includeScripts,platform).ConfigureAwait(false);
                if (token.IsCancellationRequested) return;
                Reply(new {kind="built",platform,path=platform=="Windows" ? Path.Combine(output,"Game.exe") : output}, reqId);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch(Exception error)
            {
                if (!token.IsCancellationRequested)
                    Reply(new {kind="error",message="导出失败，"+error.GetBaseException().Message}, reqId);
            }
        }

        async Task WriteBackup(bool automatic, CancellationToken token)
        {
            try
            {
                string path = await doc.Backup(token).ConfigureAwait(false);
                if (token.IsCancellationRequested) return;
                Reply(new { kind="log",message=(automatic?"已自动备份场景   ":"已备份场景   ")+Path.GetFileName(path) });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                    Reply(new { kind="backupError",message="场景备份失败，"+ex.GetBaseException().Message });
            }
        }
        readonly GameObject fallbackCamera = new("预览摄像机") { Position = new(0, 2.15f, 9) };
        readonly GameObject fallbackSun = new("预览平行光") { Enabled = false };
        GameObject sun = null!, mainCamera = null!;
        int width, height, frames, score;
        bool gameSafeArea;
        bool grid, wire, live, dirty, game, manualPause;
        bool paused => manualPause || blueprints.Paused;
        bool framePending, handlesDirty, viewDirty, retryPresent;
        double sampleStart, lastStep;
        float animationTime;
        Vector3? pivot;
        bool hasRects;
        UiView SceneView => new(scene!,width,height,camera.View,camera.Projection((float)Math.Max(1,width)/Math.Max(1,height)),true);

        GameObject FocusObject => play?.Find(play.Selected) ?? doc.Object;
        Vector3 SelectionCenter() => multi != null ? LevelSelection.Bounds(scene!, multi).Center : SceneView.TryProject(FocusObject,out var quad)
            ? quad.WorldCenter : scene!.BoundsOf(FocusObject).Center;


        void OrientView(Vector3 side)
        {
            // Keep the point under the center of the viewport stationary across
            // axis snaps and projection changes, even after panning off the selection.
            flight.Reset();
            float near = camera.NearPlane * 1.01f;
            float far = MathF.Max(near, camera.FarPlane * .95f);
            float depth = Vector3.Dot((pivot ?? SelectionCenter()) - camera.Position, camera.Forward);
            float distance = Math.Clamp(depth > near ? depth : 10, near, far);
            var center = camera.Position + camera.Forward * distance;
            if (side == Vector3.Zero)
            {
                float span = 2 * MathF.Tan(camera.FieldOfView * .5f);
                if (camera.Orthographic)
                    distance = Math.Clamp(camera.OrthoHeight / span, near, far);
                else
                    camera.OrthoHeight = Math.Clamp(distance * span, .015f, 65536);
                camera.Orthographic = !camera.Orthographic;
                Reply(new { kind = "projectionChanged", ortho = camera.Orthographic });
            }
            else
            {
                float yaw = side.Y != 0 ? 0 : MathF.Atan2(-side.X, side.Z);
                camera.Look(yaw, -side.Y * MathF.PI * .5f);
            }
            camera.Position = center - camera.Forward * distance;
            pivot = center;
            framePending = handlesDirty = true;
        }

        bool FrameUi(bool creation)
        {
            if (game || width == 0 || height == 0) return false;
            var owner = FocusObject;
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
            handlesDirty = true;
            return true;
        }

        float NavigationScale
        {
            get
            {
                if (!hasRects || !SceneView.TryProject(FocusObject,out var quad)) return 1;
                var depth = Vector3.Dot(quad.WorldCenter-camera.Position,camera.Forward);
                return Math.Max(1,(camera.Orthographic ? camera.OrthoHeight : depth)/10);
            }
        }
        GameObject? SelectedEmitter => session==null && !game && scene!=null && doc.Object.Get<ParticlesComponent>() is ({Rate: > 0} or {Graph: not null})
            && doc.Object.ActiveInHierarchy && !hidden.Contains(doc.Object) ? doc.Object : null;
        bool Continuous => flight.Moving || live || profiling || session != null && !paused || SelectedEmitter!=null;
        // A skipped Present must not leave an on-demand view waiting forever
        // for a new edit. Wait on the command queue so input stays responsive.
        int VideoTimeout => video?.NeedsTick == true ? 25 : reload != null || animationWatch != null || blueprintServer!=null ? 100 : Timeout.Infinite;
        public int CommandTimeout => (decoding != null || linkedRead != null && CanCommitLinked) && !Continuous ? 20
            : scene == null || width == 0 || height == 0 ? VideoTimeout
            : retryPresent ? 80 : Continuous ? 0 : dirty || auxDirty || auxPending ? 25 : VideoTimeout;
        string Device => $"{renderer.DeviceName}      {NativeEngine.Backend}";

        void Bind(Scene value)
        {
            colorPreview = null;
            CancelPlacement();
            marquee = null;
            particles.Reset();
            previewEmitter=null;
            multi=null;
            framePending=true;
            handlesDirty=true;
            if(scene!=value) trackedAgent=null;
            scene = value;
            if (doc.RegionActive || hidden.Count > 0 || VisibilitySettings.Ids.Count > 0 || filtered != null) RefreshVisibility();
            hasRects = value.Objects.Any(o => o.Get<RectTransformComponent>() != null);
            SelectView(value);
            pivot = null;
            RebindBrush();
        }

        void SelectView(Scene value)
        {
            sun = World.FindPrimaryLight(value) ?? fallbackSun;
            mainCamera = World.FindMainCamera(value) ?? fallbackCamera;
            viewDirty = false;
        }

        void RefreshHierarchy(bool refreshSelection = true)
        {
            if (play?.Hierarchy() is not { } message) return;
            if (multi != null && multi.Any(o => play.Find(play.Id(o)) == null)) multi = null;
            Reply(message);
            if (refreshSelection) RefreshInspector();
        }

        void RefreshInspector()
        {
            if (play == null) return;
            int[] ids = multi == null ? [play.Selected] : multi.Select(play.Id).ToArray();
            Reply(doc.NodeUpdatedMessage(ids,background:true,play:play));
        }

        void RestoreInspector()
        {
            var previous = play;
            play = null;
            playVisibility = null;
            if (previous?.Revision > 0)
                Reply(new { kind = "playHierarchy", revision = 0, id = doc.Selected });
            if (previous?.Touched.Count > 0)
                Reply(doc.NodeUpdatedMessage(previous.Touched.ToArray(),background:true));
        }

        void Mode(ulong? reqId = null)
        {
            trackedAgent=null;
            input.Clear();
            framePending=true;
            handlesDirty=true;
            flight.Reset();
            history.Reset();
            if (audio != null) audio.Paused = paused;
            frames = 0;
            sampleStart = lastStep = time.Elapsed.TotalSeconds;
            blueprintBanner=blueprints.Banner;
            RefreshHierarchy(false);
            RefreshInspector();
            Reply(new { kind="mode", playing = session != null, paused, game, blueprintBanner }, reqId);
            SyncCursor();
        }

        void SyncCursor()
        {
            bool locked = game && session != null && !paused && CuiGuang.Input.CursorLocked;
            if (locked == cursorLocked) return;
            cursorLocked = locked;
            Reply(new { kind="cursorLock", locked });
        }

        void PollScripts()
        {
            if (session == null || reload?.Poll() is not { } build) return;
            if (build.Result.Issues.Length != 0) Diagnostics(build.Result.Issues, build.Count,total:build.Result.TotalErrors);
            try
            {
                ScriptReload.Install(session, build, ref scripts);
            }
            catch (Exception error)
            {
                Reply(new { kind="error", message="未能热重载，保留上次成功版本。"+error.GetBaseException().Message });
                return;
            }
            dirty = true;
            SyncCursor();
            Reply(new { kind="diagnosticsClean" });
            CuiGuang.Debug.Log($"已热重载 {build.Count} 个脚本文件。");
            var ids = doc.Scene.Objects.Select((owner, id) => (owner,id))
                .Where(pair => pair.owner.Components.Any(c => c is ScriptComponent)).Select(pair => pair.id).ToArray();
            if (ids.Length != 0) Reply(doc.NodeUpdatedMessage(ids, reconcile:true,play:play));
        }

        void Begin(ulong? reqId = null)
        {
            if (session != null) return;
            try
            {
                if (doc.ExplicitProject)
                {
                    ProjectTables.Sync(doc.ProjectRoot);
                    UiPrefabScripts.Sync(doc.ProjectRoot);
                    var root = doc.ProjectRoot;
                    try { reload = new ScriptReload(root, () => Runtime.RuntimeAssets.GameScripts(root)); }
                    catch (Exception ex) { CuiGuang.Debug.Log("脚本自动重载不可用 · "+ex.GetBaseException().Message); }
                    var sources = Runtime.RuntimeAssets.GameScripts(root);
                    if (sources.Length != 0)
                    {
                        var result = GameCompiler.Compile(sources, projectRoot:root);
                        if (result.Issues.Length!=0) Diagnostics(result.Issues,sources.Length,total:result.TotalErrors);
                        if (result.Assembly == null) throw new InvalidDataException("脚本编译失败，请检查控制台。");
                        scripts = new ScriptLibrary(result.Assembly);
                        CuiGuang.Debug.Log($"已编译 {sources.Length} 个脚本文件。");
                    }
                    Reply(new { kind="diagnosticsClean" });
                }
                else if (doc.Scene.Objects.Any(o => o.Components.Any(c => c is ScriptComponent)))
                    CuiGuang.Debug.Log("单独打开场景仅运行内置组件。请打开可信的 .cgproject 项目以运行 C# 脚本。");
                StartScene(reqId);
            }
            catch
            {
                Stop();
                throw;
            }
        }

        void StartScene(ulong? reqId = null)
        {
            video?.Dispose();
            video = null;
            audio?.Dispose();
            session?.Dispose();
            RestoreInspector();
            session = new PlaySession(doc.Scene.Clone()) { Burst=particles.Burst };
            play = new PlayInspector(session,doc.Selected);
            playVisibility = new();
            Bind(session.Scene);
            blueprints.Begin(session,doc.Scene);
            session.SceneChanged += () => Bind(session.Scene);
            audio = new GameAudio(session, doc.ProjectRoot);
            CuiGuang.Input.HostWindow = hwnd;
            session.Start(scripts, doc.ProjectRoot.Length == 0 ? null : doc.ProjectRoot);
            animationWatch ??= AnimationWatch.Start(doc.ProjectRoot);
            score = 0;
            game = true;
            manualPause = false;
            Mode(reqId);
        }

        void Stop(ulong? reqId = null)
        {
            blueprints.Stop();
            animationWatch?.Dispose();
            animationWatch = null;
            reload?.Dispose();
            reload = null;
            video?.Dispose();
            video = null;
            audio?.Dispose();
            audio = null;
            try { session?.Dispose(); }
            finally
            {
                session = null;
                RestoreInspector();
                scripts?.Dispose();
                scripts = null;
                Bind(doc.Scene);
                game = manualPause = false;
                Mode(reqId);
            }
        }

        void Step(float dt)
        {
            if (session == null) return;
            input.Sample(width, height, cursorLocked);
            session.ProfileStep=profiling;
            long allocated = profiling ? GC.GetAllocatedBytesForCurrentThread() : 0;
            session.Step(dt);
            lastStepBytes = profiling ? GC.GetAllocatedBytesForCurrentThread()-allocated : null;
            if(blueprintBanner!=blueprints.Banner) Mode();
            animationWatch?.Pump(session);
            SyncCursor();
            if (session.RestartRequested && !blueprints.Paused) { StartScene(); return; }
            RefreshHierarchy();
            if (filtered != null && filteredVersion != session.Scene.StructureVersion) RefreshVisibility();
            if (!session.Paused) particles.Step(VisibleScene,CuiGuang.Time.deltaTime);
            if (session.Score != score)
            {
                score = session.Score;
                CuiGuang.Debug.Log($"得分 {score} / {session.Goal}" + (session.Won ? "    挑战完成" : ""));
            }
        }

        public void Handle(JsonElement data,double received,ulong? reqId = null)
        {
            string op = data.GetProperty("op").GetString()!;
            if (op == "colorPreview")
            {
                dirty = auxDirty = true;
                if (colorPreview?.EmitsParticles == true && !data.TryGetProperty("value",out _)) particles.Reset();
                colorPreview = null;
                if (scene != null && session == null && multi == null &&
                    data.TryGetProperty("value", out var value) && Int("id") == doc.Selected)
                    colorPreview = new(doc.Object, Int("index"), data.GetProperty("name").GetString()!, value.GetString()!);
                return;
            }
            if (transforming != null && op == "backup" && Bool("auto")) return;
            if (transforming != null && op is not ("transformDrag" or "flight" or "mediaPreview" or "size" or "auxViews"))
                FinishTransform(false);
            int Int(string key) => data.GetProperty(key).GetInt32();
            float Float(string key)
            {
                float n = data.GetProperty(key).GetSingle();
                return float.IsFinite(n) ? n : throw new InvalidDataException("无效数值。");
            }
            bool Bool(string key) => data.TryGetProperty(key, out var node) && node.GetBoolean();
            string PathArg() => data.GetProperty("path").GetString()!;
            if (session == null && Bool("play"))
                throw new InvalidOperationException("运行已结束，已忽略运行时修改。");
            if (data.TryGetProperty("playRevision",out var revision) && revision.GetInt64() != play?.Revision)
                throw new InvalidOperationException("运行中的对象已改变，请重新选择。");
            if (op == "auxViews") { ArrangeViews(data); return; }
            if (op == "editView") { EditView(data); return; }
            if (op == "viewNavigation") { NavigateView(data); return; }
            if (op == "viewportDisplay") { SetViewDisplay(data.GetProperty("display")); return; }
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
                float speed = data.TryGetProperty("speed", out _) ? Math.Clamp(Float("speed"), .125f, 8f) : 1f;
                flight.SpeedScale=NavigationScale * speed;
                if (flight.Set(camera,Int("mask"),received))
                {
                    dirty=true;
                    handlesDirty=true;
                    pivot=null;
                    if (idle) { sampleStart=received; frames=0; }
                }
                return;
            }
            if (op is "load" or "new" or "newProject" or "restoreBackup" or "home" or "focus" or "play" or "planeView")
                flight.Reset();
            // Ignore input the game cannot consume before marking either view
            // dirty. Previously a pointer event alone could wake a paused scene.
            if (op is "pointer" or "click" or "scroll" or "text" && (session == null || !game || paused)) return;
            if (op == "relative" && !cursorLocked) return;
            if (op == "tileCursor")
            {
                var old = (tileOwner, tileCursor, tileStart, tileTool);
                TrackTile(data);
                if (old != (tileOwner, tileCursor, tileStart, tileTool))
                    dirty = framePending = handlesDirty = true;
                return;
            }
            dirty = true;
            if (op is "play" or "load" or "new" or "newProject" or "restoreBackup" or "worldTool")
                tileOwner = -1;
            if (op is not ("orbit" or "pan" or "look" or "fly" or "zoom" or "flight" or "profile" or "pointer" or "relative"))
                auxDirty = true;
            if (op == "worldTool") { WorldTool(data); return; }
            if (op is "play" or "load" or "new" or "newProject" or "restoreBackup" or "planeView" ||
                op == "view" && Bool("game")) ExitBrush();
            if (op == "cancelPlacement") { CancelPlacement(); return; }
            if (op is "previewPlacement" or "placeAsset")
            {
                if (scene == null || session != null || game || width <= 0 || height <= 0)
                {
                    CancelPlacement();
                    if (op == "placeAsset") throw new InvalidOperationException("请在编辑模式的关卡视口中放置资源。");
                    return;
                }
                var shape = data.TryGetProperty("shape", out var shapeName) ? shapeName.GetString() : null;
                var pointer = new PlacementSample(shape ?? PathArg(), Float("x"), Float("y"), Float("snap"), shape,
                    Modeling.ModelPart.From(data));
                if (op == "previewPlacement")
                {
                    placementPointer = pointer;
                    return;
                }
                if (QueueCommit(op,data,reqId,pointer)) return;
                Place(pointer);
                Reply(doc.Message("changed", Device), reqId);
                return;
            }
            if (op is "view" or "play" or "load" or "new" or "newProject") CancelPlacement();
            if (op == "size")
            {
                history.Reset();
                viewportDpi = Math.Max(1, GetDpiForWindow(hwnd) / 96f);
                width = Math.Clamp(Int("width"), 0, 16384);
                height = Math.Clamp(Int("height"), 0, 16384);
                gameSafeArea = Bool("gameSafe");
                if (width==0 || height==0) { flight.Reset(); CancelPlacement(); }
                framePending = true;
                handlesDirty = true;
                return;
            }
            if (op is "load" or "new" or "newProject")
            {
                if (session != null) throw new InvalidOperationException("请先停止运行。");
                CuiGuang.Debug.Sink = message => Reply(new { kind = "log", message });
                if (op == "newProject") doc.CreateProject(PathArg(),
                    data.TryGetProperty("template",out var template) ? template.GetString() ?? "3d" : "3d",
                    data.TryGetProperty("pipeline",out var pipeline) ? ProjectStarter.ParsePipeline(pipeline.GetString()) : RenderPipelinePreset.BuiltIn);
                else doc.Open(op == "new" ? "" : PathArg(), op == "new",
                    data.TryGetProperty("initialScene", out var initialScene) ? initialScene.GetString() : null);
                editVisibility.Ids.Clear();
                editVisibility.BeforeIsolate = null;
                Bind(doc.Scene);
                history.Reset();
                game = false;
                camera.Match(mainCamera);
                before2D = null;
                ResetEditViews();
                framePending = true;
                handlesDirty = true;
                Reply(doc.Message("loaded", Device), reqId);
                tools.ResetReferences();
                WatchLinkedAssets();
                WarmReferences(doc.ProjectRoot);
                blueprintServer?.Dispose();
                blueprints.Stop();
                blueprintServer=BlueprintWatch.Start(doc.ProjectRoot,blueprints);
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
                Reply(new { kind = "contextPicked", id = -1 }, reqId);
                return;
            }
            if (scene == null) throw new InvalidOperationException("请先打开场景。");
            if (op == "visibility") { Visibility(data); return; }
            if (session == null && (!game || op == "pivot"))
            {
                switch (op)
                {
                    case "pivot":
                        centerPivot = Bool("center");
                        localAxes = Bool("local");
                        handlesDirty = true;
                        return;
                    case "marquee":
                        marquee = Bool("cancel") ? null : new Vector4(Float("x"), Float("y"), Float("x2"), Float("y2"));
                        if (Bool("done") && marquee is { } box)
                        {
                            marquee = null;
                            var matrix = camera.View * camera.Projection((float)Math.Max(1,width) / Math.Max(1,height));
                            PickSet(LevelSelection.Box(VisibleScene, matrix, box), data);
                        }
                        return;
                    case "transformDrag": TransformDrag(data); return;
                }
            }
            if (op is "pivot" or "marquee" or "transformDrag") return;
            switch (op)
            {
                case "refreshLinks": UpdateLinkedAssets(data); return;
                case "endDiagnostics":
                    trackedAgent=null;
                    doc.EndDiagnostics();
                    return;
                case "runtimeDiagnostics":
                    string section=data.GetProperty("section").GetString()!;
                    int page=data.TryGetProperty("page",out var requestedPage) ? requestedPage.GetInt32() : 0;
                    string? address=data.TryGetProperty("address",out var texture) ? texture.GetString() : null;
                    if(section!="navigation") trackedAgent=null;
                    else if(data.TryGetProperty("pin",out var pin))
                    {
                        int agentId=pin.GetInt32();
                        trackedAgent=agentId<0 ? null : (agentId,doc.ResolveAgent(scene,agentId,data.GetProperty("key").GetInt64()));
                    }
                    Reply(doc.Diagnostics(scene,section,page,address,section=="textures" ? renderer.GetAtlasStats() : [],
                        trackedAgent?.owner),reqId);
                    return;
                case "surfaceTools":
                {
                    string operation=data.GetProperty("tool").GetString()??"";
                    if((session!=null || brush!=null) && operation!="maps")
                        throw new InvalidOperationException("请先停止运行并退出世界工具。");
                    flight.Reset();
                    string info=tools.EditSurface(data,operation,doc,renderer);
                    if(operation!="maps") { Bind(doc.Scene); handlesDirty=framePending=true; }
                    Reply(doc.Message("changed",Device,message:info),reqId);
                    return;
                }
                case "sceneDirector":
                    if (session!=null || brush!=null) throw new InvalidOperationException("请停止运行并退出世界工具。");
                    if(data.GetProperty("action").GetString()=="previewShot")
                    {
                        PreviewShot(data.GetProperty("seconds").GetSingle());
                        Reply(doc.DirectorStatus("镜头预览 · 视角菜单可返回原视图"),reqId);
                        return;
                    }
                    (bool changed,string note) edit;
                    try { edit=doc.DirectScene(data); }
                    catch { Bind(doc.Scene); throw; }
                    if(edit.changed)
                    {
                        Bind(doc.Scene);
                        handlesDirty=framePending=true;
                        Reply(doc.Message("changed",Device,message:edit.note),reqId);
                    }
                    Reply(doc.DirectorStatus(edit.note),edit.changed ? null : reqId);
                    return;
                case "scenePerformance":
                    if (session!=null) throw new InvalidOperationException("请停止运行后检查编辑场景。");
                    Reply(doc.InspectPerformance(),reqId);
                    return;
                case "indexModelClip":
                    try { doc.IndexModelClip(data.GetProperty("root").GetString()!, PathArg()); }
                    catch (Exception ex) { Reply(new { kind = "syncWarning", message = ex.Message }); }
                    return;
                case "trackRenames":
                    try { doc.TrackAssetRenames(data); }
                    catch (IOException ex) { Reply(new { kind = "syncWarning", message = ex.Message }); }
                    return;
                case "organizeAsset":
                    if (session != null) throw new InvalidOperationException("停止运行后可整理资源。");
                    Reply(doc.OrganizeAsset(data,hwnd), reqId); return;
                case "referenceGraph": ShowReferences(PathArg()); return;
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
                            (script == null ? "已打开 C# 工程。" : $"已在 C# 工程中打开 {Path.GetFileName(script)}") }, reqId);
                    }
                    catch (Exception error)
                    {
                        Reply(new { kind="scriptEditor", ok=false, path=script, line, message=error.GetBaseException().Message }, reqId);
                    }
                    return;
                case "keepPlayEdits":
                    if (session==null || play==null) throw new InvalidOperationException("请先开始运行。");
                    int ownerId=Int("id");
                    int applied=doc.KeepPlayEdits(play,ownerId,data.GetProperty("tickets").Deserialize<long[]>() ?? []);
                    Reply(doc.NodeUpdatedMessage([ownerId],message:$"已保留 {applied} 项手调参数，停止后可撤销。",play:play),reqId);
                    return;
                case "keepTransforms":
                    if(session==null) throw new InvalidOperationException("请先开始运行。");
                    var selected=data.GetProperty("ids").Deserialize<int[]>() ?? [];
                    bool changed=doc.KeepTransforms(scene,play!.Initial,selected,Bool("positionOnly"));
                    handlesDirty = true;
                    var kept = doc.TakeAffectedIds();
                    Reply(doc.NodeUpdatedMessage(kept,
                        message: changed ? "已取回当前局部变换，停止后可撤销。" : "选中的变换与编辑场景一致。",
                        selectionIds: kept,play:play), reqId);
                    return;
                case "profile":
                    profiling=Bool("value");
                    if(!profiling) trackedAgent=null;
                    history.Reset();
                    sampleStart=time.Elapsed.TotalSeconds;
                    frames=0;
                    return;
                case "play": Begin(reqId); return;
                case "stop": Stop(reqId); return;
                case "pause":
                    if (blueprints.Paused) blueprints.Resume(false);
                    else if (session != null) manualPause = !manualPause;
                    Mode(reqId); return;
                case "step":
                    if (blueprints.Paused) blueprints.Resume(true);
                    else if (session != null) { manualPause = true; Step(1f/60); }
                    Mode(reqId); return;
                case "view": marquee = null; game = Bool("game"); Mode(reqId); return;
                case "clearInput": input.Clear(); return;
                case "scroll":
                    if (game && session != null && !paused)
                    {
                        if (!cursorLocked && data.TryGetProperty("pointerX", out _) && data.TryGetProperty("pointerY", out _))
                            CuiGuang.Input.PointerMoved(new(Float("pointerX") * width, Float("pointerY") * height));
                        input.Scroll(new(Float("x"),Float("y")));
                    }
                    return;
                case "relative":
                    if (cursorLocked) input.Move(new(Float("x"),Float("y")));
                    return;
                case "text":
                    if (game && session != null && !paused) input.Commit(data.GetProperty("text").GetString() ?? "");
                    return;
                case "pointer": case "click":
                    if (session != null && game && !paused)
                    {
                        var point = cursorLocked ? new Vector2(width/2,height/2) : new Vector2(Float("x")*width,Float("y")*height);
                        CuiGuang.Input.PointerMoved(point);
                        if (op == "click") chain?.ClickHud(session,point.X,point.Y);
                    }
                    return;
                case "tool":
                    tool = data.GetProperty("tool").GetString() ?? "move";
                    axis = data.TryGetProperty("axis",out var a) && a.TryGetInt32(out int value) ? value : -1;
                    handlesDirty = true;
                    return;
                case "key":
                    string key = data.GetProperty("key").GetString()!;
                    if (game && session != null && !paused) input.Key(key, Bool("down"));
                    return;
                case "select":
                    framePending = true;
                    handlesDirty = true;
                    int index = Int("id");
                    if (play != null)
                    {
                        play.Require(index);
                        play.Selected = index;
                    }
                    else if ((uint)index < doc.Scene.Objects.Count) doc.Selected = index;
                    multi=data.TryGetProperty("ids",out var ids)&&ids.GetArrayLength()>1
                        ? ids.EnumerateArray().Select(id=>play?.Require(id.GetInt32()) ?? doc.Scene.Objects[id.GetInt32()]).ToArray() : null;
                    pivot = null;
                    RefreshInspector();
                    return;
                case "home": ResetViewNavigation(); camera.Match(mainCamera); before2D = null; pivot = null; handlesDirty = true; return;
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
                    handlesDirty = true;
                    return;
                case "focus":
                    handlesDirty = true;
                    if (multi == null && FrameUi(false)) return;
                    var (center, radius) = LevelSelection.Bounds(scene, Selection);
                    pivot = center;
                    camera.Position = center - camera.Forward * Math.Clamp(radius * 2.3f, 1, 300);
                    camera.OrthoHeight = Math.Clamp(radius * 2.4f, .015f, 300);
                    FrameCompanions(center,camera.OrthoHeight);
                    return;
                case "projection":
                    if (session == null && brush == null && before2D == null) SetEditorProjection(Bool("ortho"));
                    else { camera.Orthographic = Bool("ortho"); handlesDirty = true; }
                    return;
                case "look": flight.Look(camera,camera.Yaw + Float("x"), camera.Pitch - Float("y"),received); handlesDirty = true; return;
                case "fly": camera.Position += (camera.Right * Float("x") + Vector3.UnitY * Float("y") + camera.Forward * Float("z")) * NavigationScale; handlesDirty = true; return;
                case "orbit":
                    pivot ??= brush?.Center ?? SelectionCenter();
                    Vector3 offset = camera.Position - pivot.Value;
                    float yaw = camera.Yaw, pitch = camera.Pitch;
                    flight.Look(camera,yaw + Float("x"), pitch - Float("y"),received);
                    var rotation = Quaternion.CreateFromYawPitchRoll(-camera.Yaw, camera.Pitch, 0) *
                        Quaternion.Inverse(Quaternion.CreateFromYawPitchRoll(-yaw, pitch, 0));
                    camera.Position = pivot.Value + Vector3.Transform(offset, rotation);
                    handlesDirty = true;
                    return;
                case "pan": camera.Position += (camera.Up * Float("y") - camera.Right * Float("x")) * NavigationScale; handlesDirty = true; return;
                case "zoom":
                    if (camera.Orthographic) camera.OrthoHeight = Math.Clamp(camera.OrthoHeight * MathF.Exp(-Float("delta") * .2f), .015f, 65536);
                    else camera.Position += camera.Forward * (Float("delta") * NavigationScale);
                    handlesDirty = true;
                    return;
                case "pick": case "contextPick":
                    GameObject? picked = null;
                    if (!game && (session == null || op == "pick") && width > 0 && height > 0)
                    {
                        float x = Float("x"), y = Float("y"), aspect = (float)width / height;
                        if (op == "pick" && ShowOrientation && handles != null &&
                            handles.TryPickOrientation(new(x * width, y * height), out var side))
                        {
                            if (side == Vector3.Zero) SetEditorProjection(!camera.Orthographic);
                            else OrientView(side);
                            return;
                        }
                        if (op == "pick" && Bool("orientationOnly")) return;
                        if (!hideUi && (hasRects || play != null))
                            picked = chain?.PickUi(VisibleScene, x * width, y * height);
                        if (picked == null && ShowMarkers && handles?.PickMarker(new(x * width, y * height), viewportDpi) is {} symbol &&
                            VisibleScene.Objects.Contains(symbol)) picked = symbol;
                        picked ??= World.Pick(VisibleScene, camera.RayOrigin(x, y, aspect), camera.Ray(x, y, aspect));
                        if (picked != null && play != null && play.Id(picked) < 0) return;
                    }
                    if (op == "contextPick")
                        Reply(new { kind = "contextPicked", id = picked == null ? -1 : scene.Objects.IndexOf(picked) }, reqId);
                    else if (!game) PickSet(picked == null ? [] : [picked], data);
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
                savingBackup = WriteBackup(automatic, shutdown.Token);
                return;
            }
            if (play != null && op is "enabled" or "persistent" or "layer" or "anchorPreset" or "property" or "edit")
            {
                try
                {
                    pivot = null;
                    handlesDirty = framePending = true;
                    if (op == "edit") doc.Edit(data,false,play);
                    else
                    {
                        var ids = doc.ChangeDuringPlay(play,op,data);
                        Reply(doc.NodeUpdatedMessage(ids,message:"已修改运行副本，停止后还原。",selectionIds:ids,play:play),reqId);
                    }
                    PlaySession.NotifyUIChanged();
                    RefreshHierarchy();
                }
                catch
                {
                    RefreshInspector();
                    throw;
                }
                return;
            }
            if (op is "uiMove" or "edit")
            {
                int targetId = data.TryGetProperty("id", out var rawId) && rawId.TryGetInt32(out var parsedId)
                    ? parsedId : doc.Selected;
                try
                {
                    if (session != null) throw new InvalidOperationException("请先停止游戏再修改或保存场景。");
                    long previousRevision = doc.EditRevision;
                    bool record = Bool("record");
                    if (op == "uiMove")
                    {
                        if (game || multi != null) throw new InvalidOperationException("请在场景中选择单个 UI 控件。");
                        doc.MoveUi(targetId,new(Float("x"),Float("y")),record,data.TryGetProperty("z",out _) ? Float("z") : null);
                        framePending = true;
                    }
                    else
                    {
                        bool wasEnabled = (uint)targetId < doc.Scene.Objects.Count && doc.Scene.Objects[targetId].Enabled;
                        doc.Edit(data, record);
                        if (wasEnabled != doc.Scene.Objects[targetId].Enabled && doc.EnvironmentIds().ToArray() is { Length: > 0 } skyIds)
                            Reply(doc.NodeUpdatedMessage(skyIds, background: true));
                        // Inline edits can disable a camera, light or parent without rebinding the scene.
                        viewDirty = true;
                    }
                    pivot = null;
                    handlesDirty = true;
                    if (doc.EditRevision != previousRevision)
                        Reply(new {kind="history",canUndo=doc.CanUndo,canRedo=doc.CanRedo,dirty=doc.Dirty}, reqId);
                }
                catch
                {
                    int syncId = (uint)targetId < doc.Scene.Objects.Count ? targetId : doc.Selected;
                    if ((uint)syncId < doc.Scene.Objects.Count)
                        Reply(doc.NodeUpdatedMessage([syncId], reconcile: true));
                    throw;
                }
                return;
            }
            if (session != null) throw new InvalidOperationException("请先停止游戏再修改或保存场景。");
            if (op is "copyObjects" or "copyComponent")
            {
                doc.Change(op, data, camera);
                Reply(new { kind = "clipboard", objects = op == "copyObjects", message = doc.ClipboardText }, reqId);
                return;
            }
            switch (op)
            {
                case "workspace":
                    flight.Reset();
                    if (tools.OpenWorkspace(data, doc, camera, renderer.IsSoftware))
                    {
                        Bind(doc.Scene);
                        Reply(doc.Message("changed", Device, message: doc.Dirty
                            ? $"已应用到「{doc.Scene.Name}」 · Ctrl+S 保存场景到磁盘，Ctrl+Z 撤销应用"
                            : "已返回场景，当前没有待保存的修改"), reqId);
                    }
                    else
                    {
                        if (scene != doc.Scene) Bind(doc.Scene);
                        Reply(new { kind="dialogClosed", message="", preferences=EditorPreferences.Message() }, reqId);
                    }
                    return;
                case "dialog":
                    if (building is { IsCompleted:false }) throw new InvalidOperationException("正在导出游戏。");
                    flight.Reset();
                    string? root = doc.ProjectRoot.Length > 0 ? doc.ProjectRoot : null;
                    var message = tools.Show(data,doc,root,session == null,out bool lightingChanged,
                        (destination,choice,targetPlatform) => Task.Run(() => Export(ProjectSettings.ResolveScene(root,choice,doc.Scene.Clone()),
                            destination,root,doc.ExplicitProject,targetPlatform)),
                        (destination,choice,baseline) => Task.Run(() =>
                        {
                            if (!doc.ExplicitProject || root == null) throw new InvalidOperationException("请先打开游戏项目。");
                            var snapshot = ProjectSettings.ResolveScene(root,choice,doc.Scene.Clone());
                            var files = ExportSources(root,true);
                            return GameExport.ExportDeltaAsync(destination,snapshot,root,files,
                                issues=>Diagnostics(issues,files.Length),baseline);
                        }));
                    doc.ReloadSettings();
                    if (lightingChanged)
                    {
                        Bind(doc.Scene);
                        Reply(doc.Message("changed",Device),reqId);
                        return;
                    }
                    Reply(new { kind="dialogClosed", message, preferences=EditorPreferences.Message(),
                        layerLabels=doc.LayerLabels() }, reqId);
                    return;
                case "diagnose":
                    Diagnose(reqId);
                    return;
                case "componentMenu":
                    Reply(new { kind="componentMenu", scripts=doc.ScriptCatalog().Menu }, reqId);
                    return;
                case "assetMenu":
                    Reply(new {kind="assetMenu",configs=AssetTemplates.Configs(doc.ProjectRoot).Select(c=>new {c.title,c.file,c.type})}, reqId);
                    return;
                case "save":
                    doc.Save(PathArg(), Bool("overwrite"));
                    if (doc.ProjectRoot.Length == 0)
                    {
                        tools.ResetReferences();
                        WatchLinkedAssets();
                        blueprintServer?.Dispose(); blueprintServer=null; blueprints.Stop();
                    }
                    Reply(new {kind="saved",path=doc.FilePath,canUndo=doc.CanUndo,canRedo=doc.CanRedo,dirty=doc.Dirty,
                        projectRoot=doc.ProjectRoot,projectFile=doc.ProjectFile,projectExplicit=doc.ExplicitProject}, reqId);
                    return;
                case "build":
                    if (building is { IsCompleted:false }) throw new InvalidOperationException("正在导出游戏。");
                    string folder=Path.GetFullPath(PathArg());
                    string? project=doc.ProjectRoot.Length > 0 ? doc.ProjectRoot : null;
                    bool scripts=doc.ExplicitProject;
                    var snapshot=doc.Scene.Clone();
                    var token=shutdown.Token;
                    var platform = data.TryGetProperty("platform",out var targetPlatformName)
                        ? targetPlatformName.GetString() ?? "Windows" : "Windows";
                    if (platform is not ("Windows" or "Web" or "Linux" or "Android" or "iOS"))
                        throw new InvalidDataException("未知构建目标。");
                    building=Task.Run(()=>BuildGame(snapshot,folder,project,scripts,reqId,token,platform), token);
                    return;
                case "restoreBackup":
                    doc.RestoreBackup(data.GetProperty("name").GetString() ?? "");
                    ResetEditViews();
                    editVisibility.Ids.Clear();
                    editVisibility.BeforeIsolate = null;
                    Bind(doc.Scene);
                    game = false;
                    camera.Match(mainCamera);
                    before2D = null;
                    framePending = true;
                    handlesDirty = true;
                    Reply(doc.Message("loaded",Device), reqId);
                    return;
                case "refreshDocument": Reply(doc.Message("changed",Device),reqId); return;
                case "undo": case "redo": doc.History(op == "redo"); break;
                case "inspectedLod":
                    if (session!=null) throw new InvalidOperationException("请停止运行后添加 LOD。");
                    doc.AddInspectedLod(data,camera);
                    Bind(doc.Scene);
                    if(doc.TryTakeIncrementalIds("addComponent",data) is {} lod)
                        Reply(doc.NodeUpdatedMessage(lod.Updated,message:"已添加距离 LOD，可在细节中调整或用 Ctrl+Z 撤销。",resetSelection:true),reqId);
                    else Reply(doc.Message("changed",Device),reqId);
                    return;
                case "paintTiles":
                    if (game || multi != null || width<=0 || height<=0 || hidden.Contains(doc.Object))
                        throw new InvalidOperationException("请在场景视口选择可见的瓦片地图。");
                    tileStart=null;
                    try { doc.PaintTiles(data,camera,(float)width/height); }
                    catch { Bind(doc.Scene); throw; }
                    Bind(doc.Scene);
                    Reply(doc.NodeUpdatedMessage([doc.Selected],message:"已完成瓦片绘制  ·  Ctrl+Z 撤销"),reqId);
                    return;
                default:
                    if (op is "import" or "modelPart" && session == null && QueueCommit(op,data,reqId)) return;
                    try { doc.Change(op, data, camera); }
                    catch { Bind(doc.Scene); throw; }
                    break;
            }
            Bind(doc.Scene);
            if (op == "create") FrameUi(true);
            else if (op == "property" && data.GetProperty("name").GetString() == "RenderMode") FrameUi(false);
            if (doc.TryTakeIncrementalIds(op, data) is { } incremental)
                Reply(doc.EditReply(incremental, op, Bool("layerUpdates"), Bool("stateUpdates"), Bool("flagUpdates")), reqId);
            else
                Reply(doc.Message("changed", Device, skySettings: op == "skySettings"), reqId);
        }

        public void Draw()
        {
            CompleteModelRead();
            CompleteLinkedRead();
            try { DrawFrame(); }
            catch (Exception) when (renderer.DeviceLost && deviceFailures < 2)
            {
                // The UI can lose its device at the same time. Start the existing
                // recovery snapshot before touching the pipe or recreating D3D.
                if (session == null && transforming == null && doc.NeedsBackup &&
                    savingBackup is not { IsCompleted: false } && EditorPreferences.Load().AutoBackup)
                    savingBackup = WriteBackup(true, CancellationToken.None);
                // Keep the running scene and scripts. Video textures, handles and
                // the HWND chain are owned by the old device and must be rebuilt.
                Reply(new { kind = "log", deviceReset = true, message = $"显卡已重置 (0x{renderer.DeviceRemovedReason:X8})，正在恢复视口。" });
                deviceFailures++;
                video?.Dispose();
                video = null;
                handles = null;
                chain?.Dispose();
                chain = null;
                renderer.Dispose();
                try { renderer = new Renderer(forceSoftware: deviceFailures > 1); }
                catch (SharpGen.Runtime.SharpGenException) when (deviceFailures == 1)
                {
                    // The driver can still be restarting when we recreate resources.
                    deviceFailures++;
                    renderer = new Renderer(forceSoftware: true);
                }
                if (renderer.IsSoftware)
                    Reply(new { kind = "log", deviceReset = true, message = "视口已切换至软件渲染 (WARP)。" });
                framePending = handlesDirty = dirty = retryPresent = true;
                history.Reset();
                sampleStart = lastStep = Clock;
                frames = 0;
            }
        }

        void DrawFrame()
        {
            if(scene!=null && blueprintServer!=null)
            {
                blueprintServer.Pump(scene);
                if(blueprintBanner!=blueprints.Banner) Mode();
            }
            if (session != null && (paused || width == 0 || height == 0)) animationWatch?.Pump(session);
            if (scene == null) return;
            PollScripts();
            if (width == 0 || height == 0)
            {
                // Finish priming a clip if the viewport disappeared before its first frame.
                video?.Tick(game:false,paused:true);
                return;
            }
            if (!Continuous && !dirty && !retryPresent && video?.NeedsTick != true)
            {
                // Companion panes have independent swap chains. A pane-only
                // zoom or pending geometry needs no additional main Present.
                if (auxDirty || auxPending)
                {
                    using var previewColor = session == null && multi == null ? colorPreview?.Show(doc.Object) : null;
                    RefreshEditViews(placement?.View ?? VisibleScene, time.Elapsed.TotalSeconds);
                }
                return;
            }
            if (chain == null)
            {
                chain = new(renderer, hwnd, width, height);
                handles = new(renderer);
                chain.DrawOverlay = handles.Draw;
            }
            chain.Navigating=flight.Moving;
            double now = time.Elapsed.TotalSeconds;
            flight.Frame(camera,now);
            var stepped= session != null && !paused ? session : null;
            lastStepBytes=null;
            if (session != null && !paused)
            {
                if (!game) handlesDirty = true;
                try { Step((float)Math.Clamp(now - lastStep, 0, .1)); }
                catch (Exception e) { Stop(); Reply(new { kind = "error", message = e.GetBaseException().Message }); }
                lastStep = now;
            }
            double simulated = profiling ? time.Elapsed.TotalSeconds : 0;
            if (session != null) animationTime = session.Elapsed;
            else if (live) animationTime = (float)now;
            using var colorScope = session == null && multi == null ? colorPreview?.Show(doc.Object) : null;
            // Navigation changes the editor camera only. Bind already resolved
            // scene cameras and lights, but scripts can switch them at any time.
            if (session != null || viewDirty) SelectView(session == null ? scene : VisibleScene);
            if (game) gameCamera.Match(mainCamera,width,height);
            var view = game ? gameCamera : camera;
            UpdatePlacement();
            var tileMap = !game && session == null && tileOwner == doc.Selected && multi == null && brush == null &&
                placement == null && !hidden.Contains(doc.Object) ? doc.Object.GetComponent<TilemapComponent>() : null;
            var selected = game || cleanView || tileMap != null || brush != null || placement != null ? null : play == null ? doc.Object : play.Find(play.Selected);
            var frame = new RenderFrame(width, height, view.View, view.Projection((float)width / height),
                view.Position, World.Sun(sun), sun.ActiveInHierarchy ? scene.SunIntensity : 0,
                animationTime, scene.Shadows && (game || !hideShadows), !game && wire, !game && grid && !cleanView,
                selected != null && !hidden.Contains(selected) ? selected : null)
                {
                    ViewMode = game ? SceneViewMode.Lit : sceneViewMode,
                    CameraOverride = game || session != null ? (mainCamera==fallbackCamera ? null : mainCamera) : EditorCameraOverride,
                    Selection = game || cleanView || session != null || brush != null ? null : placement?.Highlight ?? multi,
                    AssetRoot = doc.ProjectRoot, Pipeline = renderPipeline
                };
            var ui = new UiView(VisibleScene,width,height,frame.View,frame.Projection,!game);
            bool previewUi = (game || !hideUi) && (session == null ? hasRects : !game);
            var canvasScene = previewUi && !game ? VisibleScene : null;
            handles!.PivotOverride = !game && session == null && centerPivot && frame.Selected != null
                ? HandleCenter() : null;
            handles.BasisOverride = localAxes && frame.Selected != null
                ? Matrix4x4.CreateFromQuaternion(frame.Selected.WorldRotation) : Matrix4x4.Identity;
            string activeTool = session != null || hideHandles ? "pan" : tool;
            var handleFrame = hideUi && selected?.GetComponent<RectTransformComponent>() != null
                ? frame with { Selected = null } : frame;
            if (ShowOrientation) handles!.PrepareScene(handleFrame, activeTool, axis, ui, canvasScene, viewportDpi);
            else handles!.Prepare(handleFrame, activeTool, axis, ui, canvasScene);
            if (!game && session == null && brush == null)
                handles.CompositionGuides(width, height, viewportDpi, guideGrid, guideSafe, guideAspect);
            if (game && gameSafeArea)
                handles.CompositionGuides(width, height, viewportDpi, 0, true, 0);
            if (marquee is {} box && !game && session == null) handles.Marquee(box, width, height, viewportDpi);
            if (vertexSnap?.Marker is {} at && !game && session == null)
            {
                float r = 5 * viewportDpi;
                handles.Marquee(new((at.X+r)/width,(at.Y-r)/height,(at.X-r)/width,(at.Y+r)/height),width,height,viewportDpi);
            }
            var viewScene = placement?.View ?? VisibleScene;
            if (tileMap != null)
                handles.TileOverlay(frame,viewportDpi,doc.Object.World,tileMap,tileCursor,tileStart,tileTool);
            else if (brush != null && placement == null && (brush.Root == null || !hidden.Contains(brush.Root)))
            {
                viewScene = brush.View(VisibleScene);
                brush.DrawOverlay(handles,frame,viewportDpi);
            }
            else if (brush == null && ShowMarkers && placement == null) handles.Markers(VisibleScene, frame, viewportDpi);
            if (profiling && trackedAgent is var (index,owner))
            {
                if ((uint)index<(uint)scene.Objects.Count && scene.Objects[index]==owner &&
                    owner.ActiveInHierarchy && owner.Get<NavAgentComponent>() is {} agent)
                    handles.NavigationOverlay(frame,viewportDpi,owner.WorldPosition,agent);
                else trackedAgent=null;
            }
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
                audio?.Sync(view, paused || session.Paused);
                video ??= new GameVideo(session,doc.ProjectRoot,chain);
                video.Tick(game,paused);
            }
            renderer.EnableGpuProfiling = profiling;
            retryPresent = !chain.Present(viewScene, frame, game ? session : null, previewUi, particles, ui);
            if (retryPresent) { history.Reset(); return; }
            double auxStart=profiling ? Clock : 0;
            RefreshEditViews(viewScene, now);
            deviceFailures = 0;
            if (profiling)
            {
                double end=Clock;
                if (history.Add(now, simulated, end, renderer.FrameNumber, chain.PresentMilliseconds,
                    stepped?.LastStepTimes ?? default, renderer.RenderStats, lastStepBytes,(end-auxStart)*1000))
                    Reply(history.Report(renderer,session?.Scripts.EcsStats,session?.Scripts.BatchStats,audio?.CachedBytes??0,
                        $"{Device} · {(game ? "游戏" : "场景")} {width}×{height} / {renderer.InternalWidth}×{renderer.InternalHeight} · {frame.Pipeline?.Path} {frame.Pipeline?.PerformanceMode} {renderer.Samples}×"));
            }
            frames++;
            double elapsed = time.Elapsed.TotalSeconds - sampleStart;
            bool continuous = Continuous;
            bool fpsReady = !continuous || elapsed >= 1;
            // D3D draws handles locally. Right-button flight disables picking,
            // so defer hit-test data until stop, except for resize and FPS updates.
            bool sendStats = framePending || fpsReady || (handlesDirty && !flight.Moving);
            if (checkFlight)
                Reply(new { kind="flightFrame", x=camera.Position.X, y=camera.Position.Y, z=camera.Position.Z, mask=flight.Mask, time=now, sendStats });
            if (sendStats)
            {
                bool fpsSample = continuous && elapsed >= 1;
                Reply(new { kind = "stats", width, height, triangles = renderer.VisibleTriangleCount,
                    uiRect = brush == null && previewUi && !game && !cleanView && !hideHandles && session == null && multi == null ? doc.ProjectedRect(ui) : null,
                    handles = handles.Segments, draws = renderer.DrawCalls,
                    fps = fpsSample ? (int)Math.Round(frames / elapsed) : 0,
                    fpsSample });
                framePending = false;
                handlesDirty = false;
                if (fpsReady)
                {
                    frames = 0;
                    sampleStart = time.Elapsed.TotalSeconds;
                }
            }
            // A stationary camera also needs the completed background build and finer pages.
            dirty = renderer.HasPendingGeometry;
        }

        static void WaitBounded(TimeSpan timeout, params Task?[] tasks)
        {
            var pending = tasks.Where(t => t != null && !t.IsCompleted).Cast<Task>().ToArray();
            if (pending.Length == 0) return;
            try { Task.WhenAll(pending).Wait(timeout); }
            catch { }
        }

        public void Dispose()
        {
            tools.Dispose();
            blueprintServer?.Dispose();
            blueprints.Stop();
            referenceWarmup?.Cancel();
            referenceWarmup?.Dispose();
            animationWatch?.Dispose();
            linkedFiles?.Dispose();
            CancelLinkedRead();
            shutdown.Cancel();
            video?.Dispose();
            preview?.Dispose();
            workbooks?.Dispose();
            reload?.Dispose();
            WaitBounded(TimeSpan.FromSeconds(3), savingBackup, building);
            audio?.Dispose();
            session?.Dispose();
            scripts?.Dispose();
            CuiGuang.Debug.Sink = null;
            CloseAuxiliary();
            chain?.Dispose();
            renderer.Dispose();
            shutdown.Dispose();
        }
    }
}
