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
    readonly record struct RigidPose(GpuMesh Mesh, Matrix4x4 World);
    readonly record struct MotionDraw(GpuMesh Mesh, IndexSet Geometry, bool DoubleSided, Pose Instance);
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
        if (item.Graphic != null || item.Model == SurfaceModel.Water || draw.Data.RenderFlags.X > .5f ||
            draw.Mesh.Skin != null || draw.Graph != null || draw.Mesh.Revision != 0 ||
            !_uploaded.TryGetValue(draw.Mesh.Source,out var mesh) || !ReferenceEquals(mesh,draw.Mesh)) return;
        var key = new MotionKey(item.Owner.RenderIdentity,item.Index);
        var world = draw.Data.World;
        _rigidPoses[key] = new(draw.Mesh,world);
        bool known = _lastRigidPoses.TryGetValue(key,out var previous) && ReferenceEquals(previous.Mesh,draw.Mesh);
        if (known && previous.World == world) return;
        // When a mesh appears over another surface of comparable depth, the
        // depth test alone cannot tell TAA that its history belongs to somebody else.
        if (!known && !_wasTemporal) return;
        var pose = new Pose { World=world, Normal=known ? previous.World : world, Tint=known ? Vector4.One : Vector4.Zero };
        _motionDraws.Add(new(draw.Mesh,draw.Geometry,draw.DoubleSided,pose));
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
                   items[last].Geometry == draw.Geometry && items[last].DoubleSided == draw.DoubleSided) last++;
            UploadMotionPoses(items[first..last]);
            _context.RSSetState(draw.DoubleSided ? _doubleSided : _solid);
            _context.IASetVertexBuffer(0,draw.Mesh.Vertices,(uint)Unsafe.SizeOf<Vertex>());
            _context.IASetIndexBuffer(draw.Geometry.Buffer,Format.R32_UInt,0);
            _context.DrawIndexedInstanced(draw.Geometry.Count,(uint)(last-first),draw.Geometry.Start,0,0);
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
        _post.PreviousLook.Z = correction.X;
        _post.PreviousLook.W = correction.Y;
    }
}
