using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    sealed partial class Viewport
    {
        SceneViewMode sceneViewMode;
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
                _ => SceneViewMode.Lit
            };
            wire = mode == "Wire";
            bool Flag(string key) => options.TryGetProperty(key, out var flag) && flag.GetBoolean();
            cleanView = Flag("clean");
            hideIcons = Flag("hide_icons");
            hideOrientation = Flag("hide_orientation");
            hideHandles = Flag("hide_handles");
            hideShadows = Flag("hide_shadows");
            hideUi = Flag("hide_ui");
            guideGrid = options.GetProperty("guide").GetInt32();
            guideSafe = Flag("safe");
            guideAspect = options.GetProperty("aspect").GetSingle();
            dirty = auxDirty = framePending = handlesDirty = true;
        }
    }
}
