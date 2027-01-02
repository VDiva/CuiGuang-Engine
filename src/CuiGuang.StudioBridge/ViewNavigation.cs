using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    sealed partial class Viewport
    {
        sealed record EditorView(CameraMark Lens, Vector3? Pivot, GameObject? BackgroundCamera);
        EditorView? lastPerspective;
        (EditorView View, EditorView? Perspective)? beforeCameraView;
        GameObject? backgroundCamera;
        GameObject? shotPreview;
        float shotTime=-1;

        void PreviewShot(float seconds)
        {
            if(scene==null || game || session!=null || before2D!=null || brush!=null)
                throw new InvalidOperationException("请切回三维编辑视口。");
            var sample=ShotTrack.Evaluate(scene,seconds,shotTime);
            if(shotTime<0 || sample.HardCut)renderer.ResetShotHistory();
            beforeCameraView??=(CaptureEditorView(),lastPerspective);
            shotTime=seconds;
            backgroundCamera=shotPreview=sample.Camera;
            camera.Match(sample.Camera);
            CameraChanged();
            dirty=auxDirty=framePending=handlesDirty=true;
        }

        bool CanRestoreCamera => beforeCameraView != null;
        float EditorFov => camera.FieldOfView / GameObject.Rad;

        GameObject? EditorCameraOverride
        {
            get
            {
                if (scene == null || game || session != null || before2D != null || brush != null) return null;
                if (backgroundCamera != null && backgroundCamera!=shotPreview && (!scene.Objects.Contains(backgroundCamera) || !World.IsCamera(backgroundCamera)))
                    backgroundCamera = null;
                return backgroundCamera;
            }
        }

        void ResetViewNavigation()
        {
            shotPreview=null;shotTime=-1;
            lastPerspective = null;
            beforeCameraView = null;
            backgroundCamera = null;
        }

        EditorView CaptureEditorView() => new(CameraMark.From(camera), pivot, EditorCameraOverride);

        void RestoreEditorView(EditorView view)
        {
            camera = view.Lens.Camera();
            backgroundCamera = view.BackgroundCamera;
            CameraChanged();
            pivot = view.Pivot;
        }

        void SetEditorProjection(bool orthographic)
        {
            if (camera.Orthographic == orthographic) return;
            // The toolbar, O key and orientation cube share one saved perspective.
            if (orthographic) lastPerspective = CaptureEditorView();
            else if (lastPerspective is { } saved)
            {
                RestoreEditorView(saved);
                lastPerspective = null;
                return;
            }
            OrientView(Vector3.Zero);
        }

        void NavigateView(JsonElement data)
        {
            if (scene == null || game || session != null || before2D != null || brush != null) return;
            var action = data.GetProperty("action").GetString();
            switch (action)
            {
                case "perspective":
                    SetEditorProjection(false);
                    break;

                case "fov":
                    float degrees = data.GetProperty("value").GetSingle();
                    if (!float.IsFinite(degrees)) throw new InvalidDataException("视场角无效。");
                    camera.FieldOfView = Math.Clamp(degrees, 5f, 150f) * GameObject.Rad;
                    if (camera.Orthographic && lastPerspective is { } saved)
                        lastPerspective = saved with { Lens = saved.Lens with { Fov = camera.FieldOfView } };
                    break;

                case "camera":
                    int id = data.GetProperty("id").GetInt32();
                    if ((uint)id >= scene.Objects.Count || !World.IsCamera(scene.Objects[id]))
                        throw new InvalidOperationException("该摄像机已不可用。");
                    // Switching between several cameras should still return to the original editor view.
                    var current = CaptureEditorView();
                    beforeCameraView ??= (current, lastPerspective);
                    if (!camera.Orthographic) lastPerspective = current;
                    backgroundCamera = scene.Objects[id];
                    camera.Match(backgroundCamera);
                    CameraChanged();
                    break;

                case "backToView":
                    if (beforeCameraView is not { } restore) return;
                    shotPreview=null;shotTime=-1;
                    RestoreEditorView(restore.View);
                    backgroundCamera = null;
                    lastPerspective = restore.Perspective;
                    beforeCameraView = null;
                    break;

                default:
                    var side = action switch
                    {
                        "top" => Vector3.UnitY,
                        "bottom" => -Vector3.UnitY,
                        "front" => Vector3.UnitZ,
                        "back" => -Vector3.UnitZ,
                        "left" => -Vector3.UnitX,
                        "right" => Vector3.UnitX,
                        _ => throw new InvalidDataException("未知的视角操作。")
                    };
                    SetEditorProjection(true);
                    OrientView(side);
                    break;
            }
            dirty = auxDirty = framePending = handlesDirty = true;
        }
    }
}
