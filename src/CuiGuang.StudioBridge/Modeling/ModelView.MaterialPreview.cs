using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelView
{
    // Shared by the viewport and the material editor, including when the
    // viewport is in simple mode and has not created a renderer.
    Vector3 UpdateStudioLights()
    {
        // A lower key leaves the eyes and the lower fringe visible under hats.
        bool toon = Pipeline.Preset == RenderPipelinePreset.Toon;
        var sun = Vector3.Normalize(toon ? -.76f*right + .44f*up + .80f*eye :
            -.54f*right + .82f*up + .68f*eye);
        rim.Position = 4*right + 3*up - 2*eye;
        fill.Position = 3*right - up + 7*eye;
        // Keep the painted palette neutral under the built-in studio lights.
        lighting.Exposure = Exposure - (toon ? .05f : .28f);
        lighting.Panorama = Sky.LightingMap;
        lighting.SkyBrightness = Sky.BuiltIn ? 4.5f : 1;
        lighting.Temperature = Sky.BuiltIn ? (toon ? .04f : .55f) : 0;
        return sun;
    }

    internal (Scene Scene, GameObject Target) MaterialPreview(int slot)
    {
        if (doc == null) throw new InvalidOperationException("请先打开模型。");
        if (meshDirty || !EngineActive)
        {
            engineMesh.Update(doc, vertices, smoothMesh);
            NormalizeModel();
        }
        if (pendingMaterials != null) engineMesh.RefreshMaterials(pendingMaterials);
        UpdateStudioLights();
        return engineMesh.PreviewSlot(scene, slot);
    }
}

internal sealed partial class ModelEngineMesh
{
    internal (Scene Scene, GameObject Target) PreviewSlot(Scene scene, int slot)
    {
        int index = batches.FindIndex(batch => batch.Slot == slot);
        if (index < 0) throw new InvalidOperationException("当前材质槽没有可见的面，请先分配材质或取消隐藏。");
        var snapshot = scene.Clone();
        var target = snapshot.Objects[scene.Objects.IndexOf(Actor)];
        // The single-slot graph writes to batch zero. Swap both the geometry
        // and its surface on the snapshot so all other assignments stay intact.
        if (index != 0)
        {
            var meshes = target.Meshes;
            var slots = target.MaterialSlots;
            (meshes[0], meshes[index]) = (meshes[index], meshes[0]);
            (slots[0], slots[index]) = (slots[index], slots[0]);
        }
        return (snapshot, target);
    }
}
