using System.Numerics;
using System.Runtime.CompilerServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // Reserve complete cubes, never a subset of faces. Each spot consumes one slice.
    public const int MaxLocalShadowFaces = 12;
    public const uint LocalShadowSize = 512;
    public int ShadowedLightCount { get; private set; }
    public int LocalShadowFaces { get; private set; }
    public int LocalShadowUpdates { get; private set; }
    private const uint LocalCaster = 16; // input flag only, ignored by the native three-view culler
    [InlineArray(MaxLocalShadowFaces)]
    private struct LocalShadowMatrices { private Matrix4x4 _first; }
    private static readonly Vector3[] CubeAxes =
        [Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ];
    private readonly Frustum[] _localFrusta = new Frustum[MaxLocalShadowFaces];
    private int _localShadowTests;
    // Only the first face of each point light starts a cube.
    private readonly Vector4[] _cubeBounds = new Vector4[MaxLocalShadowFaces];
    private readonly ShadowCascade[] _localFaces = new ShadowCascade[MaxLocalShadowFaces];
    private ID3D11ShaderResourceView? _localShadowView;

    private void CreateLocalShadows()
    {
        using var texture = _device.CreateTexture2D(new Texture2DDescription(Format.R32_Typeless,
            LocalShadowSize, LocalShadowSize, arraySize: MaxLocalShadowFaces, mipLevels: 1,
            bindFlags: BindFlags.DepthStencil | BindFlags.ShaderResource));
        var view = Own(_device.CreateShaderResourceView(texture, new ShaderResourceViewDescription(
            ShaderResourceViewDimension.Texture2DArray, Format.R32_Float, mipLevels: 1, arraySize: MaxLocalShadowFaces)));
        for (uint i = 0; i < MaxLocalShadowFaces; i++)
        {
            var slice = Own(_device.CreateDepthStencilView(texture, new DepthStencilViewDescription(
                DepthStencilViewDimension.Texture2DArray, DepthFormat, firstArraySlice: i, arraySize: 1)));
            _localFaces[i] = new(LocalShadowSize, slice, view);
        }
        _localShadowView = view;
    }

    private void ReserveLocalShadows(ref FrameData frame, int index)
    {
        ref var light = ref frame.LocalLights[index];
        var axis = light.AxisOuter;
        bool spot = axis.W > -1;
        int faces = spot ? 1 : 6;
        var pos = light.PositionRange;
        if (LocalShadowFaces + faces > MaxLocalShadowFaces || pos.W < .01f) return;
        if (_localShadowView == null) CreateLocalShadows();
        var origin = new Vector3(pos.X, pos.Y, pos.Z);
        float aperture = spot ? 2 * MathF.Acos(axis.W) : MathF.PI * .5f;
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(aperture, 1, Math.Min(pos.W * .01f, .05f), pos.W);
        light.Shadow = new(LocalShadowFaces + 1, 1f / LocalShadowSize, 0, 0);
        ShadowedLightCount++;
        for (int f = 0; f < faces; ++f)
        {
            int i = LocalShadowFaces++;
            Vector3 direction = spot ? new(axis.X, axis.Y, axis.Z) : CubeAxes[f];
            var up = Math.Abs(direction.Y) > .99f ? Vector3.UnitZ : Vector3.UnitY;
            var matrix = Matrix4x4.CreateLookAt(origin, origin + direction, up) * projection;
            frame.LocalShadows[i] = matrix;
            _cubeBounds[i] = !spot && f == 0 ? pos : default;
            _localFrusta[i] = new(matrix);
            _localFaces[i].Begin();
        }
    }

    // Filter offscreen casters against each local view, using the same deformed bounds,
    // LOD, alpha mask and instance batching as the directional passes.
    private void CollectLocalCasters(in FrameData frame)
    {
        for (int i = 0; i < _itemCount; i++)
        {
            ref readonly var b = ref _bounds[i];
            if ((b.Flags & LocalCaster) == 0 || _masks[i] == 128) continue;
            ref readonly var item = ref _items[i];
            IndexSet geometry = default;
            ShadowMask mask = default;
            Vector3 center = default, extents = default;
            bool haveBounds = false;
            for (int j = 0; j < LocalShadowFaces; j++)
            {
                if (_cubeBounds[j] is { W: > 0 } cube)
                {
                    // All six 90° views are contained in the light's world-space cube.
                    // A sphere would incorrectly clip the corners. Include a border
                    // for round-off and arbitrary rotations/negative scales.
                    if (!haveBounds)
                    {
                        ref readonly var m = ref b.World;
                        center = Vector3.Transform(b.Center, m);
                        extents = Vector3.Abs(new Vector3(m.M11,m.M12,m.M13)) * b.Extents.X +
                            Vector3.Abs(new Vector3(m.M21,m.M22,m.M23)) * b.Extents.Y +
                            Vector3.Abs(new Vector3(m.M31,m.M32,m.M33)) * b.Extents.Z;
                        haveBounds = true;
                    }
                    var separation = Vector3.Abs(center - new Vector3(cube.X,cube.Y,cube.Z)) - extents;
                    float limit = cube.W * 1.0001f + .001f;
                    if (separation.X > limit || separation.Y > limit || separation.Z > limit)
                    {
                        j += 5;
                        continue;
                    }
                }
                _localShadowTests++;
                if (!_localFrusta[j].Intersects(b.Center, b.Extents, b.World)) continue;
                shadowCandidates++;
                if (item.Clusters != null)
                {
                    ClusterShadow(item, b.World, frame.LocalShadows[j], _localFaces[j]);
                    continue;
                }
                if (geometry.Count == 0)
                {
                    geometry = item.Mesh.Geometry(_masks[i] >> 3);
                    mask = CasterMask(item.Owner, item.Index, item.Mesh);
                }
                _localFaces[j].Add(item.Mesh, geometry, b.World, (int)item.Model, mask);
            }
        }
    }

    private void DrawLocalShadows(ref FrameData frame)
    {
        var clock = StartMeasure();
        CollectLocalCasters(frame);
        candidateTicks += Elapsed(clock);
        var sun = frame.LightViewProjection;
        for (int i = 0; i < LocalShadowFaces; i++)
        {
            var face = _localFaces[i];
            if (!face.Changed(frame.LocalShadows[i])) continue;
            frame.LightViewProjection = frame.LocalShadows[i];
            _context.UpdateSubresource(frame, _frameBuffer);
            RenderShadowDepth(face, _shadowVS);
            LocalShadowUpdates++;
        }
        if (LocalShadowUpdates == 0) return;
        frame.LightViewProjection = sun;
        _context.UpdateSubresource(frame, _frameBuffer);
    }
}
