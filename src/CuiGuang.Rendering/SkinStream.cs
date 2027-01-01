using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CuiGuang.Core;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // A renderer owns the device resources. Clones share immutable geometry and
    // weights until the last stream is evicted. Palettes never cross instances.
    readonly record struct SkinKey(Mesh Source, SkinAttributes Attributes, int Bones);
    readonly Dictionary<SkinKey, SkinBinding> _bindings = new();
    public int CachedSkinBindingCount => _bindings.Count;

    SkinBinding AcquireBinding(SkinPose pose)
    {
        var key = new SkinKey(pose.Source, pose.Attributes, pose.Bones.Length);
        if (!_bindings.TryGetValue(key, out var shared))
            _bindings.Add(key, shared = new SkinBinding(_device, key, pose));
        shared.Users++;
        return shared;
    }

    void ReleaseBinding(SkinBinding shared)
    {
        if (--shared.Users != 0) return;
        _bindings.Remove(shared.Key);
        shared.Dispose();
    }

    static ShaderResourceViewDescription View(int count) => new()
    {
        Format = Format.Unknown,
        ViewDimension = ShaderResourceViewDimension.Buffer,
        Buffer = new BufferShaderResourceView { NumElements = (uint)count }
    };

    sealed class SkinBinding : IDisposable
    {
        public readonly SkinKey Key;
        public int Users;
        public readonly ID3D11Buffer Vertices, Indices;
        public readonly bool HasVertexAlpha;
        public IndexSet? Medium, Distant;
        [StructLayout(LayoutKind.Sequential)]
        struct Influence
        {
            public uint A, B, C, D;
            public Vector4 Weights;
        }

        public readonly ID3D11ShaderResourceView Influences;

        public static ID3D11Buffer UploadVertices(ID3D11Device device, SkinPose pose)
        {
            var source = pose.Source.Vertices;
            var vertices = GC.AllocateUninitializedArray<Vertex>(source.Length);
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = source[i] with { Position = pose.Positions[i], Normal = pose.Normals[i] };
            return device.CreateBuffer(vertices, BindFlags.VertexBuffer, ResourceUsage.Immutable);
        }

        public SkinBinding(ID3D11Device device, SkinKey key, SkinPose pose)
        {
            Key = key;
            HasVertexAlpha = Array.Exists(pose.Source.Vertices, v => v.Color.W < 1f);
            int fallback = pose.Bones.Length;
            int count=pose.Positions.Length;
            var attributes=pose.Attributes;
            bool extra=attributes.ExtraWeights!=null && fallback>0;
            var influences=new Influence[checked(count*(extra?2:1))];
            Span<uint> ids=stackalloc uint[8];
            for(int i=0;i<count;i++)
            {
                Vector4 first=default,second=default;
                float sum=0;
                ids.Clear();
                if(fallback>0)
                    for(int j=0;j<(extra?8:4);j++)
                    {
                        int id=(j<4?pose.Joints:attributes.ExtraJoints)![4*i+(j&3)];
                        float weight=(j<4?pose.Weights:attributes.ExtraWeights)![i][j&3];
                        if((uint)id>=(uint)fallback || !(weight>0))continue;
                        ids[j]=(uint)id;
                        if(j<4)first[j]=weight;else second[j-4]=weight;
                        sum+=weight;
                    }
                if(sum>0){ first/=sum;second/=sum; }
                else { ids[0]=(uint)fallback;first=Vector4.UnitX; }
                // Valid palette indices are always nonnegative Int32. Signal
                // the second contiguous block using the unused high bit.
                if(second!=default)
                {
                    ids[0]|=0x80000000u;
                    influences[i+count]=new(){A=ids[4],B=ids[5],C=ids[6],D=ids[7],Weights=second};
                }
                influences[i]=new(){A=ids[0],B=ids[1],C=ids[2],D=ids[3],Weights=first};
            }

            using var joints = device.CreateBuffer(influences, BindFlags.ShaderResource,
                ResourceUsage.Immutable, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured,
                structureByteStride: (uint)Unsafe.SizeOf<Influence>());
            Influences = device.CreateShaderResourceView(joints, View(influences.Length));
            try
            {
                Vertices = UploadVertices(device, pose);
                Indices = device.CreateBuffer(pose.Source.Indices, BindFlags.IndexBuffer, ResourceUsage.Immutable);
            }
            catch { Vertices?.Dispose(); Influences.Dispose(); throw; }
        }

        public void Dispose()
        {
            if (Medium is { } mid && mid.Buffer != Indices) mid.Buffer.Dispose();
            if (Distant is { } far && far.Buffer != Indices) far.Buffer.Dispose();
            Vertices.Dispose();
            Indices.Dispose();
            Influences.Dispose();
        }
    }

    sealed class SkinStream : IDisposable
    {
        readonly ID3D11Buffer matrices;
        public readonly ID3D11ShaderResourceView Palette;
        public readonly SkinBinding Binding;
        public ID3D11ShaderResourceView Influences => Binding.Influences;

        public SkinStream(ID3D11Device device, SkinBinding binding)
        {
            Binding = binding;
            int count = binding.Key.Bones + 1;
            uint stride = (uint)Unsafe.SizeOf<Matrix4x4>();
            matrices = device.CreateBuffer(checked((uint)count * stride), BindFlags.ShaderResource,
                ResourceUsage.Dynamic, CpuAccessFlags.Write, ResourceOptionFlags.BufferStructured, stride);
            try { Palette = device.CreateShaderResourceView(matrices, View(count)); }
            catch { matrices.Dispose(); throw; }
        }

        public unsafe void Update(ID3D11DeviceContext context, SkinPose pose)
        {
            var mapped = context.Map(matrices, 0, MapMode.WriteDiscard);
            try
            {
                var data = new Span<Matrix4x4>(mapped.DataPointer.ToPointer(), pose.Bones.Length + 1);
                pose.Bones.AsSpan().CopyTo(data);
                data[^1] = pose.NodeTransform;
            }
            finally { context.Unmap(matrices, 0); }
        }

        public static void Bounds(SkinPose pose, out Vector3 center, out Vector3 extents)
        {
            // Positive normalized skin weights form a convex combination of the
            // transformed joint contributions. Their union bounds every animated
            // vertex, including vertices beyond the original bind-space AABB.
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            pose.Attributes.IncludeBounds(pose, Matrix4x4.Identity, ref min, ref max);
            center = (min+max)*.5f;
            extents = (max-min)*.5f;
        }

        public void Dispose()
        {
            Palette.Dispose();
            matrices.Dispose();
        }
    }
}
