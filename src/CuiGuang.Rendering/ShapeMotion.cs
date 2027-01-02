using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    ID3D11VertexShader? _motionSkinVS, _motionShapeVS;
    ID3D11InputLayout? _shapeLayout;
    ID3D11Buffer? _previousBones, _previousPoints;
    ID3D11ShaderResourceView? _previousBoneView;
    int _boneCapacity,_pointCapacity;

    // Immutable frame meshes survive one view. Only upload the last palette
    // for skinned geometry, or XYZ for CPU-streamed fabric and morphs.
    unsafe void BindShapeMotion(GpuMesh mesh, Mesh previous)
    {
        if (mesh.Skin is { } skin && previous.Skin is { } pose)
        {
            _motionSkinVS ??= Own(_device.CreateVertexShader(ShaderLibrary.Get("ObjectMotion","VSMotionSkin").Span));
            int count=pose.Bones.Length+1;
            if (count>_boneCapacity)
            {
                int capacity=(int)BitOperations.RoundUpToPowerOf2((uint)count);
                uint stride=(uint)Unsafe.SizeOf<Matrix4x4>();
                _previousBones=Own(_device.CreateBuffer(checked((uint)capacity*stride),BindFlags.ShaderResource,
                    ResourceUsage.Dynamic,CpuAccessFlags.Write,ResourceOptionFlags.BufferStructured,stride));
                _previousBoneView=Own(_device.CreateShaderResourceView(_previousBones,View(capacity)));
                _boneCapacity=capacity;
            }
            var mapped=_context.Map(_previousBones!,0,MapMode.WriteDiscard);
            try
            {
                var matrices=new Span<Matrix4x4>((void*)mapped.DataPointer,count);
                pose.Bones.AsSpan().CopyTo(matrices);
                matrices[^1]=pose.NodeTransform;
            }
            finally { _context.Unmap(_previousBones!,0); }
            _context.VSSetShader(_motionSkinVS);
            _context.VSSetShaderResource(12,skin.Influences);
            _context.VSSetShaderResource(13,skin.Palette);
            _context.VSSetShaderResource(14,_previousBoneView!);
            return;
        }
        if (_motionShapeVS==null)
        {
            var code=ShaderLibrary.Get("ObjectMotion","VSMotionDeformed");
            _shapeLayout=Own(_device.CreateInputLayout([new("POSITION",0,Format.R32G32B32_Float,0,0),
                new("TEXCOORD",0,Format.R32G32B32_Float,0,1)],code.Span));
            _motionShapeVS=Own(_device.CreateVertexShader(code.Span));
        }
        var vertices=previous.FrameVertices;
        if (vertices.Length>_pointCapacity)
        {
            int capacity=(int)BitOperations.RoundUpToPowerOf2((uint)vertices.Length);
            _previousPoints=Own(_device.CreateBuffer(checked((uint)capacity*12),BindFlags.VertexBuffer,
                ResourceUsage.Dynamic,CpuAccessFlags.Write));
            _pointCapacity=capacity;
        }
        var data=_context.Map(_previousPoints!,0,MapMode.WriteDiscard);
        try
        {
            var span=new Span<Vector3>((void*)data.DataPointer,vertices.Length);
            for(int i=0;i<span.Length;i++)span[i]=vertices[i].Position;
        }
        finally { _context.Unmap(_previousPoints!,0); }
        _context.VSSetShader(_motionShapeVS);
        _context.IASetInputLayout(_shapeLayout!);
        _context.IASetVertexBuffer(1,_previousPoints!,12);
    }
}
