using System.Numerics;
using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.Mathematics;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    private readonly List<DrawCommand> _mirrorDraws = [];
    private readonly List<DrawCommand> _mirrorOverlays = [];
    private ID3D11RasterizerState? _mirrorSolid;
    private ID3D11RenderTargetView? _mirrorTarget;
    private ID3D11DepthStencilView _mirrorDepth = null!;
    private ID3D11ShaderResourceView _mirrorView = null!;

    private static float VerticalExtent(Vector3 e, in Matrix4x4 m) =>
        Math.Abs(m.M12) * e.X + Math.Abs(m.M22) * e.Y + Math.Abs(m.M32) * e.Z;

    // One half-resolution pass per camera, shared by all surfaces at the dominant
    // level. Steep ribbons and other levels retain the environmental reflection.
    private static void SelectWaterMirror(ref FrameData frame, in DrawCommand draw, GameObject owner,
        Vector3 center, ref float best)
    {
        var e = draw.Mesh.Extents;
        var m = draw.Data.World;
        if (frame.CameraTime.W < -5 || frame.CameraTime.Y <= center.Y || draw.Data.Tint.W <= .001f ||
            draw.Data.Transmission.W <= 0 || VerticalExtent(e, m) > .12f) return;

        float area = e.X * e.Z * Math.Abs(m.M11 * m.M33 - m.M13 * m.M31);
        var eye = new Vector3(frame.CameraTime.X, frame.CameraTime.Y, frame.CameraTime.Z);
        float priority = frame.EyeAxis.W > 0 ? area : area / Math.Max(.01f, Vector3.DistanceSquared(center, eye));
        if (priority <= best) return;
        best = priority;
        frame.WaterMirror.X = center.Y;
        frame.WaterMirror.Y = owner.Get<WaterFlowComponent>() is { ReflectFog: true } ? 2 : 1;
    }

    private static Matrix4x4 MirrorMatrix(float level) =>
        Matrix4x4.CreateReflection(new Plane(Vector3.UnitY, -level));

    private void CollectWaterReflection(ref FrameData frame)
    {
        // Objects outside the main view can still appear in the reflection.
        // Cull against the reflected frustum and clip crossing triangles in VS.
        float level = frame.WaterMirror.X;
        var mirrorView = MirrorMatrix(level) * frame.ViewProjection;
        var frustum = new Frustum(mirrorView);
        _mirrorDraws.Clear();
        _mirrorOverlays.Clear();
        Vector3 mirrorEye = new(frame.CameraTime.X,2*level-frame.CameraTime.Y,frame.CameraTime.Z);
        Vector3 mirrorAxis = new(frame.EyeAxis.X,-frame.EyeAxis.Y,frame.EyeAxis.Z);
        for (int i = 0; i < _itemCount; i++)
        {
            ref readonly var item = ref _items[i];
            ref readonly var b = ref _bounds[i];
            // All 2D sprites are blended. Culled unit quads have no material slot.
            if (_masks[i] == 128 || item.SpriteOwner != null || item.Model == SurfaceModel.Water) continue;
            bool transparent = Blended(item.Slot,(item.Slot?.Tint ?? item.Owner.Tint).W,item.Model);
            var marker = transparent ? item.Owner.Get<WaterReflectionComponent>() : null;
            if (transparent && marker is not { Opacity: > 0 }) continue;
            var center = Vector3.Transform(b.Center, b.World);
            if (center.Y + VerticalExtent(b.Extents, b.World) <= level ||
                !frustum.Intersects(b.Center, b.Extents, b.World)) continue;
            var data = new ObjectData { World = b.World, NormalMatrix = item.Normal };
            if (marker != null)
            {
                // Only ordinary mesh shading is safe here. Glass, custom graphs and
                // camera displays may depend on the not-yet-drawn main colour/depth.
                var depth = Vector3.Dot(mirrorEye-center,mirrorAxis);
                var entry = MakeDraw(item,item.Mesh.Geometry(_masks[i] >> 3),data,depth);
                if (entry.Graph != null || entry.Data.Layer.Glass.W>0 || entry.Data.Layer.Display.X>0) continue;
                data = entry.Data;
                data.Tint.W *= marker.Opacity;
                _mirrorOverlays.Add(entry with { Data=data, SortingOrder=i });
                continue;
            }
            if (item.Clusters != null)
            {
                SelectClusters(item, b.World, mirrorView, (_width + 1) / 2, (_height + 1) / 2);
                foreach (var part in _clusterRanges) _mirrorDraws.Add(MakeDraw(item, part, data, 0));
                continue;
            }
            var geometry = item.Mesh.Geometry(_masks[i] >> 3);
            _mirrorDraws.Add(MakeDraw(item, geometry, data, 0));
        }
        // The shader already supplies the sky, so no target is needed for empty views.
        if (_mirrorDraws.Count == 0 && _mirrorOverlays.Count == 0) frame.WaterMirror.Y = 0;
        if (_mirrorOverlays.Count>1)
            _mirrorOverlays.Sort(static (a,b)=>a.Depth!=b.Depth
                ? b.Depth.CompareTo(a.Depth) : a.SortingOrder.CompareTo(b.SortingOrder));
    }

    private void DrawWaterReflection(in FrameData main)
    {
        uint w = (uint)(_width + 1) / 2, h = (uint)(_height + 1) / 2;
        if (_mirrorTarget == null)
        {
            // Reflection reverses winding. Keep the material's normal back-face
            // rejection for closed meshes, including animated and instanced ones.
            _mirrorSolid ??= Own(_device.CreateRasterizerState(new RasterizerDescription(CullMode.Back,
                FillMode.Solid) { FrontCounterClockwise = false }));
            using var color = _device.CreateTexture2D(new Texture2DDescription(SceneColorFormat, w, h,
                mipLevels: 1, bindFlags: BindFlags.RenderTarget | BindFlags.ShaderResource));
            using var depth = _device.CreateTexture2D(new Texture2DDescription(DepthFormat, w, h,
                mipLevels: 1, bindFlags: BindFlags.DepthStencil));
            _mirrorDepth = Own(_device.CreateDepthStencilView(depth), true);
            _mirrorView = Own(_device.CreateShaderResourceView(color), true);
            _mirrorTarget = Own(_device.CreateRenderTargetView(color), true);
        }

        var mirror = MirrorMatrix(main.WaterMirror.X);
        var reflected = main;
        reflected.ViewProjection = mirror * main.ViewProjection;
        reflected.InverseViewProjection = main.InverseViewProjection * mirror;
        reflected.CameraTime.Y = mirror.M42 - main.CameraTime.Y;
        reflected.EyeAxis.Y *= -1;
        reflected.WaterMirror.Y = -main.WaterMirror.Y;
        reflected.WaterMirror.Z = 1f/w;
        reflected.WaterMirror.W = 1f/h;
        reflected.Flags.Z = 0;

        _context.UpdateSubresource(reflected, _frameBuffer);
        _context.OMSetRenderTargets(_mirrorTarget, _mirrorDepth);
        // Alpha is geometry coverage. The water shader supplies the sky in gaps.
        _context.ClearRenderTargetView(_mirrorTarget, new Color4(0, 0, 0, 0));
        _context.ClearDepthStencilView(_mirrorDepth, DepthStencilClearFlags.Depth, 1, 0);
        _context.RSSetViewport(0, 0, w, h);
        _context.RSSetState(_mirrorSolid!);
        DrawOpaqueBatches(_mirrorDraws, false, _mirrorSolid!);
        _mirrorDraws.Clear();
        _heads.Clear();
        if (_mirrorOverlays.Count!=0)
        {
            // Straight-alpha over a transparent target produces the premultiplied
            // mirror colour and coverage expected by flowingWater, even over sky.
            _context.VSSetShader(_mainVS);
            _context.OMSetDepthStencilState(_transparentDepth);
            _context.OMSetBlendState(_alphaBlend);
            DrawTransparentBatches(false, mirror:true);
            _context.OMSetBlendState(null!);
            _context.OMSetDepthStencilState(_normalDepth);
            _mirrorOverlays.Clear();
        }

        _context.UpdateSubresource(main, _frameBuffer);
        _context.OMSetRenderTargets(_sceneTargets, _depth);
        _context.RSSetViewport(0, 0, _width, _height);
        _context.RSSetState(_solid);
        _context.VSSetShader(_mainVS);
        _context.PSSetShaderResource(15, _mirrorView);
    }
}
