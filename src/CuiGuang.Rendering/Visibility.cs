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

    private readonly record struct Item(GameObject Owner, int Index, GpuMesh Mesh, bool Selected, Matrix4x4 Normal);
    private Item[] _items = [];
    private BoundsInput[] _bounds = [];
    private BoundsInput[] _lastBounds = [];
    private Matrix4x4 _lastCamera, _lastNear, _lastFar;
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
            bool unchanged = frame.ViewProjection == _lastCamera && frame.LightViewProjection == _lastNear
                && frame.FarLightViewProjection == _lastFar && eye == _lastEye;
            fixed (BoundsInput* input = _bounds)
            fixed (BoundsInput* cache = _lastBounds)
            fixed (byte* output = _masks)
                Cull(&views, input, cache, output, (nuint)_itemCount, unchanged ? (nuint)_validBounds : 0);
            _lastCamera = frame.ViewProjection;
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
        in Matrix4x4 normal, LodGroupComponent? lod, uint flags)
    {
        if (_itemCount == _items.Length)
        {
            int size = Math.Max(64, _itemCount * 2);
            Array.Resize(ref _items, size);
            Array.Resize(ref _bounds, size);
            if (NativeEngine.Enabled) Array.Resize(ref _lastBounds, size);
            Array.Resize(ref _masks, size);
        }
        _items[_itemCount] = new(owner, index, mesh, selected, normal);
        _bounds[_itemCount++] = new BoundsInput
        {
            World = world, Center = mesh.Center, Extents = mesh.Extents,
            Lod = lod == null ? default : new(lod.MediumDistance, lod.FarDistance, lod.CullDistance),
            Flags = flags | (lod == null ? 0u : 8u)
        };
    }

    private void CollectDraws(RenderFrame input, ref FrameData frame)
    {
        Classify(frame, input.CameraPosition);
        int lamps = 0;
        for (int i = 0; i < _itemCount; ++i)
        {
            int mask = _masks[i];
            if (mask == 128) continue;
            ref readonly var item = ref _items[i];
            var gpu = item.Mesh;
            ref readonly var world = ref _bounds[i].World;
            // Off-screen lamps and shadow casters can still affect the camera.
            if (gpu.LampRadius > 0 && lamps < LightCount)
                frame.Lights[lamps++] = new Vector4(Vector3.Transform(gpu.Center, world), gpu.LampRadius);
            if ((mask & 7) == 0) continue;
            var mesh = item.Owner.Meshes[item.Index];
            var geometry = gpu.Geometry(_device, mesh, mask >> 3);
            if ((mask & 2) != 0) _near.Add(gpu, geometry, world, mesh.Material.Kind);
            if ((mask & 4) != 0) _far.Add(gpu, geometry, world, mesh.Material.Kind);
            if ((mask & 1) == 0) continue;
            var data = new ObjectData { World = world, NormalMatrix = item.Normal };
            if (item.Selected) data.ObjectFlags.X = 1;
            var draw = MakeDraw(item.Owner, item.Index, gpu, geometry, data);
            if (item.Selected) frame.SceneFlags.Z = 1;
            VisibleTriangleCount += (int)(geometry.Count / 3);
            (mesh.Material.Kind == 1 ? _water : _draws).Add(draw);
        }
        _draws.AddRange(_water);
    }
}
