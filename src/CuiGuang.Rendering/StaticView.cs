using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // The draw, shadow and bounds lists already belong to the last view.
    // Retain just the numeric inputs that cannot be recovered from them.
    // Do not retain a scene, an additional set of owners or a rendered image.
    readonly record struct StaticStyle(Vector4 Tint, float Roughness, float Metal, bool CastShadows, ulong Revision);
    StaticStyle[] staticStyles = [];
    int staticViewCount, staticCandidateCount;
    Matrix4x4 staticView, staticProjection, staticNear, staticFar;
    uint staticPasses;
    bool staticReflectors, staticViewReused;
    float staticSelection;
    ShadowCascade? staticFarCascade;

    bool CanReplayStaticView() => _instancing && !_trackRigidMotion && !MaterialHeatmap &&
        _maskFormat != ToonMaskFormat && _activeWorld.Entities.Length is >= 128 and <= 65536;

    // Only untextured, one-mesh, opaque surfaces with no extra passes.
    // RenderWorld.Sync still inspects public lists and resolves the current
    // hierarchy each frame. Never rely exclusively on a scene revision.
    bool CheckStaticItems(RenderFrame input, bool record)
    {
        var entities = _activeWorld.Entities;
        for (int i = 0; i < entities.Length; i++)
        {
            ref readonly var entity = ref entities[i];
            ref readonly var item = ref _items[i];
            var obj = entity.Owner;
            if (!ReferenceEquals(obj, item.Owner) || !entity.DrawMesh || entity.Count != 0 ||
                (input.CullingMask & (1 << obj.Layer)) == 0 || obj.Meshes.Count != 1 ||
                obj.Meshes[0] != item.Mesh.Source || obj.MaterialSlots.Count != 0 || obj == StreamedModel ||
                obj.Components.Count > 1 || (obj.Components.Count == 1 &&
                    obj.Components[0] is not MeshRendererComponent { Enabled: true, ReceiveShadows: true, LightingChannels: 1 }))
                return false;
            // Sync resolves world revisions, including parent changes. Compare
            // the recorded owner version instead of loading two full matrices.
            var style = new StaticStyle(obj.Tint, obj.Roughness, obj.Metallic, entity.CastShadows, obj.WorldRevision);
            if (record)
            {
                if (item.Model != SurfaceModel.Standard || item.Slot != null || item.Graphic != null ||
                    item.Clusters != null || item.Mesh.Source.Skin != null ||
                    item.Mesh.Source.Pose != null || item.Mesh.Source.BaseColorBgra != null ||
                    item.Mesh.Revision != 0 || !(obj.Tint.W >= 1)) return false;
                staticStyles[i] = style;
            }
            else
            {
                bool selected = input.Selection == null && obj.Parent == null
                    ? obj == input.Selected : IsSelected(obj);
                if (item.Selected != selected) return false;
                if (style != staticStyles[i])
                {
                    // Only a transform changed. A later mismatch abandons the
                    // entire list and CollectScene rebuilds every slot.
                    if (transformUpdates == 0 || style != (staticStyles[i] with { Revision = style.Revision })) return false;
                    ref readonly var transform = ref _activeWorld.Transform(i);
                    if (!transform.Invertible) return false;
                    if (movedCount < movedSlots.Length) movedSlots[movedCount] = i;
                    movedCount++;
                    _bounds[i].World = transform.World;
                    _items[i] = item with { Normal = transform.Normal };
                    staticStyles[i] = style;
                }
                // Resource retirement must see the same usage as a fresh queue.
                item.Mesh.LastUsed = _frameNumber;
                if ((_masks[i] & 7) != 0) item.Mesh.LastConventionalUse = _frameNumber;
            }
        }
        return true;
    }

    void RememberStaticView(RenderFrame input, uint passes, bool reflectors, in FrameData frame)
    {
        if (!CanReplayStaticView() || _itemCount != _activeWorld.Entities.Length || _transparent.Count != 0 ||
            _opaqueOrder.Count < 128) return;
        if (staticStyles.Length < _itemCount) Array.Resize(ref staticStyles, _itemCount);
        if (!CheckStaticItems(input, true)) return;
        staticView = input.View;
        staticProjection = frame.ViewProjection;
        staticNear = frame.LightViewProjection;
        staticFar = frame.FarLightViewProjection;
        staticFarCascade = _far;
        staticPasses = passes;
        staticReflectors = reflectors;
        staticSelection = frame.SceneFlags.Z;
        staticCandidateCount = shadowCandidates;
        staticViewCount = _itemCount;
    }

    bool ReuseStaticItems(RenderFrame input, uint passes, bool reflectors, ref FrameData frame)
    {
        int count = staticViewCount;
        staticViewCount = 0;
        staticViewReused = false;
        movedCount = 0;
        if (count == 0 || transformUpdates >= count / 2 || count != _activeWorld.Entities.Length ||
            passes != staticPasses || reflectors != staticReflectors || _far != staticFarCascade ||
            staticView != input.View || staticProjection != frame.ViewProjection ||
            staticNear != frame.LightViewProjection || staticFar != frame.FarLightViewProjection ||
            !CanReplayStaticView() || !CheckStaticItems(input, false)) return false;
        staticViewCount = count;
        if (transformUpdates == 0)
        {
            frame.SceneFlags.Z = staticSelection;
            shadowCandidates = staticCandidateCount;
            staticViewReused = opaqueSortReused = true;
        }
        return true;
    }
}
