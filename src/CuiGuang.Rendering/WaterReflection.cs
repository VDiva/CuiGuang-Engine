using System.Numerics;
using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.Mathematics;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    private readonly List<DrawCommand> _mirrorDraws = [];
    private ID3D11RasterizerState? _mirrorSolid;
    private ID3D11RenderTargetView? _mirrorTarget;
    private ID3D11DepthStencilView _mirrorDepth = null!;
    private ID3D11ShaderResourceView _mirrorView = null!;

    private static float VerticalExtent(Vector3 e, in Matrix4x4 m) =>
        Math.Abs(m.M12) * e.X + Math.Abs(m.M22) * e.Y + Math.Abs(m.M32) * e.Z;

    // One half-resolution pass per camera, shared by all surfaces at the dominant
    // level. Steep ribbons and other levels retain the environmental reflection.
    private static void SelectWaterMirror(ref FrameData frame, in DrawCommand draw, Vector3 center, ref float best)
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
        frame.WaterMirror.Y = 1;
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
        for (int i = 0; i < _itemCount; i++)
        {
            ref readonly var item = ref _items[i];
            ref readonly var b = ref _bounds[i];
            // All 2D sprites are blended. Culled unit quads have no material slot.
            if (_masks[i] == 128 || item.SpriteOwner != null || item.Model == SurfaceModel.Water ||
                Blended(item.Slot, (item.Slot?.Tint ?? item.Owner.Tint).W, item.Model) ||
                Vector3.Transform(b.Center, b.World).Y + VerticalExtent(b.Extents, b.World) <= level ||
                !frustum.Intersects(b.Center, b.Extents, b.World)) continue;
            var data = new ObjectData { World = b.World, NormalMatrix = item.Normal };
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
        if (_mirrorDraws.Count == 0) frame.WaterMirror.Y = 0;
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
        reflected.WaterMirror.Y = -1;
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

        _context.UpdateSubresource(main, _frameBuffer);
        _context.OMSetRenderTargets(_sceneTargets, _depth);
        _context.RSSetViewport(0, 0, _width, _height);
        _context.RSSetState(_solid);
        _context.VSSetShader(_mainVS);
        _context.PSSetShaderResource(15, _mirrorView);
    }
}
