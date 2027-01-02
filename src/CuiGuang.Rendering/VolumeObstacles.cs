using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

// Each solver keeps its own domain-space occupancy cache. GPU kernels access one bit per cell.
internal sealed class VolumeObstacles
{
    readonly record struct Binding(byte[] Cells, Matrix4x4 ToLocal, Vector3 Origin, float Voxel, float Bias);
    readonly List<Binding> previous=[];
    readonly List<(MeshDistanceFieldComponent Field,Binding Key)> active=[];
    uint[] bits=[];
    bool occupied;
    public bool Fill(Scene scene,Matrix4x4 domain,int n,Span<uint> destination)
    {
        active.Clear();
        bool changed=false;
        foreach(var o in scene.Objects)
        {
            if(o.Get<MeshDistanceFieldComponent>() is not {Ready:true} field || !o.ActiveInHierarchy ||
               !Matrix4x4.Invert(o.World,out var inv))continue;
            var matrix=domain*inv;
            var centre=matrix.Translation;
            var span=.5f*(Vector3.Abs(Vector3.TransformNormal(Vector3.UnitX,matrix))+
                Vector3.Abs(Vector3.TransformNormal(Vector3.UnitY,matrix))+Vector3.Abs(Vector3.TransformNormal(Vector3.UnitZ,matrix)));
            var hi=field.Minimum+new Vector3(field.Side*field.Voxel);
            if(centre.X+span.X<field.Minimum.X ||
                centre.Y+span.Y<field.Minimum.Y||centre.Z+span.Z<field.Minimum.Z)continue;
            if(centre.X-span.X>hi.X||centre.Y-span.Y>hi.Y||centre.Z-span.Z>hi.Z)continue;
            float bias=field.Voxel*.77f+Math.Max(0,field.Margin);
            var key=new Binding(field.Cells,matrix,field.Minimum,field.Voxel,bias);
            if(previous.Count<=active.Count || previous[active.Count]!=key)changed=true;
            active.Add((field,key));
        }
        if(active.Count==0){previous.Clear();destination.Clear();return false;}
        if(changed || previous.Count!=active.Count || bits.Length!=destination.Length)
        {
            if(bits.Length!=destination.Length)bits=new uint[destination.Length];else Array.Clear(bits);
            previous.Clear();occupied=false;
            foreach(var (field,key) in active){
                previous.Add(key);
                for(int i=0;i<n*n*n;i++){
                    var p=(new Vector3(i%n,i/n%n,i/(n*n))+new Vector3(.5f))/n-new Vector3(.5f);
                    if(field.Distance(Vector3.Transform(p,key.ToLocal))>key.Bias)continue;
                    bits[i>>5]|=1u<<(i&31);occupied=true;
                }
            }
        }
        bits.AsSpan().CopyTo(destination);
        return occupied;
    }
}
