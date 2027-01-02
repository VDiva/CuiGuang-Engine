using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    readonly record struct MotionKey(long Owner, int Index);
    readonly record struct RigidPose(GpuMesh Mesh, Matrix4x4 World, Mesh? Shape);
    readonly record struct MotionDraw(GpuMesh Mesh, IndexSet Geometry, bool DoubleSided, Pose Instance, Mesh? PreviousShape);
    [StructLayout(LayoutKind.Sequential)]
    readonly record struct MotionViews(Matrix4x4 Current, Matrix4x4 Previous);

    Dictionary<MotionKey,RigidPose> _lastRigidPoses = [], _rigidPoses = [];
    readonly List<MotionDraw> _motionDraws = [];
    bool _trackRigidMotion, _resetRigidMotion;
    Matrix4x4 _lastMotionVp;
    Vector2 _lastJitter, _currentJitter;
    PostTarget? _rigidMotionTarget;
    ID3D11DepthStencilState? _equalDepth;
    ID3D11Buffer? _motionViews;
    ID3D11PixelShader? _motionPS;
    ID3D11VertexShader? _motionVS;
    ID3D11InputLayout? _motionLayout;

    /// <summary>Additional indexed draws for rigid velocities in this view. Zero when idle.</summary>
    public int MotionVectorDrawCalls { get; private set; }
    /// <summary>Moving mesh instances submitted before depth rejection.</summary>
    public int MotionVectorInstances { get; private set; }

    void BeginRigidMotion()
    {
        MotionVectorInstances = MotionVectorDrawCalls = 0;
        _motionDraws.Clear();
        bool needed = _canUsePost && (_temporal || _post.LensFX.X > 0);
        (_lastRigidPoses,_rigidPoses) = (_rigidPoses,_lastRigidPoses);
        _rigidPoses.Clear();
        if (_resetRigidMotion || !_trackRigidMotion || !needed) _lastRigidPoses.Clear();
        _trackRigidMotion = needed;
    }

    // Called once for each visible conventional submesh, before opaque batching.
    // The identity is independent of draw order and GPU mesh sharing.
    void TrackRigidMotion(in Item item, in DrawCommand draw)
    {
        if (item.Graphic != null || item.Model == SurfaceModel.Water ||
            draw.Graph != null || draw.Geometry.PageVertices != null) return;
        var source = draw.Mesh.Source;
        bool thinLayer = draw.Data.RenderFlags.X > .5f;
        if (thinLayer && (!_displayTaa || !source.IsDeformed)) return;
        Mesh? shape = source.Pose != null || source.IsDeformed ? source : null;
        if (shape == null && (draw.Mesh.Revision != 0 ||
            !_uploaded.TryGetValue(source,out var mesh) || !ReferenceEquals(mesh,draw.Mesh))) return;
        var key = new MotionKey(item.Owner.RenderIdentity,item.Index);
        var world = draw.Data.World;
        _rigidPoses[key] = new(draw.Mesh,world,shape);
        // Play snapshots alternate between two owners, each with a different
        // GPU stream. Match immutable bind geometry as well as render identity.
        bool known = _lastRigidPoses.TryGetValue(key,out var previous) &&
            (shape == null ? ReferenceEquals(previous.Mesh,draw.Mesh) :
             previous.Shape is { } old && shape.VertexCount==old.VertexCount && shape.Indices==old.Indices &&
             ReferenceEquals(shape.RestMesh,old.RestMesh) &&
             ReferenceEquals(shape.Pose?.Source,old.Pose?.Source) &&
             ReferenceEquals(shape.Skin?.Attributes,old.Skin?.Attributes) &&
             shape.Skin?.Bones.Length==old.Skin?.Bones.Length);
        if (known && previous.World == world && ReferenceEquals(previous.Shape,shape)) return;
        // When a mesh appears over another surface of comparable depth, the
        // depth test alone cannot tell TAA that its history belongs to somebody else.
        if (!known && !_wasTemporal) return;
        var pose = new Pose { World=world, Normal=known ? previous.World : world, Tint=known ? Vector4.One : Vector4.Zero };
        if (thinLayer) pose.Tint.Y = -1;
        _motionDraws.Add(new(draw.Mesh,draw.Geometry,draw.DoubleSided,pose,known ? previous.Shape : shape));
        if (known) MotionVectorInstances++;
    }

    void EnsureMotionTargets()
    {
        if (_rigidMotionTarget == null)
        {
            // Match the scene's sample count for exact depth equality. Do not
            // average velocities across silhouettes. PostDepth also uses sample 0.
            using var texture = _device.CreateTexture2D(new Texture2DDescription(SceneColorFormat,
                (uint)_width,(uint)_height,mipLevels:1,bindFlags:BindFlags.RenderTarget | BindFlags.ShaderResource,
                sampleCount:Samples));
            _rigidMotionTarget = new(_width,_height,Own(_device.CreateRenderTargetView(texture),true),
                Own(_device.CreateShaderResourceView(texture),true));
        }
        if (_motionVS == null)
        {
            var code = ShaderLibrary.Get("ObjectMotion","VSMotion");
            _motionLayout = Own(_device.CreateInputLayout([new("POSITION",0,Format.R32G32B32_Float,0,0)],code.Span));
            _motionPS = PostShader("PSMotion","ObjectMotion");
            _equalDepth = Own(_device.CreateDepthStencilState(
                new DepthStencilDescription(true,DepthWriteMask.Zero,ComparisonFunction.Equal)));
            _motionViews = Own(_device.CreateBuffer((uint)Unsafe.SizeOf<MotionViews>(),BindFlags.ConstantBuffer));
            _motionVS = Own(_device.CreateVertexShader(code.Span));
        }
    }

    unsafe void UploadMotionPoses(ReadOnlySpan<MotionDraw> batch)
    {
        // Reuse the opaque instance buffer once all scene passes have finished.
        var clock = StartMeasure();
        _instanceUploads++;
        var mapped = _context.Map(_instanceBuffer,0,MapMode.WriteDiscard);
        try
        {
            var poses = new Span<Pose>(mapped.DataPointer.ToPointer(),batch.Length);
            for (int i=0; i<batch.Length; i++) poses[i] = batch[i].Instance;
        }
        finally { _context.Unmap(_instanceBuffer,0); }
        instanceUploadBytes += batch.Length * Unsafe.SizeOf<Pose>();
        instanceTicks += Elapsed(clock);
    }

    // A small moving prop should not require reading the velocity buffer
    // across the whole viewport. A box crossing the eye plane, paged
    // geometry or a busy scene falls back to the full depth-tested buffer.
    Vector4 MotionBounds(in Matrix4x4 current,in Matrix4x4 previous)
    {
        var full = new Vector4(0,0,_width,_height);
        if (!_displayTaa || _motionDraws.Count > 64) return full;
        Vector2 half = new(_width*.5f,_height*.5f);
        Vector2 min = half*2, max = Vector2.Zero;
        foreach (ref readonly var draw in CollectionsMarshal.AsSpan(_motionDraws))
        {
            if (draw.Geometry.PageVertices != null) return full;
            // Upscaling also uses these bounds to clamp newly uncovered pixels.
            int poses=TemporalUpscaleActive ? 2 : 1;
            for (int pose=0;pose<poses;pose++)
            {
                var m = pose==0 ? draw.Instance.World*current : draw.Instance.Normal*previous;
                var c = draw.Mesh.Center;
                var e = draw.Mesh.Extents;
                for (int i=0; i<8; i++)
                {
                    Vector3 corner = c + new Vector3((i&1)==0 ? -e.X : e.X,
                        (i&2)==0 ? -e.Y : e.Y,(i&4)==0 ? -e.Z : e.Z);
                    var q = Vector4.Transform(new Vector4(corner,1),m);
                    if (q.W <= .001f || !float.IsFinite(q.X+q.Y+q.W)) return full;
                    var pixel = half + half*new Vector2(q.X,-q.Y)/q.W;
                    min = Vector2.Min(min,pixel);
                    max = Vector2.Max(max,pixel);
                }
            }
        }
        return new(min.X-2,min.Y-2,max.X+2,max.Y+2);
    }

    void DrawRigidMotion(in Matrix4x4 current)
    {
        if (!_cameraMoved && MotionVectorInstances == 0) _post.LensFX.X = 0;
        if (!_trackRigidMotion) return;
        var views = new MotionViews(current,_lastMotionVp);
        // xy of a motion sample includes projection jitter, for TAA. Subtract
        // the jitter displacement for the physical shutter in PSFinish.
        Vector2 correction = _currentJitter-_lastJitter;
        _lastMotionVp = current;
        _lastJitter = _currentJitter;
        if (_motionDraws.Count == 0) return;

        EnsureMotionTargets();
        _context.UpdateSubresource(views,_motionViews!);
        _context.ClearRenderTargetView(_rigidMotionTarget!.Target,new(0,0,0,0));
        _context.OMSetRenderTargets(_rigidMotionTarget.Target,_depth);
        _context.OMSetDepthStencilState(_equalDepth!);
        _context.IASetInputLayout(_motionLayout!);
        _context.VSSetConstantBuffer(10,_motionViews!);
        _context.VSSetShaderResource(11,_instanceView);
        _context.VSSetShader(_motionVS!);
        _context.PSSetShader(_motionPS!);
        var items = CollectionsMarshal.AsSpan(_motionDraws);
        for (int first=0; first<items.Length;)
        {
            ref readonly var draw = ref items[first];
            int last = first+1;
            while (last < items.Length && last-first < BatchSize && items[last].Mesh == draw.Mesh &&
                   items[last].Geometry == draw.Geometry && items[last].DoubleSided == draw.DoubleSided &&
                   (items[last].Instance.Tint.Y<0)==(draw.Instance.Tint.Y<0)) last++;
            // Blended cloth does not write opaque depth. Test visibility
            // against the wall behind it without changing the depth buffer.
            _context.OMSetDepthStencilState(draw.Instance.Tint.Y<0 ? _transparentDepth : _equalDepth!);
            UploadMotionPoses(items[first..last]);
            _context.RSSetState(draw.DoubleSided ? _doubleSided : _solid);
            if (draw.PreviousShape != null) BindShapeMotion(draw.Mesh,draw.PreviousShape);
            _context.IASetVertexBuffer(0,draw.Mesh.Vertices,(uint)Unsafe.SizeOf<Vertex>());
            _context.IASetIndexBuffer(draw.Geometry.Buffer,Format.R32_UInt,0);
            _context.DrawIndexedInstanced(draw.Geometry.Count,(uint)(last-first),draw.Geometry.Start,0,0);
            if (draw.PreviousShape != null)
            {
                _context.VSSetShader(_motionVS!);
                _context.IASetInputLayout(_motionLayout!);
                if (draw.Mesh.Skin != null) {
                    for (uint i=12;i<=14;i++) _context.VSSetShaderResource(i,null!);
                } else _context.IASetVertexBuffer(1,null!,0);
            }
            MotionVectorDrawCalls++;
            first = last;
        }
        _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
        _context.OMSetDepthStencilState(_transparentDepth);
        _context.RSSetState(_doubleSided);
        _context.IASetInputLayout(null);
        _context.VSSetConstantBuffer(10,null!);
        _context.VSSetShader(_skyVS);
        _boundVertices = _boundIndices = null;
        _context.PSSetShaderResource(Samples > 1 ? 38u : 37u,_rigidMotionTarget.Input);
        _post.PreviousLook.Y = Samples;
        _post.MotionBounds = MotionBounds(current,views.Previous);
        _post.PreviousLook.Z = correction.X;
        _post.PreviousLook.W = correction.Y;
    }
}
