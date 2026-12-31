using System.Collections.Concurrent;
using System.IO;
using System.Numerics;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.Rendering;

namespace CuiGuang.Editor;

// Only the imported meshes, materials and GLB are shared with the editor. In
// particular, do not clone scripts or send preview markers to a play session.
sealed class StateActor
{
    public readonly GameObject Actor;
    public readonly AnimatorComponent Animator;
    public readonly Scene Scene = new();
    public readonly List<AnimationLayer> OriginalLayers;
    public float Yaw = .42f, Pitch = .13f, Zoom = 1;
    readonly Vector3 target, extent;

    public static StateActor Load(string path, int first)
    {
        if (!Path.GetExtension(path).Equals(".cganim", StringComparison.OrdinalIgnoreCase))
            return new StateActor(ModelLoader.Load(path), first);
        var actor = new GameObject(Path.GetFileNameWithoutExtension(path));
        SceneAssetApplication.ApplyMotion(new ProjectAsset("preview", path, false, 0, 0), actor);
        return new StateActor(actor, first);
    }

    public StateActor(GameObject model, int first)
    {
        if (model.Get<AnimatorComponent>() is not { Data.Length: > 0 } original || model.Meshes.Count == 0)
            throw new InvalidDataException("模型没有可预览的动画。");
        Actor = new GameObject(model.Name) { Source = "model", Tint = model.Tint };
        Actor.Meshes.AddRange(model.Meshes);
        foreach (var (index, slot) in model.MaterialSlots) Actor.MaterialSlots[index] = slot.Clone();
        OriginalLayers = original.Layers.Select(layer => layer.Clone()).ToList();
        Animator = Actor.Add(new AnimatorComponent { Data = original.Data, FadeSeconds = 0, PreviewOnly = true,
            RootMotionBone = original.RootMotionBone });
        Animator.Start(Actor);
        Animator.Clip = (uint)first < Animator.Clips.Length ? first : 0;
        Animator.Update(Actor, 0);
        if (Animator.State < 0 || Animator.Length <= 0 || !float.IsFinite(Animator.Length))
            throw new InvalidDataException("动画与模型网格不匹配，无法采样。");
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        Actor.IncludeGeometry(ref min, ref max);
        float size = (max - min).Length();
        if (!float.IsFinite(size) || size < 1e-6f) throw new InvalidDataException("动画模型尺寸无效。");
        float scale = 2 / size;
        extent = (max - min) * (.5f * scale);
        target = new Vector3(0, extent.Y, 0);
        Actor.Scale = new Vector3(scale);
        Actor.Position = target - (max + min) * (.5f * scale);
        var camera = new GameObject("预览相机");
        camera.Add(new CameraComponent { ClearColor = new(.22f, .24f, .26f, 1), SolidBackground = true });
        camera.Add(new EnvironmentComponent { FogDensity = 0, Bloom = 0, Vignette = .4f, Ambient = 1.2f });
        Scene.Objects.Add(camera);
        Scene.Objects.Add(Actor);
    }

    public void Seek(int clip, float normalized, float fade = 0)
    {
        // Sampling the rightmost tick should show the final pose, even in loop mode.
        Animator.Loop = false;
        Animator.Seek(clip, normalized, fade);
        Animator.Update(Actor, 0);
    }

    public bool Advance(float seconds, float speed, bool loop)
    {
        if (!loop && !Animator.Blending && Animator.Layers.Count == 0 && !Animator.PlayingMontage &&
            (speed < 0 ? Animator.NormalizedTime <= 0 : Animator.NormalizedTime >= 1))
            return false;
        Animator.Speed = speed;
        Animator.Loop = loop;
        Animator.Update(Actor, seconds);
        return Animator.PlayingMontage || loop || (speed < 0 ? Animator.NormalizedTime > 0 : Animator.NormalizedTime < 1);
    }

    public RenderFrame Frame(int width, int height)
    {
        float aspect = (float)width / height;
        float sin = MathF.Sin(Yaw), cos = MathF.Cos(Yaw);
        var dir = new Vector3(sin * MathF.Cos(Pitch), MathF.Sin(Pitch), cos * MathF.Cos(Pitch));
        float across = extent.X * MathF.Abs(cos) + extent.Z * MathF.Abs(sin);
        float half = Math.Max(.3f, Math.Max(extent.Y, across / aspect));
        float distance = (half * 4.25f + .25f) * Zoom;
        var eye = target + dir * distance;
        return new RenderFrame(width, height, Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY),
            Matrix4x4.CreatePerspectiveFieldOfView(.58f, aspect, .01f, 120), eye,
            Vector3.Normalize(new(-.43f, .85f, .6f)), 1.15f, 0, false, false, true, null);
    }
}

// The UI owns the sampled pose. One immutable snapshot is in flight at a time.
// Slow drivers coalesce scrub/resize events instead of queuing old poses.
sealed class StateRenderer : IDisposable
{
    readonly BlockingCollection<RenderFrame> queue = new(1);
    readonly RenderSnapshot snapshot = new();
    readonly Dispatcher dispatcher;
    readonly Action<RenderFrame, byte[]?, Exception?> present;
    bool busy, disposed;

    public StateRenderer(Dispatcher dispatcher, Action<RenderFrame, byte[]?, Exception?> present)
    {
        this.dispatcher = dispatcher;
        this.present = present;
        new Thread(Run) { IsBackground = true, Name = "Animation preview" }.Start();
    }

    public bool Submit(Scene scene, RenderFrame frame)
    {
        if (busy || disposed) return false;
        snapshot.Capture(scene);
        busy = true;
        queue.Add(frame);
        return true;
    }

    void Run()
    {
        Renderer? renderer = null;
        try
        {
            foreach (var frame in queue.GetConsumingEnumerable())
            {
                if (queue.IsAddingCompleted) break;
                byte[]? pixels = null;
                Exception? error = null;
                try
                {
                    renderer ??= new Renderer(Environment.GetCommandLineArgs().Contains("--warp"));
                    pixels = renderer.Render(snapshot.Scene, frame);
                }
                catch (Exception ex) { error = ex; }
                // The buffer belongs to the renderer until the next Submit.
                dispatcher.BeginInvoke(() =>
                {
                    if (disposed) return;
                    busy = false;
                    present(frame, pixels, error);
                });
            }
        }
        finally
        {
            renderer?.Dispose();
            queue.Dispose();
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        queue.CompleteAdding();
    }
}
