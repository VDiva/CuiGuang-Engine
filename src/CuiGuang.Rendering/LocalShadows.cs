using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core;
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
    public int LocalShadowColdUpdates { get; private set; }
    public int LocalShadowProjectionUpdates { get; private set; }
    public int LocalShadowCasterUpdates { get; private set; }
    public int LocalShadowCacheHits => LocalShadowFaces-LocalShadowUpdates;
    public int ReducedLocalShadowLights { get; private set; }
    public int ReducedLocalShadowFaces { get; private set; }
    public int ReducedLocalShadowUpdates { get; private set; }
    private bool _adaptiveLocalShadows;
    private HashSet<(GameObject Owner,int Order)> _smallLights=[], _previousSmallLights=[];
    private LocalShadowMatrices _localDrawProjections;
    private readonly bool[] _reducedSlices=new bool[MaxLocalShadowFaces];

    void BeginLocalShadowQuality(bool enabled)
    {
        _adaptiveLocalShadows=enabled;
        ReducedLocalShadowLights=ReducedLocalShadowFaces=ReducedLocalShadowUpdates=0;
        (_smallLights,_previousSmallLights)=(_previousSmallLights,_smallLights);
        _smallLights.Clear();
        if (!enabled) _previousSmallLights.Clear();
    }

    // Binary search the clipped extent of a spherical sector in one screen
    // direction, using the same support function as tiled lighting. No
    // divide by clip.w, so near-plane crossings and orthographic views work.
    static float ShadowExtent(Vector4 axis,Vector4 w,Vector4 sphere,Vector4 cone)
    {
        float lo=-1, hi=1;
        for (int k=0;k<8;k++)
        {
            float edge=(lo+hi)*.5f;
            var plane=axis-edge*w;
            float length=new Vector3(plane.X,plane.Y,plane.Z).Length();
            if (!float.IsFinite(length) || length<1e-8f) return 1;
            if (Reaches(plane/length,sphere,cone)) lo=edge;
            else hi=edge;
        }
        return hi;
    }

    bool UseSmallShadow(in Matrix4x4 m,Vector4 sphere,Vector4 cone,int index)
    {
        if (!_adaptiveLocalShadows) return false;
        Vector4 x=new(m.M11,m.M21,m.M31,m.M41), y=new(m.M12,m.M22,m.M32,m.M42), w=new(m.M14,m.M24,m.M34,m.M44);
        float width=.5f*(ShadowExtent(x,w,sphere,cone)+ShadowExtent(-x,w,sphere,cone));
        float height=.5f*(ShadowExtent(y,w,sphere,cone)+ShadowExtent(-y,w,sphere,cone));
        var source=_pendingLights[index];
        var key=(source.Owner,source.Order);
        // Two thresholds prevent subpixel jitter, camera motion and priority
        // reordering from oscillating between the two resolutions.
        if (width*height>=(_previousSmallLights.Contains(key) ? .10f : .06f)) return false;
        _smallLights.Add(key);
        return true;
    }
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

    public int RejectedShadowLights { get; private set; }
    void AllocateShadowFaces(ref FrameData frame,int count,bool prioritized)
    {
        Span<int> order=stackalloc int[MaxLocalLights];
        int candidates=0;
        for(int i=0;i<count;i++)
        {
            if(!_pendingLights[i].Cast) continue;
            int position=candidates++;
            if(prioritized)
            {
                int priority=_pendingLights[i].Fixture?.ShadowPriority??0;
                while(position>0 && (_pendingLights[order[position-1]].Fixture?.ShadowPriority??0)<priority)
                {
                    order[position]=order[position-1];
                    position--;
                }
            }
            order[position]=i;
        }
        // Select winners by importance, then allocate their contiguous slices
        // in scene order. Crossing two lights' distance threshold should not
        // invalidate either depth map while both still fit.
        Span<int> chosen=stackalloc int[MaxLocalShadowFaces];
        int used=0, winners=0;
        for(int slot=0;slot<candidates && used<MaxLocalShadowFaces;slot++)
        {
            int i=order[slot];
            ref var source=ref frame.LocalLights[i];
            int faces=source.AxisOuter.W > -1 ? 1 : 6;
            if(source.PositionRange.W<.01f || used+faces>MaxLocalShadowFaces) continue;
            int insertion=winners++;
            while(insertion>0 && _pendingLights[chosen[insertion-1]].Order>_pendingLights[i].Order)
            {
                chosen[insertion]=chosen[insertion-1];
                insertion--;
            }
            chosen[insertion]=i;
            used+=faces;
        }
        for(int slot=0;slot<winners;slot++)
        {
            int i=chosen[slot];
            ReserveLocalShadows(ref frame,i);
            if(frame.LocalLights[i].Shadow.X>0) _shadowOwners.Add(_pendingLights[i].Owner);
        }
        RejectedShadowLights=candidates-ShadowedLightCount;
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
        // Decide once for a complete point cube. The physical texel pitch in
        // the 512-wide texture is unchanged. Clearing the whole slice leaves
        // the same fully lit PCF border at the reduced viewport edges.
        bool reduced=UseSmallShadow(frame.ViewProjection,pos,axis,index);
        if (reduced) { ReducedLocalShadowLights++; ReducedLocalShadowFaces+=faces; }
        light.Shadow = new(LocalShadowFaces + 1, 1f / LocalShadowSize, 0, 0);
        ShadowedLightCount++;
        for (int f = 0; f < faces; ++f)
        {
            int i = LocalShadowFaces++;
            Vector3 direction = spot ? new(axis.X, axis.Y, axis.Z) : CubeAxes[f];
            var up = Math.Abs(direction.Y) > .99f ? Vector3.UnitZ : Vector3.UnitY;
            var matrix = Matrix4x4.CreateLookAt(origin, origin + direction, up) * projection;
            _reducedSlices[i]=reduced;
            _localDrawProjections[i]=matrix;
            frame.LocalShadows[i]=reduced ? matrix*Matrix4x4.CreateScale(.5f,.5f,1) : matrix;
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
                    // Receivers outside the physical range have zero attenuation.
                    // Every ray to a lit receiver stays inside that same sphere,
                    // including rays in the corners of a cube face.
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
                    if (Vector3.Max(separation,Vector3.Zero).LengthSquared()>limit*limit)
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
                    ClusterShadow(item, b.World, _localDrawProjections[j], _localFaces[j]);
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
            if (!face.Changed(_localDrawProjections[i],out var reason,_reducedSlices[i])) continue;
            if (face.Reduced) ReducedLocalShadowUpdates++;
            if (reason==ShadowChange.Cold) LocalShadowColdUpdates++;
            else if (reason==ShadowChange.Projection) LocalShadowProjectionUpdates++;
            else LocalShadowCasterUpdates++;
            frame.LightViewProjection = _localDrawProjections[i];
            _context.UpdateSubresource(frame, _frameBuffer);
            RenderShadowDepth(face, _shadowVS);
            LocalShadowUpdates++;
        }
        if (LocalShadowUpdates == 0) return;
        frame.LightViewProjection = sun;
        _context.UpdateSubresource(frame, _frameBuffer);
    }
}
