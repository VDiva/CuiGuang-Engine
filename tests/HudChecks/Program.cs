using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;
using CuiGuang.Rendering;
using Vortice.Direct3D11;
using Vortice.DXGI;

// Exercise the real swapchain on a hidden built-in window, using WARP only.
// Use a separate offscreen target for deterministic pixel assertions since a
// flip-discard backbuffer has undefined contents after Present.
[DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
static extern nint CreateWindowExW(uint ex, string cls, string name, uint style,
    int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
[DllImport("user32.dll")] static extern bool DestroyWindow(nint hwnd);

static void Check(bool ok, string reason)
{
    if (!ok) throw new Exception(reason);
    Console.WriteLine($"PASS  {reason}");
}

if (!OperatingSystem.IsWindows())
{
    Console.WriteLine("SKIP  HUD checks require Windows WARP");
    return;
}

AudioChecks.Run();
SdfFontChecks.Run();
TextLayoutChecks.Run();
const int W = 512, H = 256;
nint window = CreateWindowExW(0, "STATIC", "Warp HUD", 0x80000000, 0, 0, W, H, 0, 0, 0, 0);
Check(window != 0, "create hidden window");
try
{
    using var renderer = new Renderer(forceSoftware: true);
    using var output = new Renderer.WindowOutput(renderer, window, W, H);
    var scene = new Scene();
    var first = new GameObject("Pause");
    first.Add(new HudComponent { Kind = HudKind.Button, Click = GameAction.Pause,
        X = 0, Y = 0, Text = "Pause / {state}", FontSize = 34 });
    var second = new GameObject("Collect");
    second.Add(new HudComponent { Kind = HudKind.Button, Click = GameAction.AddScore,
        X = 0, Y = 0, Text = "Collect / 宝箱", FontSize = 34 });
    var bar = new GameObject("Progress");
    bar.Add(new HudComponent { Kind = HudKind.Progress, X = 0, Y = 50,
        Text = "得分 / {score} / {goal} / {time}", FontSize = 34, Color = "#FF4242" });
    bar.Add(new PickupComponent { Points = 2 });
    var winner = new GameObject("Win");
    winner.Add(new HudComponent { Kind = HudKind.Button, Click = GameAction.Restart,
        X = 50, Y = 50, OnlyOnWin = true, Text = "Restart", FontSize = 34 });
    scene.Objects.AddRange([first, second, bar, winner]);
    using var session = new PlaySession(scene);
    session.Start();
    int presses=0;
    var collect=second.Get<HudComponent>()!;
    collect.Clicked += () => presses++;
    var camera = new FlyCamera();
    var frame = new RenderFrame(W, H, camera.View, camera.Projection(2), camera.Position,
        Vector3.UnitY, 1, 0, false, false, false, null);

    // Keep D3D handles private in production. Only this check performs readback.
    const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
    var device = (ID3D11Device)typeof(Renderer).GetField("_device", flags)!.GetValue(renderer)!;
    var context = (ID3D11DeviceContext)typeof(Renderer).GetField("_context", flags)!.GetValue(renderer)!;
    var drawUi = typeof(Renderer.WindowOutput).GetMethod("DrawUi", flags)!
        .CreateDelegate<Action<ID3D11Texture2D,Scene,PlaySession>>(output);
    using var target = device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, W, H,
        mipLevels: 1, bindFlags: BindFlags.RenderTarget));
    using var stage = device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, W, H,
        mipLevels: 1, bindFlags: BindFlags.None, usage: ResourceUsage.Staging, cpuAccessFlags: CpuAccessFlags.Read));
    int Probe()
    {
        using var rtv = device.CreateRenderTargetView(target);
        context.ClearRenderTargetView(rtv, new(0, 0, 0, 1));
        drawUi(target,scene,session);
        context.CopyResource(stage, target);
        var map = context.Map(stage, 0, MapMode.Read);
        int glyphs = 0, background = 0, progress = 0;
        try
        {
            for (int y = 0; y < H; y++)
            for (int x = 16; x < 200; x++)
            {
                int red = Marshal.ReadByte(map.DataPointer, (int)(y * map.RowPitch + x * 4 + 2));
                if (red > 200 && y < 55) glyphs++;
                if (red > 0 && y < 55) background++;
                if (red > 200 && y >= 128) progress++;
            }
        }
        finally { context.Unmap(stage, 0); }
        Check(glyphs > 60 && background > 1000 && progress > 30,
            $"HUD readback glyphs={glyphs} background={background} score={progress}");
        return progress;
    }

    byte[] before = renderer.Render(scene, frame).ToArray();
    var particles = new SceneParticles();
    var emitter = new GameObject("Glow") { Position = new(0,0,.5f) };
    emitter.Add(new ParticlesComponent { Color="#00FF00", Size=24, Speed=0, Rate=10 });
    var other = new GameObject("Secondary");
    other.Add(new ParticlesComponent { Rate=20 });
    var effects = new Scene();
    effects.Objects.AddRange([emitter,other]);
    particles.Step(effects,.1f,emitter);
    particles.Step(effects,0);
    Check(particles.Items.Count==1 && particles.Items[0].Age==0,"single emitter preview and pause");
    var straight = frame with {View=Matrix4x4.Identity, Projection=Matrix4x4.Identity};
    output.Present(scene,straight,particles:particles);
    using (var rtv = device.CreateRenderTargetView(target)) context.ClearRenderTargetView(rtv,new(0,0,0,1));
    typeof(Renderer.WindowOutput).GetMethod("DrawParticles",flags)!.Invoke(output,[target,straight,particles]);
    context.CopyResource(stage,target);
    var colors=context.Map(stage,0,MapMode.Read);
    try
    {
        int center=(int)(H/2 * colors.RowPitch + W/2 * 4);
        Check(Marshal.ReadByte(colors.DataPointer,center+1)>240 && Marshal.ReadByte(colors.DataPointer,center+2)==0 &&
            Marshal.ReadByte(colors.DataPointer,center+1+4*14)==0,"GPU particle tint, position and radius");
    }
    finally { context.Unmap(stage,0); }
    particles.Step(effects,.1f);
    Check(particles.Items.Count==4,"play mode advances both emitters");
    for (int i=0;i<65;i++) particles.Burst(emitter.Position);
    Check(particles.Items.Count == 4 + 65 * 40, "bursts exceed the old 2400 particle limit");
    for (int i=0; i<350; i++) particles.Burst(emitter.Position);
    Check(particles.Items.Count == 16384, "particle limit");
    particles.Burst(emitter.Position);
    Check(particles.Items.Count == 16384, "bursts cannot exceed the shared particle budget");
    output.Present(scene,straight,particles:particles);
    particles.Reset();
    Check(particles.Items.Count==0,"clear particle preview");

    void ProbeTrails()
    {
        // Wind moves a single burst from x=-.5 to x=.5 in half a second.
        // Ribbon adds a second particle at x=-.5 and connects to its predecessor.
        var graph=new FxGraph();
        void AddLine(FxStyle style,string color,float y)
        {
            var layer=graph.Add(style.ToString(),style);
            layer.Emit=new FxEmitter { Shape=FxShape.Point, X=-.5f, Y=y, Z=.5f, Speed=0,
                Rate=style==FxStyle.Ribbon?2:0, Burst=1, Lifetime=2 };
            layer.Move.Gravity=layer.Move.Drag=layer.Move.Curl=0;
            layer.Move.Wind=8;
            layer.Life.Start=layer.Life.End=color;
            layer.Life.Size=[1,1,1,1,1]; layer.Life.Opacity=[1,1,1,1,1];
            layer.Draw.Scale=2; layer.Draw.Tail=.5f;
        }
        AddLine(FxStyle.Streak,"#00FF00",.5f);
        AddLine(FxStyle.Ribbon,"#FF0000",-.5f);
        var source=new GameObject("Trails");
        source.Add(new ParticlesComponent{Graph=graph});
        var trails=new SceneParticles();
        void Sample()
        {
            trails.Reset();
            trails.Step(effects,.5f,source);
        }
        Sample();
        var render=typeof(Renderer.WindowOutput).GetMethod("DrawParticles",flags)!;
        void DrawLines(float slope=0,float offset=0)
        {
            var projection=Matrix4x4.Identity;
            projection.M13=slope;
            projection.M43=offset;
            using var rtv=device.CreateRenderTargetView(target);
            context.ClearRenderTargetView(rtv,new(0,0,0,1));
            render.Invoke(output,[target,straight with {Projection=projection},trails]);
            context.CopyResource(stage,target);
        }
        DrawLines();
        Check(PixelAt(256,64)==0x00ff00 && PixelAt(256,192)==0xff0000 && PixelAt(384,128)==0,
            "streak and ribbon span their endpoints without connecting different emitters");
        Check(PixelAt(256,67)==0x00ff00 && PixelAt(256,68)==0 && PixelAt(256,187)==0,
            "projected trail width is eight pixels on a non-square viewport");
        DrawLines(1,-.5f);
        Check(PixelAt(192,64)==0 && PixelAt(320,64)==0x00ff00 &&
            PixelAt(192,192)==0 && PixelAt(320,192)==0xff0000,
            "near clipping preserves the visible part on either end of a trail");
        DrawLines(1,.5f);
        Check(PixelAt(192,64)==0x00ff00 && PixelAt(320,64)==0,"far clipping trims the opposite end");
        DrawLines(0,-1);
        Check(PixelAt(256,64)==0 && PixelAt(256,192)==0,"fully clipped segments stay invisible");
        graph.Layers[0].Draw.Tail=0;
        Sample(); DrawLines();
        Check(PixelAt(384,64)==0x00ff00 && PixelAt(256,64)==0,"zero-length streak has a finite round cap");
        graph.Layers[0].Draw.Tail=.5f;
        Sample();
        var foreground=new Scene();
        var obstacle=SceneObjectFactory.Create(foreground,"cube");
        obstacle.Position=new(0,.5f,.5f);
        obstacle.Scale=new(1,.5f,.05f);
        output.Present(foreground,straight,particles:trails);
        DrawLines(1);
        Check(PixelAt(208,64)==0x00ff00 && PixelAt(304,64)==0,
            "depth varies along a single segment crossing a foreground surface");
    }
    ProbeTrails();
    int overlay = 0;
    output.DrawOverlay = _ => overlay++;
    output.Present(scene, frame, session);
    Check(overlay == 1, "optional overlay");
    int initial = Probe();
    Check(!output.ClickHud(session, 261, 137) && !session.RestartRequested, "hide win button");
    Check(output.ClickHud(session, 8, 8) && session.Score == 1 && !session.Paused, "topmost button");
    session.Step(.1f);
    Check(Probe() > initial + 100, "progress bar fills");
    Check(output.ClickHud(session, 8, 8) && session.Score == 2, "second click");
    Check(presses==2,"onClick through real HUD hit testing");
    output.Present(scene, frame, session);
    Check(output.ClickHud(session, 261, 137) && session.RestartRequested, "show win button");
    second.Enabled = false;
    output.Present(scene, frame, session);
    Check(output.ClickHud(session, 8, 8) && session.Paused, "visibility after disabling");
    output.Present(scene, frame with { Width = 621, Height = 310 }, session);
    Check(output.ClickHud(session, 319, 162), "resize and click");
    var canvas = new GameObject("Window");
    canvas.Add(new RectTransformComponent());
    var layout = canvas.Add(new CanvasComponent { SortingOrder = 50 });
    var button = new GameObject("Anchored");
    button.Add(new RectTransformComponent { AnchorMin=Vector2.One,AnchorMax=Vector2.One,
        Pivot=Vector2.One,SizeDelta=new(100,40),AnchoredPosition=new(-10,-10) });
    button.Add(new HudComponent { Kind=HudKind.Button,Click=GameAction.AddScore, Text="Anchor" });
    scene.Objects.AddRange([canvas,button]);
    Check(scene.Reparent(button,canvas,false),"canvas parent");
    output.Present(scene,frame,session);
    Check(output.ClickHud(session,W-100,15),"canvas anchor click");
    output.Present(scene,frame with {Width=720,Height=360},session);
    Check(!output.ClickHud(session,W-100,15) && output.ClickHud(session,620,15),"canvas anchor follows window resize");
    Check(output.ClickHud(session,709,49) && !output.ClickHud(session,710,49) &&
        !output.ClickHud(session,709,50), "anchored hit box uses exact right and bottom edges");
    button.Get<RectTransformComponent>()!.SizeDelta = new(192,72);
    output.Present(scene,frame with {Width=720,Height=360},session);
    Check(output.ClickHud(session,519,81) && !output.ClickHud(session,517,81), "button size independent of caption");
    layout.Enabled = false;
    output.Present(scene,frame with {Width=720,Height=360},session);
    Check(!output.ClickHud(session,620,15),"disabled canvas receives no clicks");
    scene.Objects.Remove(button);
    scene.Objects.Remove(canvas);
    output.Present(scene, frame);
    Check(!output.ClickHud(session, 8, 8), "clear buttons after play");
    Check(before.SequenceEqual(renderer.Render(scene, frame)), "unchanged scene output");

    var picture=new GameObject("Picture");
    picture.Add(new RectTransformComponent { SizeDelta=new(100,50) });
    // A single, opaque green pixel in 24-bit BMP format.
    byte[] bitmap=new byte[58];
    bitmap[0]=66;bitmap[1]=77;bitmap[2]=58;bitmap[10]=54;bitmap[14]=40;
    bitmap[18]=1;bitmap[22]=1;bitmap[26]=1;bitmap[28]=24;bitmap[55]=255;
    var pictureHud=picture.Add(new HudComponent {Text="",Color="#FFFFFF",Widget=new UiWidget {Kind=UiKind.RawImage,Picture=bitmap}});
    scene.Objects.Add(picture);
    output.Present(scene,frame,session);
    drawUi(target,scene,session);
    context.CopyResource(stage,target);
    var read=context.Map(stage,0,MapMode.Read);
    try
    {
        int pixel=Marshal.ReadInt32(read.DataPointer,(int)(H/2*read.RowPitch+W/2*4));
        Check((pixel&0xffffff)==0x00ff00,"RawImage BGRA pixels in WARP HUD");
    }
    finally {context.Unmap(stage,0);}
    int WidgetPixel(UiWidget widget)
    {
        pictureHud.Widget=widget;
        using var rtv=device.CreateRenderTargetView(target);
        context.ClearRenderTargetView(rtv,new(0,0,0,1));
        drawUi(target,scene,session);
        context.CopyResource(stage,target);
        return PixelAt(W/2,H/2);
    }
    var greenWidget=pictureHud.Widget!;
    var toggleWidget=new UiWidget {Kind=UiKind.Toggle};
    int togglePixel=WidgetPixel(toggleWidget);
    Check(togglePixel!=0x00ff00 && WidgetPixel(greenWidget)==0x00ff00 &&
        WidgetPixel(toggleWidget)==togglePixel, "reuse same HUD for image / text / same image / text");
    pictureHud.Widget=greenWidget;
    scene.Objects.Remove(picture);

    int PixelAt(int x,int y)
    {
        var pixels = context.Map(stage,0,MapMode.Read);
        try { return Marshal.ReadInt32(pixels.DataPointer,(int)(y*pixels.RowPitch+x*4)) & 0xffffff; }
        finally { context.Unmap(stage,0); }
    }

    var cinema = new Scene();
    var screen = new GameObject("Movie");
    var video = screen.Add(new VideoPlayerComponent { X=25, Y=25, WidthPercent=50, HeightPercent=50 });
    cinema.Objects.Add(screen);
    using (var viewing = new PlaySession(cinema))
    {
        void Upload(int height)
        {
            // Red and blue rows with zero alpha, padded to a pitch of twelve bytes.
            int[] rows = [0xff0000,0xff0000,0x00ff00, 0x0000ff,0x0000ff,0x00ff00];
            var buffer = Marshal.AllocHGlobal(rows.Length*4);
            try
            {
                Marshal.Copy(rows,0,buffer,rows.Length);
                output.UpdateVideo(video,buffer,2,height,12);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        void MovieFrame()
        {
            output.Present(cinema,frame,viewing);
            using var rtv = device.CreateRenderTargetView(target);
            context.ClearRenderTargetView(rtv,new(0,0,0,1));
            drawUi(target,cinema,viewing);
            context.CopyResource(stage,target);
        }
        Upload(2);
        MovieFrame();
        Check(PixelAt(256,80)==0xff0000 && PixelAt(256,176)==0x0000ff &&
            PixelAt(191,80)==0 && PixelAt(320,80)==0 && PixelAt(256,63)==0,
            "RV32 pitch, opaque alpha and centered uniform video in percentage bounds");
        viewing.Paused=true;
        cinema.Objects.Add(picture);
        MovieFrame();
        Check(PixelAt(256,128)==0x00ff00 && PixelAt(256,80)==0xff0000,"HUD above paused video");
        video.Enabled=false;
        MovieFrame();
        Check(PixelAt(256,80)==0,"disabled video component");
        video.Enabled=true;
        screen.Enabled=false;
        MovieFrame();
        Check(PixelAt(256,80)==0,"inactive video object");
        screen.Enabled=true;
        Upload(1);
        MovieFrame();
        Check(PixelAt(150,80)==0xff0000,"replace video texture on resolution change");
        output.ClearVideo(video);
        MovieFrame();
        Check(PixelAt(256,80)==0,"clear video on stop");
        Upload(2);
        output.Present(scene,frame);
        MovieFrame();
        Check(PixelAt(256,80)==0,"release stale video when changing scenes");
    }

    var preview = new Scene();
    preview.Objects.Add(first);
    var panel = SceneObjectFactory.Create(preview, "panel");
    var control = SceneObjectFactory.Create(preview, "button", panel);
    var handles = new Renderer.ViewHandles(renderer);
    var editFrame = frame with { Selected=control };
    handles.Prepare(editFrame,"move",-1);
    output.DrawOverlay = handles.Draw;
    output.Present(preview, editFrame, previewUi:true);
    Check(handles.Segments.Count == 0 && output.PickUi(preview,W/2,H/2) == control &&
        output.PickUi(preview,0,0) == panel && !output.ClickHud(session,W/2,H/2),
        "editor UI preview picks frontmost control without gameplay or 3D handles");
    control.Get<RectTransformComponent>()!.AnchoredPosition = new(100,60);
    handles.Prepare(editFrame,"move",-1);
    output.Present(preview, editFrame, previewUi:true);
    Check(output.PickUi(preview,W/2,H/2) == panel && output.PickUi(preview,W/2+100,H/2-60) == control,
        "editor UI pick follows anchored movement");
    panel.Enabled = false;
    output.Present(preview, editFrame, previewUi:true);
    Check(output.PickUi(preview,1,1) == null, "editor preview excludes inactive controls and legacy HUD");
    output.DrawOverlay = null;
    output.Present(preview, frame);
    Check(output.PickUi(preview,W/2,H/2) == null, "leaving UI mode clears preview targets");

    // Sample the actual composited preview before flip-discard. A tilted 4x2 plane
    // at z=0 has a tall near (left) edge and a short far (right) edge.
    var planes = new Scene();
    var eye = new GameObject("Camera") { Source = World.Camera, Position = new(0,0,5) };
    planes.Objects.Add(eye);
    var lens = new FlyCamera();
    lens.Match(eye);
    var shot = frame with { CameraPosition=lens.Position, View=lens.View, Projection=lens.Projection(2) };
    var board = SceneObjectFactory.Create(planes,"canvas");
    var mode = board.Get<CanvasComponent>()!;
    UiLayout.SetRenderMode(board,mode,CuiGuang.Core.RenderMode.WorldSpace);
    board.Get<RectTransformComponent>()!.SizeDelta = new(400,200);
    board.Scale = new(.01f);
    board.Rotation = new(0,60,0);
    var tint = SceneObjectFactory.Create(planes,"panel",board);
    tint.Get<HudComponent>()!.Color = "#00FF00";
    output.DrawOverlay = image => context.CopyResource(stage,image);
    bool GreenAt(int x,int y) => PixelAt(x,y) == 0x00ff00;
    output.Present(planes,shot,previewUi:true);
    Check(GreenAt(206,66) && !GreenAt(281,66) && output.PickUi(planes,206,66) == tint &&
        output.PickUi(planes,281,66) == null, "tilted canvas renders and picks the projected quad");
    int RedPixels()
    {
        int red = 0;
        var pixels = context.Map(stage,0,MapMode.Read);
        try
        {
            for (int y=100;y<156;y++)
            for (int x=228;x<284;x++)
                if ((Marshal.ReadInt32(pixels.DataPointer,(int)(y*pixels.RowPitch+x*4)) & 0xffffff) == 0xff0000) red++;
        }
        finally { context.Unmap(stage,0); }
        return red;
    }
    var projected = SceneObjectFactory.Create(planes,"tmpText",board);
    projected.Get<RectTransformComponent>()!.SizeDelta = new(90,100);
    var caption = projected.Get<HudComponent>()!;
    caption.Text = "<b><color=#ff0000>H</color></b>";
    caption.FontSize = 70;
    output.Present(planes,shot,previewUi:true);
    Check(RedPixels() > 20,"tilted world canvas projects rich text glyphs");
    board.Position = new(0,0,8);
    output.Present(planes,shot,previewUi:true);
    Check(!GreenAt(256,128) && output.PickUi(planes,256,128) == null, "world canvas clips behind the eye");
    board.Position = Vector3.Zero;
    board.Rotation = Vector3.Zero;
    var blocker = SceneObjectFactory.Create(planes,"cube");
    blocker.Position = new(0,0,2);
    output.Present(planes,shot,previewUi:true);
    Check(!GreenAt(256,128) && GreenAt(336,128) && output.PickUi(planes,256,128) == null &&
        output.PickUi(planes,336,128) == tint, "opaque geometry occludes world canvas pixels and pointer hits");
    Check(RedPixels() == 0,"world text obeys the foreground depth buffer");
    foreach (var level in new[] { RenderPerformance.Quality, RenderPerformance.Performance })
    {
        var scaled = new RenderPipelineAsset(RenderPipelinePreset.HDRP) { RenderScale=.75f, PerformanceMode=level };
        output.Present(planes,shot with { Pipeline=scaled },previewUi:true);
        Check(!GreenAt(256,128) && GreenAt(336,128) && RedPixels()==0 &&
            output.PickUi(planes,256,128)==null && output.PickUi(planes,336,128)==tint,
            $"75% {level} depth clips native-resolution UI and text at the correct output pixels");
        blocker.Enabled=false;
        output.Present(planes,shot with { Pipeline=scaled },previewUi:true);
        Check(RedPixels()>20 && GreenAt(336,128), $"75% {level} world text reappears without occluder");
        blocker.Enabled=true;
    }
    planes.Objects.Remove(projected);
    mode.RenderMode = CuiGuang.Core.RenderMode.ScreenSpaceCamera;
    mode.CameraId = ScriptLibrary.Reference(eye)[3..];
    mode.PlaneDistance = 6;
    output.Present(planes,shot,previewUi:true);
    Check(!GreenAt(256,128) && GreenAt(5,5) && output.PickUi(planes,256,128) == null,
        "camera canvas fills the frustum behind foreground geometry");
    mode.PlaneDistance = 1;
    output.Present(planes,shot,previewUi:true);
    Check(GreenAt(256,128) && output.PickUi(planes,256,128) == tint,
        "camera plane distance moves UI ahead of geometry");
    mode.RenderMode = CuiGuang.Core.RenderMode.ScreenSpaceOverlay;
    output.Present(planes,shot,previewUi:true);
    Check(GreenAt(256,128) && GreenAt(5,5), "overlay ignores geometry and world transform in game view");
    blocker.Enabled = false;
    var editor = new UiView(planes,W,H,shot.View,shot.Projection,true);
    output.Present(planes,shot,previewUi:true,uiView:editor);
    Check(!GreenAt(128,64) && GreenAt(384,64) && !GreenAt(384,192) &&
        output.PickUi(planes,128,64) == null && output.PickUi(planes,384,64) == tint,
        "the same overlay occupies an XY plane viewed by the scene camera");
    var distant = SceneObjectFactory.Create(planes,"canvas");
    var back = distant.Get<CanvasComponent>()!;
    UiLayout.SetRenderMode(distant,back,CuiGuang.Core.RenderMode.WorldSpace);
    distant.Position = new(0,0,-1);
    var red = SceneObjectFactory.Create(planes,"panel",distant);
    red.Get<HudComponent>()!.Color = "#FF0000";
    back.SortingOrder = 10;
    output.Present(planes,shot,previewUi:true);
    Check(GreenAt(256,128) && output.PickUi(planes,256,128) == tint,
        "overlay renders above world canvases regardless of world sorting order");
    mode.RenderMode = CuiGuang.Core.RenderMode.WorldSpace;
    output.Present(planes,shot,previewUi:true);
    Check(!GreenAt(256,128) && output.PickUi(planes,256,128) == red, "explicit world sorting order");
    back.SortingOrder = 0;
    output.Present(planes,shot,previewUi:true);
    Check(GreenAt(256,128) && output.PickUi(planes,256,128) == tint, "world canvases sort back to front");
    distant.Enabled = false;
    output.DrawOverlay = null;
    board.Rotation = new(0,60,0);
    var range = SceneObjectFactory.Create(planes,"slider",board);
    range.Get<RectTransformComponent>()!.SizeDelta = new(400,30);
    using (var play = new PlaySession(planes))
    {
        play.Start();
        output.Present(planes,shot,play);
        // 75% across the plane is +100 local units from its center.
        var point = Vector4.Transform(new Vector4(100,0,0,1),board.World * shot.View * shot.Projection);
        Check(output.ClickHud(play,(1+point.X/point.W)*W/2,H/2) &&
            Math.Abs(range.Get<HudComponent>()!.Widget!.Value-.75f) < .001f,
            "perspective-correct pointer coordinates drive slider values");
    }

    void ProbeScrollViews()
    {
        var list = new Scene();
        static void Center(GameObject node,int width,int height)
        {
            var rect = node.Get<RectTransformComponent>()!;
            rect.AnchorMin = rect.AnchorMax = new(.5f);
            rect.AnchoredPosition = Vector2.Zero;
            rect.SizeDelta = new(width,height);
        }
        var outer = SceneObjectFactory.Create(list,"scrollView");
        var inner = SceneObjectFactory.Create(list,"scrollView",outer);
        foreach (var node in new[] { outer,inner })
            node.Components.OfType<UiControllerComponent>().Single(c=>c.Kind==UiControllerKind.ScrollView)
                .ContentSize = Vector2.Zero;
        Center(outer,100,160);
        Center(inner,240,56);
        var image = SceneObjectFactory.Create(list,"image",inner);
        Center(image,320,160);
        image.Get<HudComponent>()!.Color = "#00FF00";
        output.DrawOverlay = target => context.CopyResource(stage,target);
        output.Present(list,frame,previewUi:true);
        Check(GreenAt(256,128) && !GreenAt(324,128) && !GreenAt(256,168) &&
            output.PickUi(list,256,128)==image && output.PickUi(list,324,128)!=image &&
            output.PickUi(list,256,168)!=image, "nested scroll viewports intersect image pixels and preview picks");

        var root = outer.Parent!;
        UiLayout.SetRenderMode(root,root.Get<CanvasComponent>()!,CuiGuang.Core.RenderMode.WorldSpace);
        root.Rotation = new(0,60,0);
        root.Scale = new(.01f);
        Center(outer,300,160);
        Center(inner,380,110);
        output.Present(list,shot,previewUi:true);
        bool Sample(int x,int y)
        {
            var p = Vector4.Transform(new Vector4(x,y,0,1),root.World * shot.View * shot.Projection);
            return GreenAt((int)((1+p.X/p.W)*W/2),(int)((1-p.Y/p.W)*H/2));
        }
        Check(Sample(-120,48) && !Sample(120,64), "tilted scroll clipping follows the projected edge");
        output.DrawOverlay = null;
        UiLayout.SetRenderMode(root,root.Get<CanvasComponent>()!,CuiGuang.Core.RenderMode.ScreenSpaceOverlay);
        Center(outer,100,160);
        Center(inner,240,56);
        var text = SceneObjectFactory.Create(list,"tmpText",inner);
        Center(text,320,80);
        text.Get<HudComponent>()!.Text = "<color=#ff0000>HHHHHHHHHHH</color>";
        using var play = new PlaySession(list);
        play.Start();
        output.Present(list,frame,play);
        using var rtv = device.CreateRenderTargetView(target);
        context.ClearRenderTargetView(rtv,new(0,0,0,1));
        drawUi(target,list,play);
        context.CopyResource(stage,target);
        var pixels = context.Map(stage,0,MapMode.Read);
        int inside = 0, outside = 0;
        try
        {
            for (int y=0;y<H;y++)
            for (int x=0;x<W;x++)
            {
                if ((Marshal.ReadInt32(pixels.DataPointer,(int)(y*pixels.RowPitch+x*4)) & 0xffffff) != 0xff0000) continue;
                if (x>=206 && x<306 && y>=100 && y<156) inside++;
                else outside++;
            }
        }
        finally { context.Unmap(stage,0); }
        Check(inside > 20 && outside == 0,"scroll view clips SDF glyphs in play mode");
        var row = SceneObjectFactory.Create(list,"button",inner);
        Center(row,320,160);
        output.Present(list,frame,play);
        Check(!output.ClickHud(play,324,128) && !output.ClickHud(play,256,168) &&
            output.ClickHud(play,256,128), "scroll view clips button hits in play mode");
        row.Enabled = image.Enabled = text.Enabled = false;
        int selection = -1;
        using var virtualRows = new UiVirtualList(play,inner,
            Enumerable.Range(0,5000).Select(i => $"Item {i}").ToArray(),28,i => selection=i);
        virtualRows.ScrollTo(123);
        output.Present(list,frame,play);
        CuiGuang.Input.Sample([],new(256,114));
        Check(virtualRows.RowCount == 3 && !output.ClickHud(play,324,114) &&
            output.ClickHud(play,256,114),"virtual list nested clip and pointer");
        play.Step(1f/60);
        Check(selection == 123,"virtual button resolves the visible data index");
        Check(output.ClickHud(play,256,114),"press before virtual jump");
        virtualRows.ScrollTo(4400);
        output.Present(list,frame,play);
        play.Step(1f/60);
        Check(selection == 123,"scrolling cannot redirect an outstanding button press");
        CuiGuang.Input.Sample([]);
    }
    ProbeScrollViews();

    // Draw identical text over transparent black on both backends. Include
    // alpha in the comparison so a straight-vs-premultiplied error cannot hide.
    using (var fonts = new SdfFontCache())
    {
        var textScene = new Scene();
        var node = SceneObjectFactory.Create(textScene,"text");
        node.Get<RectTransformComponent>()!.SizeDelta = new(W,H);
        var spec = node.Get<HudComponent>()!;
        spec.Typography = new UiTextStyle
        {
            FontFamily="Arial", Alignment=UiTextAlignment.Center, Gradient=true, GradientColor="#2474FF",
            OutlineWidth=2, OutlineColor="#E7266E", Shadow=true, ShadowSoftness=2, GlowColor="#AAFF851C", GlowWidth=3
        };
        spec.Text = "<b>Hello</b>, 淬光\n<i>AV & <u>To</u> <color=lime>UI!</color></i>";
        spec.FontSize = 42;
        spec.Color = "#AAFFB4AA";
        using var play = new PlaySession(textScene);
        play.Start();
        output.Present(textScene,frame,play);
        using var rtv = device.CreateRenderTargetView(target);
        context.ClearRenderTargetView(rtv,new(0,0,0,0));
        drawUi(target,textScene,play);
        context.CopyResource(stage,target);
        var key = new UiTextKey(spec.Text,spec.TextStyle(),spec.Color,spec.FontSize,W,H);
        var cpu = UiTextBitmap.Render(new UiTextLayout(fonts,key),W,H);
        var pixels = context.Map(stage,0,MapMode.Read);
        int ink = 0, mismatches = 0;
        try
        {
            for (int y=0;y<H;y++)
            for (int x=0;x<W*4;x++)
            {
                int actual = Marshal.ReadByte(pixels.DataPointer,(int)(y*pixels.RowPitch+x));
                int expected = cpu[y*W*4+x];
                if (actual > 0 || expected > 0) ink++;
                if (Math.Abs(actual-expected) > 5) mismatches++;
            }
        }
        finally { context.Unmap(stage,0); }
        Check(ink > 10000 && mismatches < ink/1000,
            $"SDF atlas and CPU text agree across BGRA channels ({mismatches} mismatches / {ink})");

        // Exceed both the 512-item constant buffer and a single atlas. Repeat
        // the draw to catch stale atlas coordinates retained in the cached layout.
        spec.Text = new string(Enumerable.Range(0x4e00,900).Select(n=>(char)n).ToArray());
        spec.FontSize = 9;
        spec.Color = "#FFFFFF";
        spec.Typography = UiTextStyle.Default;
        byte[] Page()
        {
            context.ClearRenderTargetView(rtv,new(0,0,0,0));
            drawUi(target,textScene,play);
            context.CopyResource(stage,target);
            var readback = context.Map(stage,0,MapMode.Read);
            try
            {
                var data = new byte[W*H*4];
                for (int y=0;y<H;y++)
                    Marshal.Copy(readback.DataPointer+(int)(y*readback.RowPitch),data,y*W*4,W*4);
                return data;
            }
            finally { context.Unmap(stage,0); }
        }
        var page = Page();
        var again = Page();
        // Repacking changes the texture coordinates and can round bilinear samples by one level.
        int delta = page.Zip(again,(a,b)=>Math.Abs(a-b)).Max();
        Check(page.Skip(W*H*2).Any(b=>b > 0) && delta <= 2,
            $"Chinese atlas recycling and repeated multi-batch draws (max difference {delta}/255)");
    }

    void ProbeWindows()
    {
        var temp = Directory.CreateTempSubdirectory("CuiGuang-HudWindows-");
        try
        {
            var project = ProjectDatabase.Create(temp.FullName);
            new HudAsset([new HudComponent { Kind=HudKind.Button, X=0, Y=0, Text="Window" }])
                .Save(Path.Combine(project.AssetRoot,"Window.cgui"));
            project.Refresh();
            var world = new Scene();
            var background = SceneObjectFactory.Create(world,"button");
            background.Parent!.Get<CanvasComponent>()!.SortingLayerId = int.MaxValue;
            background.Get<RectTransformComponent>()!.SizeDelta = new(W,H);
            background.Get<HudComponent>()!.Click = GameAction.AddScore;
            using var play = new PlaySession(world);
            play.Start(projectRoot:project.Root);
            T Open<T>() where T : UiActor, new()
            {
                var task = UiManager.OpenUi<T>();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (!task.IsCompleted)
                {
                    if (clock.Elapsed.TotalSeconds > 10) throw new TimeoutException(typeof(T).Name);
                    play.Step(.01f);
                    Thread.Sleep(1);
                }
                return task.GetAwaiter().GetResult() ?? throw new Exception("Failed to open " + typeof(T).Name);
            }
            UiActor? clicked = null;
            void Bind(UiActor actor, string color)
            {
                var hud = actor.gameObject.Get<HudComponent>()!;
                hud.Color = color;
                hud.Clicked += () => clicked = actor;
            }
            bool OnTop(UiActor expected, int color)
            {
                output.Present(world,frame,play);
                drawUi(target,world,play);
                context.CopyResource(stage,target);
                clicked = null;
                // The left edge of a legacy HUD button is an opaque three-pixel strip.
                return PixelAt(1,8) == color && output.ClickHud(play,8,8) && clicked == expected;
            }
            var red = Open<RedWindow>();
            Bind(red,"#FF0000");
            var popup = Open<ModalWindow>();
            Bind(popup,"#0000FF");
            var green = Open<GreenWindow>();
            Bind(green,"#00FF00");
            Check(OnTop(popup,0x0000ff),"popup draws and receives clicks above a newer normal window");
            Check(!output.ClickHud(play,W/2,H/2) && play.Score == 0,"modal blocks clicks outside its bounds");
            UiManager.HideUi<ModalWindow>();
            Check(OnTop(green,0x00ff00),"hiding popup reveals the last normal window");
            Check(output.ClickHud(play,W/2,H/2) && play.Score == 1,"closing modal restores background input");
            Check(Open<RedWindow>() == red && OnTop(red,0xff0000),"reopening a cached window raises its draw and hit order");
            UiManager.RemoveAllUi();
            output.Present(world,frame,play);
            Check(output.ClickHud(play,8,8) && play.Score == 2,"removing windows restores the scene canvas");
        }
        finally { temp.Delete(true); }
    }
    ProbeWindows();

    if (args is ["--orbit", var game])
    {
        using var mount = CuiGuang.Runtime.GameFiles.Mount(game);
        var exported = SceneFile.Load(Path.Combine(game, "Game.cgs"));
        using var library = new ScriptLibrary(CuiGuang.Runtime.GameFiles.ReadAllBytes(Path.Combine(game, "Scripts.dll")));
        using var play = new PlaySession(exported);
        play.Start(library, game);
        play.Step(1f/60);
        var star = exported.Objects.Single(o => o.Name == "伴星");
        var toggle = exported.Objects.Single(o => o.Name == "伴星开关");
        Check(star.ActiveInHierarchy && toggle.Parent?.Get<CanvasComponent>() != null, "exported hierarchy");
        var component = toggle.Get<HudComponent>()!;
        var view = frame with {Width=960, Height=540};
        output.Present(exported, view, play);
        Check(output.ClickHud(play, 85, 102) && !star.ActiveInHierarchy, "exported onClick hides star");
        component.Interactable = false;
        output.Present(exported, view, play);
        output.ClickHud(play, 85, 102);
        Check(!star.ActiveInHierarchy, "disabled exported button leaves star hidden");
        component.Interactable = true;
        output.Present(exported, frame, play);
        Check(output.ClickHud(play, 85, 102) && star.ActiveInHierarchy, "exported onClick restores star after resize");
        play.Step(1f/60);
        if(exported.Objects.Any(x=>x.Name=="关卡传送门"))
        {
            foreach(string targetName in new[]{"Twilight","OrbitTrial"})
            {
                var previous=exported.Objects.Single(x=>x.Name=="关卡传送门");
                output.Present(exported,view,play);
                Check(output.ClickHud(play,80,150),"exported scene button "+targetName);
                var timeout=System.Diagnostics.Stopwatch.StartNew();
                while(SceneManager.GetActiveScene().name!=targetName &&
                    timeout.Elapsed.TotalSeconds<12)
                {
                    play.Step(.002f);
                    Thread.Sleep(2);
                }
                play.Step(1f/60);
                Check(SceneManager.GetActiveScene().name==targetName &&
                    !exported.Objects.Contains(previous) && exported.Objects.Count(x=>x.Name=="关卡传送门")==1,
                    "exported async transition "+targetName);
                output.Present(exported,view,play);
                Check(output.ClickHud(play,85,102) && !exported.Objects.Single(x=>x.Name=="伴星").Enabled,
                    "button still works after scene change "+targetName);
            }
        }
    }
}
finally { DestroyWindow(window); }

[UiMode(UiLayer.Normal,"Assets/Window.cgui",Modal=false)]
sealed class RedWindow : UiActor { }

[UiMode(UiLayer.Normal,"Assets/Window.cgui",Modal=false)]
sealed class GreenWindow : UiActor { }

[UiMode(UiLayer.Popup,"Assets/Window.cgui",Modal=true)]
sealed class ModalWindow : UiActor { }
