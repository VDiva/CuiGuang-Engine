using System.Numerics;
using System.Runtime.InteropServices;
using CuiGuang.Core;
using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    /// <summary>Order folded, translucent cloth within each material draw.</summary>
    public bool SortFabricTriangles { get; set; } = true;
    public int SortedFabricTriangles => _textileFrame==_frameNumber ? _sortedFabricTriangles : 0;
    public int SortedFabricDraws => _textileFrame==_frameNumber ? _sortedFabricDraws : 0;

    TextileStream? _textileStream;
    int _textileFrame, _sortedFabricTriangles, _sortedFabricDraws;

    static bool CanOrderTextile(in DrawCommand draw) =>
        draw.Data.Layer.Maps.Z>0 && draw.Geometry.Start==0 && draw.Geometry.PageVertices==null &&
        draw.Mesh.Skin==null && draw.Mesh.Source is { IsDeformed:true, Pose:null } mesh &&
        draw.Geometry.Count==mesh.Indices.Length && draw.Geometry.Count>=6 && draw.Geometry.Count%3==0;

    unsafe void OrderTextiles(RenderFrame frame)
    {
        _textileFrame=_frameNumber;
        _sortedFabricTriangles=_sortedFabricDraws=0;
        if (!SortFabricTriangles || frame.Wireframe || _captureOnly) return;
        var draws=CollectionsMarshal.AsSpan(_transparent);
        int total=0;
        foreach(ref readonly var draw in draws)
            if(CanOrderTextile(draw)) total=checked(total+(int)draw.Geometry.Count);
        if(total==0) return;

        // One upload per view. Shadow, motion, water mirror and LOD commands
        // keep the immutable, authored indices and their original draw ranges.
        var stream=_textileStream??=Own(new TextileStream());
        stream.Reserve(_device,total);
        int written=0;
        foreach(ref var draw in draws)
        {
            if(!CanOrderTextile(draw)) continue;
            var mesh=draw.Mesh.Source;
            if(!stream.Sort(mesh.FrameVertices,mesh.Indices,draw.Data.World*frame.View,written)) continue;
            draw=draw with { Geometry=new IndexSet(stream.Buffer!,draw.Geometry.Count,(uint)written) };
            written+=mesh.Indices.Length;
            _sortedFabricDraws++;
        }
        if(written==0) return;
        var mapped=_context.Map(stream.Buffer!,0,MapMode.WriteDiscard);
        try { stream.Order.AsSpan(0,written).CopyTo(new Span<int>(mapped.DataPointer.ToPointer(),written)); }
        finally { _context.Unmap(stream.Buffer!,0); }
        _sortedFabricTriangles=written/3;
    }

    sealed class TextileStream : IDisposable
    {
        const int Bins=256;
        public ID3D11Buffer? Buffer { get; private set; }
        public int[] Order { get; private set; }=[];
        float[] depths=[],centers=[];
        byte[] bucket=[];

        public void Reserve(ID3D11Device device,int count)
        {
            if(count<=Order.Length) return;
            int size=Math.Max(count,Order.Length*2);
            var order=new int[size];
            var replacement=device.CreateBuffer(checked((uint)size*sizeof(int)),BindFlags.IndexBuffer,
                ResourceUsage.Dynamic,CpuAccessFlags.Write);
            Buffer?.Dispose();
            Buffer=replacement;
            Order=order;
        }

        // Camera looks down -Z. A smaller view-space Z comes first. Translation
        // and the common centroid factor of 1/3 cancel when normalizing the range.
        public bool Sort(Vertex[] vertices,int[] indices,Matrix4x4 modelView,int offset)
        {
            if(depths.Length<vertices.Length) depths=new float[Math.Max(vertices.Length,depths.Length*2)];
            int n=indices.Length/3;
            if(centers.Length<n)
            {
                centers=new float[Math.Max(n,centers.Length*2)];
                bucket=new byte[centers.Length];
            }
            var axis=new Vector3(modelView.M13,modelView.M23,modelView.M33);
            var z=depths;
            for(int i=0;i<vertices.Length;i++) z[i]=Vector3.Dot(vertices[i].Position,axis);
            float lo=float.PositiveInfinity,hi=float.NegativeInfinity;
            bool ordered=true;
            for(int t=0,j=0;t<n;t++,j+=3)
            {
                int a=indices[j],b=indices[j+1],c=indices[j+2];
                if((uint)a>=vertices.Length || (uint)b>=vertices.Length || (uint)c>=vertices.Length) return false;
                float d=z[a]+z[b]+z[c];
                if(d<hi) ordered=false;
                lo=MathF.Min(lo,d);
                hi=MathF.Max(hi,d);
                centers[t]=d;
            }
            float span=hi-lo;
            if(ordered || !float.IsFinite(span) || span<.00003f) return false;
            Span<int> starts=stackalloc int[Bins];
            starts.Clear();
            float scale=(Bins-1)/span;
            int last=-1;
            bool changed=false;
            for(int t=0;t<n;t++)
            {
                int p=Math.Clamp((int)((centers[t]-lo)*scale),0,Bins-1);
                starts[p]+=3;
                bucket[t]=(byte)p;
                if(p<last) changed=true;
                last=p;
            }
            if(!changed) return false;
            for(int i=0;i<Bins;i++)
            {
                int count=starts[i];
                starts[i]=offset;
                offset+=count;
            }
            // Forward scatter preserves the mesh order of equal-depth faces
            // and the winding of every triangle, including two-sided lace.
            var output=Order;
            for(int t=0,j=0;t<n;t++,j+=3)
            {
                int p=bucket[t],k=starts[p];
                output[k]=indices[j];
                output[k+1]=indices[j+1];
                output[k+2]=indices[j+2];
                starts[p]=k+3;
            }
            return true;
        }

        public void Dispose() => Buffer?.Dispose();
    }
}
