using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using CuiGuang.Core;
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
    var collect=UnityEngine.GameObject.Wrap(second).GetComponent<UnityEngine.UI.Button>()!;
    collect.onClick.AddListener(()=>presses++);
    var camera = new FlyCamera();
    var frame = new RenderFrame(W, H, camera.View, camera.Projection(2), camera.Position,
        Vector3.UnitY, 1, 0, false, false, false, null);

    // Keep D3D handles private in production. Only this check performs readback.
    const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
    var device = (ID3D11Device)typeof(Renderer).GetField("_device", flags)!.GetValue(renderer)!;
    var context = (ID3D11DeviceContext)typeof(Renderer).GetField("_context", flags)!.GetValue(renderer)!;
    var draw = typeof(Renderer.WindowOutput).GetMethod("DrawHud", flags)!;
    using var target = device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, W, H,
        mipLevels: 1, bindFlags: BindFlags.RenderTarget));
    using var stage = device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, W, H,
        mipLevels: 1, bindFlags: BindFlags.None, usage: ResourceUsage.Staging, cpuAccessFlags: CpuAccessFlags.Read));
    int Probe()
    {
        using var rtv = device.CreateRenderTargetView(target);
        context.ClearRenderTargetView(rtv, new(0, 0, 0, 1));
        draw.Invoke(output, [target, session]);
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
    Check(particles.Items.Count==2400,"particle limit");
    output.Present(scene,straight,particles:particles);
    particles.Reset();
    Check(particles.Items.Count==0,"clear particle preview");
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
    picture.Add(new HudComponent {Text="",Color="#FFFFFF",Widget=new UiWidget {Kind=UiKind.RawImage,Picture=bitmap}});
    scene.Objects.Add(picture);
    output.Present(scene,frame,session);
    draw.Invoke(output,[target,session]);
    context.CopyResource(stage,target);
    var read=context.Map(stage,0,MapMode.Read);
    try
    {
        int pixel=Marshal.ReadInt32(read.DataPointer,(int)(H/2*read.RowPitch+W/2*4));
        Check((pixel&0xffffff)==0x00ff00,"RawImage BGRA pixels in WARP HUD");
    }
    finally {context.Unmap(stage,0);}
    scene.Objects.Remove(picture);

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

    if (args is ["--orbit", var game])
    {
        var exported = SceneFile.Load(Path.Combine(game, "Game.cgs"));
        using var library = new ScriptLibrary(File.ReadAllBytes(Path.Combine(game, "Scripts.dll")));
        using var play = new PlaySession(exported);
        play.Start(library, game);
        play.Step(1f/60);
        var star = exported.Objects.Single(o => o.Name == "伴星");
        var toggle = exported.Objects.Single(o => o.Name == "伴星开关");
        Check(star.ActiveInHierarchy && toggle.Parent?.Get<CanvasComponent>() != null, "exported hierarchy");
        var component = UnityEngine.GameObject.Wrap(toggle).GetComponent<UnityEngine.UI.Button>()!;
        var view = frame with {Width=960, Height=540};
        output.Present(exported, view, play);
        Check(output.ClickHud(play, 85, 102) && !star.ActiveInHierarchy, "exported onClick hides star");
        component.interactable = false;
        output.Present(exported, view, play);
        output.ClickHud(play, 85, 102);
        Check(!star.ActiveInHierarchy, "disabled exported button leaves star hidden");
        component.interactable = true;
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
                while(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name!=targetName &&
                    timeout.Elapsed.TotalSeconds<12)
                {
                    play.Step(.002f);
                    Thread.Sleep(2);
                }
                play.Step(1f/60);
                Check(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name==targetName &&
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
