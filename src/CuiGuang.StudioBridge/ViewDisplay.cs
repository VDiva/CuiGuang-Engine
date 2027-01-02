using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    sealed partial class Viewport
    {
        SceneViewMode sceneViewMode;
        RenderPerformance? previewPerformance;
        float previewScale = 1;
        RenderPipelineAsset? previewBase, previewPipeline;

        RenderPipelineAsset? ViewPipeline()
        {
            var project = session?.Settings.RenderPipeline ?? doc.Settings?.RenderPipeline;
            if (game || session!=null || previewPerformance is not { } level) return project;
            var settings = project ?? renderer.Pipeline.Asset;
            if (previewBase != settings || previewPipeline?.PerformanceMode != level || previewPipeline.RenderScale != previewScale)
            {
                previewBase = settings;
                // A fixed scene preview can be below the game's minimum dynamic scale.
                previewPipeline = settings with { PerformanceMode=level, RenderScale=previewScale, DynamicResolution=null };
            }
            return previewPipeline;
        }
        bool cleanView, hideIcons, hideOrientation, hideHandles, hideShadows, hideUi;
        int guideGrid;
        bool guideSafe;
        float guideAspect;

        bool ShowMarkers => !game && session == null && before2D == null && !cleanView && !hideIcons;
        bool ShowOrientation => !game && session == null && before2D == null && !cleanView && !hideOrientation;

        // The editor owns these flags. They must never change the saved scene or the game camera.
        void SetViewDisplay(JsonElement options)
        {
            var mode = options.GetProperty("mode").GetString();
            sceneViewMode = mode switch
            {
                "Unlit" => SceneViewMode.Unlit,
                "WorldNormal" => SceneViewMode.WorldNormal,
                "Roughness" => SceneViewMode.Roughness,
                "Metallic" => SceneViewMode.Metallic,
                "MaterialOcclusion" => SceneViewMode.MaterialOcclusion,
                "Emissive" => SceneViewMode.Emissive,
                "ShadowCascades" => SceneViewMode.ShadowCascades,
                "ProbeInfluence" => SceneViewMode.ProbeInfluence,
                "LightOverlap" => SceneViewMode.LightOverlap,
                "TransparentLayers" => SceneViewMode.TransparentLayers,
                "ReflectionHits" => SceneViewMode.ReflectionHits,
                "MotionVectors" => SceneViewMode.MotionVectors,
                "TemporalHistory" => SceneViewMode.TemporalHistory,
                "ReactiveMask" => SceneViewMode.ReactiveMask,
                _ => SceneViewMode.Lit
            };
            wire = mode == "Wire";
            bool Flag(string key) => options.TryGetProperty(key, out var flag) && flag.GetBoolean();
            cleanView = Flag("clean");
            hideIcons = Flag("hide_icons");
            hideOrientation = Flag("hide_orientation");
            hideHandles = Flag("hide_handles");
            hideShadows = Flag("hide_shadows");
            int choice = options.TryGetProperty("performance",out var setting) && setting.TryGetInt32(out int level) ? level : 0;
            previewPerformance = choice switch
            {
                1 => RenderPerformance.Quality,
                2 => RenderPerformance.Balanced,
                3 or 4 => RenderPerformance.Performance,
                5 => RenderPerformance.High60,
                _ => null
            };
            previewScale = choice==4 ? .75f : 1f;
            hideUi = Flag("hide_ui");
            guideGrid = options.GetProperty("guide").GetInt32();
            guideSafe = Flag("safe");
            guideAspect = options.GetProperty("aspect").GetSingle();
            dirty = auxDirty = framePending = handlesDirty = true;
        }
    }
}
