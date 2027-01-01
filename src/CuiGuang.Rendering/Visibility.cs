using System.Numerics;
using System.Runtime.InteropServices;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // Matches visibility.rs. No managed references or per-mesh P/Invoke calls.
    [StructLayout(LayoutKind.Sequential)]
    private struct BoundsInput
    {
        public Matrix4x4 World;
        public Vector3 Center, Extents, Lod;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Views
    {
        public Frustum Camera, Near, Far;
        public Vector3 Eye;
    }

    private readonly record struct Item(GameObject Owner, int Index, GpuMesh Mesh, bool Selected, Matrix4x4 Normal,
        MaterialSlot? Slot, SurfaceModel Model, Graphic2DComponent? Graphic, float Swell,
        ClusterData? Clusters, float PixelError, GameObject? SpriteOwner);
    private Item[] _items = [];
    private BoundsInput[] _bounds = [];
    private BoundsInput[] _lastBounds = [];
    private Matrix4x4 _lastCullingCamera, _lastNear, _lastFar;
    private Vector3 _lastEye;
    private int _validBounds;
    private byte[] _masks = [];
    private int _itemCount;

    [DllImport(NativeEngine.Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "cg_visibility")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    private static extern unsafe void Cull(Views* views, BoundsInput* items, BoundsInput* cache, byte* output,
        nuint count, nuint valid);

    private unsafe void Classify(in FrameData frame, Vector3 eye)
    {
        var views = new Views
        {
            Camera = new(frame.ViewProjection), Near = new(frame.LightViewProjection),
            Far = new(frame.FarLightViewProjection), Eye = eye
        };
        if (NativeEngine.Enabled)
        {
            if (sizeof(BoundsInput) != 104 || sizeof(Views) != 300) throw new InvalidOperationException("Visibility ABI mismatch");
            bool unchanged = frame.ViewProjection == _lastCullingCamera && frame.LightViewProjection == _lastNear
                && frame.FarLightViewProjection == _lastFar && eye == _lastEye;
            fixed (BoundsInput* input = _bounds)
            fixed (BoundsInput* cache = _lastBounds)
            fixed (byte* output = _masks)
                Cull(&views, input, cache, output, (nuint)_itemCount, unchanged ? (nuint)_validBounds : 0);
            _lastCullingCamera = frame.ViewProjection;
            _lastNear = frame.LightViewProjection;
            _lastFar = frame.FarLightViewProjection;
            _lastEye = eye;
            _validBounds = _itemCount;
            return;
        }
        for (int i = 0; i < _itemCount; i++)
        {
            ref readonly var b = ref _bounds[i];
            int level = (b.Flags & 8) == 0 ? 0 :
                DetailLevel(b.Lod, Vector3.Distance(views.Eye, Vector3.Transform(b.Center, b.World)));
            if (level < 0) { _masks[i] = 128; continue; }
            int mask = level << 3;
            if (views.Camera.Intersects(b.Center, b.Extents, b.World)) mask |= 1;
            if ((b.Flags & 2) != 0 && views.Near.Intersects(b.Center, b.Extents, b.World)) mask |= 2;
            if ((b.Flags & 4) != 0 && views.Far.Intersects(b.Center, b.Extents, b.World)) mask |= 4;
            _masks[i] = (byte)mask;
        }
    }

    private void QueueMesh(GameObject owner, int index, GpuMesh mesh, bool selected, in Matrix4x4 world,
        in Matrix4x4 normal, LodGroupComponent? lod, uint flags, MaterialSlot? slot, SurfaceModel model,
        Graphic2DComponent? graphic = null, float swell = 0, ClusterData? clusters = null, GameObject? spriteOwner = null)
    {
        if (_itemCount == _items.Length)
        {
            int size = Math.Max(64, _itemCount * 2);
            Array.Resize(ref _items, size);
            Array.Resize(ref _bounds, size);
            if (NativeEngine.Enabled) Array.Resize(ref _lastBounds, size);
            Array.Resize(ref _masks, size);
        }
        _items[_itemCount] = new(owner, index, mesh, selected, normal, slot, model, graphic, swell,
            clusters, lod?.PixelError ?? 0, spriteOwner);
        _bounds[_itemCount++] = new BoundsInput
        {
            World = world, Center = mesh.Center, Extents = mesh.Extents,
            Lod = lod == null ? default : new(lod.MediumDistance, lod.FarDistance, lod.CullDistance),
            Flags = flags | (lod == null ? 0u : 8u)
        };
    }

    private void CollectDraws(Scene scene, RenderFrame input, bool waterReflections, ref FrameData frame)
    {
        Classify(frame, input.CameraPosition);
        _groupOrder.Clear();
        _spriteGroups.Clear();
        int lamps = 0;
        float mirrorPriority = 0;
        for (int i = 0; i < _itemCount; ++i)
        {
            int mask = _masks[i];
            if (mask == 128) continue;
            ref readonly var item = ref _items[i];
            var gpu = item.Mesh;
            ref readonly var world = ref _bounds[i].World;
            var worldCenter = Vector3.Transform(gpu.Center, world);
            // Off-screen lamps and shadow casters can still affect the camera.
            if (item.Model == SurfaceModel.Lamp && lamps < LightCount)
            {
                float radius = item.Slot?.Surface?.LampRadius ?? Math.Clamp(gpu.Extents.Y * 2 + 1.4f, .1f, 3);
                if (radius > 0) frame.Lights[lamps++] = new Vector4(worldCenter, radius);
            }
            if ((mask & 7) == 0) continue;
            if (item.Clusters != null)
            {
                if ((mask & 1) != 0)
                {
                    if (item.Selected) frame.SceneFlags.Z = 1;
                    QueueClusters(item, world, frame.ViewProjection, -Vector3.Transform(worldCenter, input.View).Z);
                }
                if ((mask & 2) != 0) ClusterShadow(item, world, frame.LightViewProjection, _near);
                if ((mask & 4) != 0) ClusterShadow(item, world, frame.FarLightViewProjection, _far);
                continue;
            }
            // Ocean detail is camera-relative. Never simplify the grid against the source quad.
            var geometry = gpu.Geometry(item.Swell > 0 ? 0 : mask >> 3);
            if ((mask & 6) != 0)
            {
                var cutout = CasterMask(item.Owner, item.Index, gpu, _near.Reflective);
                if ((mask & 2) != 0) _near.Add(gpu, geometry, world, (int)item.Model, cutout);
                if ((mask & 4) != 0) _far.Add(gpu, geometry, world, (int)item.Model, cutout);
            }
            if ((mask & 1) == 0) continue;
            var data = new ObjectData { World = world, NormalMatrix = item.Normal };
            if (item.Graphic is { } graphic)
                data.Swell = new(_hasMasks ? graphic.SortingOrder : 0, graphic.Unlit ? 1 : 0,
                    graphic is WorldGraphic ? 1 : 0, 0);
            if (item.Selected) data.ObjectFlags.X = 1;
            // Sort on view-space depth, not radial distance. A wide or
            // orthographic view can place a near object far from the eye axis.
            float depth = -Vector3.Transform(worldCenter, input.View).Z;
            var draw = MakeDraw(item, geometry, data, depth);
            if (_trackRigidMotion) TrackRigidMotion(item,draw);
            if (item.SpriteOwner != null && _hasGroups)
                AddSpriteGroup(item.SpriteOwner,_transparent.Count,input.View);
            if (item.Model == SurfaceModel.Water && draw.Data.Grain.W != 0 && !input.Wireframe)
            {
                // The cel pass compares the front wave to the opaque depth at the same sample.
                if (frame.PipelineStyle.Z > 0 && draw.Data.RenderFlags.X > .5f && DisplacedWater(draw))
                    frame.PipelineStyle.W = 1;
                if (input.Time >= -5 && item.Index==0 &&
                    item.Owner.Get<WaterFlowComponent>() is { Interaction: > 0 } flow)
                    draw = BindWaterPatch(scene, input, item.Owner, flow, draw);
                if (waterReflections) SelectWaterMirror(ref frame, draw, worldCenter, ref mirrorPriority);
            }
            if (item.Selected) frame.SceneFlags.Z = 1;
            VisibleTriangleCount += (int)(draw.Geometry.Count / 3);
            (draw.Data.RenderFlags.X > 0.5f ? _transparent : _draws).Add(draw);
        }
        if (frame.WaterMirror.Y > 0) CollectWaterReflection(ref frame);
        SortDraws(_draws, transparent: false);
        SortDraws(_transparent, transparent: true);
    }

    // A draw includes two matrices, material constants and GPU references. Sort
    // compact keys, then move each command at most once into its final slot.
    private (int Index, float Depth, int Layer)[] _drawOrder = [];

    private void SortDraws(List<DrawCommand> draws, bool transparent)
    {
        if (draws.Count < 2) return;
        if (_drawOrder.Length < draws.Count)
            _drawOrder = new (int, float, int)[draws.Capacity];
        var commands = CollectionsMarshal.AsSpan(draws);
        var order = _drawOrder.AsSpan(0, commands.Length);
        for (int i = 0; i < commands.Length; i++)
            order[i] = (i, commands[i].Depth, commands[i].SortingOrder);

        // Preserve front-to-back Early-Z and back-to-front blending within each layer.
        if (!transparent) order.Sort(static (a, b) => a.Depth.CompareTo(b.Depth));
        else if (_groupOrder.Count > 0) order.Sort(CompareSpriteGroups);
        else order.Sort(static (a, b) =>
        {
            int layer = a.Layer.CompareTo(b.Layer);
            return layer != 0 ? layer : b.Depth.CompareTo(a.Depth);
        });

        // Follow each permutation cycle. An identity index marks a finished slot.
        for (int i = 0; i < order.Length; i++)
        {
            if (order[i].Index == i) continue;
            var saved = commands[i];
            int slot = i;
            while (order[slot].Index != i)
            {
                int source = order[slot].Index;
                commands[slot] = commands[source];
                order[slot].Index = slot;
                slot = source;
            }
            commands[slot] = saved;
            order[slot].Index = slot;
        }
    }
}
