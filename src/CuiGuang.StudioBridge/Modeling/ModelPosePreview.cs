using CuiGuang.Editor;
using CuiGuang.Rendering;
using CuiGuang.Core;
using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

// Owned by the single-threaded inspector worker. Neither the viewport renderer
// nor live scene objects are touched while scrubbing a source animation.
internal sealed class ModelPosePreview(Renderer? initialRenderer = null) : IDisposable
{
    public const int Width = 320, Height = 180;
    Renderer? renderer = initialRenderer;
    bool forceSoftware = Environment.GetCommandLineArgs().Contains("--warp") || EditorPreferences.Load().SoftwareModelPreview;
    StateActor? actor;
    GameObject? imported;
    Scene? still;
    Vector3 center;
    float radius;
    internal sealed record View(int yaw, int pitch, int zoom, int light);
    (string? Root, string Source, long Generation) current;

    internal sealed record Sample(int draws, int faces, int gpuSkin, double ms, bool software, int? recoveredFrom);
    internal Sample? Stats { get; private set; }

    internal static StateActor Load(SharpGLTF.Schema2.ModelRoot model, int clip)
    {
        if ((uint)clip >= model.LogicalAnimations.Count)
            throw new InvalidDataException("找不到所选动画片段。");

        // The engine importer takes a path. Feed it only the self-contained
        // GLB produced after resolving and checking the source's dependencies.
        var temp = Directory.CreateTempSubdirectory("CuiGuang-Pose-");
        try
        {
            var path = Path.Combine(temp.FullName, "preview.glb");
            using (var stream = File.Create(path)) model.WriteGLB(stream);
            return StateActor.Load(path, clip);
        }
        finally { temp.Delete(true); }
    }

    // The BGRA buffer is borrowed until the next Render call.
    public byte[] Render(string? root, string source, long generation, int clip, float normalized, View? view = null)
    {
        if (!float.IsFinite(normalized)) throw new InvalidDataException("动画播放位置无效。");
        if (current != (root, source, generation))
        {
            still = null;
            actor = null;
            imported = null;
            current = (root, source, generation);
        }
        imported ??= ModelImports.Load(root,source,out _);
        float yaw = .42f + MathF.PI * ((view?.yaw ?? 0) % 360) / 180;
        float pitch = .13f + MathF.PI * Math.Clamp(view?.pitch ?? 0, -92, 75) / 180;
        float zoom = 1.15f * MathF.Pow(1.1f, -Math.Clamp(view?.zoom ?? 0, -12, 12));
        Scene scene;
        RenderFrame frame;
        if (clip < 0)
        {
            if (still == null)
            {
                var obj = imported;
                var setup = new Scene();
                var camera = new GameObject("预览相机");
                camera.Add(new CameraComponent { ClearColor = new(.22f, .24f, .26f, 1), SolidBackground = true });
                camera.Add(new EnvironmentComponent { FogDensity = 0, Bloom = 0, Vignette = .4f, Ambient = 1.2f });
                setup.Objects.Add(camera);
                setup.Objects.Add(obj);
                (center, radius) = setup.BoundsOf(obj);
                if (!float.IsFinite(radius) || radius <= 0 || !float.IsFinite(center.Length()))
                    throw new InvalidDataException("模型边界无效。");
                still = setup;
            }
            var dir = new Vector3(MathF.Sin(yaw)*MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(yaw)*MathF.Cos(pitch));
            var eye = center + dir * (radius * zoom * 3.4f);
            scene = still;
            frame = new(Width,Height,Matrix4x4.CreateLookAt(eye, center, Vector3.UnitY),
                Matrix4x4.CreatePerspectiveFieldOfView(.58f,(float)Width/Height,radius*.005f,radius*40),
                eye,default,1.15f,0,false,false,false,null);
        }
        else
        {
            actor ??= new StateActor(imported, clip);
            if ((uint)clip >= actor.Animator.Clips.Length)
                throw new InvalidDataException("找不到所选动画片段。");
            actor.Yaw = yaw; actor.Pitch = pitch; actor.Zoom = zoom;
            actor.Seek(clip, Math.Clamp(normalized, 0, 1));
            frame = actor.Frame(Width, Height);
            scene = actor.Scene;
        }
        var light = (view?.light ?? 0) switch
        {
            1 => new Vector3(1,.38f,.35f), 2 => new Vector3(0,.42f,-1), _ => new Vector3(-.43f,.85f,.6f)
        };
        frame = frame with { SunDirection = Vector3.Normalize(light) };
        int? recoveredFrom = null;
        while (true)
        {
            var device = renderer ??= new Renderer(forceSoftware);
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                var pixels = device.Render(scene, frame);
                Stats = new(device.DrawCalls, device.VisibleTriangleCount, device.GpuSkinnedMeshCount,
                    System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, device.IsSoftware, recoveredFrom);
                return pixels;
            }
            catch (SharpGen.Runtime.SharpGenException) when (device.DeviceLost)
            {
                // Retry this exact pose once and keep subsequent frames on WARP.
                renderer = null;
                device.Dispose();
                forceSoftware = true;
                if (recoveredFrom != null) throw;
                recoveredFrom = device.DeviceRemovedReason;
            }
        }
    }

    public void Dispose()
    {
        imported = null;
        actor = null;
        still = null;
        renderer?.Dispose();
        renderer = null;
    }
}
