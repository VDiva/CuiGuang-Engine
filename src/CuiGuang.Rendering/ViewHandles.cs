using System.Numerics;
using CuiGuang.Core;
using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    /// <summary>Screen-space editor handles, drawn after post processing. The input
    /// layer picks the exact projected segments, including foreshortened rings.</summary>
    public sealed class ViewHandles
    {
        readonly Renderer renderer;
        readonly ID3D11VertexShader vs;
        readonly ID3D11PixelShader ps;
        readonly ID3D11Buffer buffer;
        readonly Vector4[] vertices = new Vector4[2048];
        readonly float[][] hits = Enumerable.Range(0,144).Select(_=>new float[5]).ToArray();
        int count, segments;
        Vector2 scale;
        public ArraySegment<float[]> Segments => new(hits,0,segments);

        public ViewHandles(Renderer owner)
        {
            renderer = owner;
            var device = owner._device;

            vs = owner.Own(device.CreateVertexShader(ShaderLibrary.Get("ViewHandles","VS").Span));
            ps = owner.Own(device.CreatePixelShader(ShaderLibrary.Get("ViewHandles","PS").Span));
            buffer = owner.Own(device.CreateBuffer(2048*16,BindFlags.ConstantBuffer,ResourceUsage.Dynamic,CpuAccessFlags.Write));
        }

        void Point(Vector2 p,Vector4 color)
        {
            vertices[count++]=new(p*scale+new Vector2(-1,1),0,1);
            vertices[count++]=color;
        }
        void Line(Vector2 a,Vector2 b,float thickness,Vector4 color,int axis)
        {
            if (Vector2.DistanceSquared(a,b)<.01f) return;
            var row = hits[segments++];
            row[0]=a.X; row[1]=a.Y; row[2]=b.X; row[3]=b.Y; row[4]=axis;
            var side=Vector2.Normalize(new(a.Y-b.Y,b.X-a.X))*(thickness*.5f);
            Point(a+side,color); Point(a-side,color); Point(b+side,color);
            Point(a-side,color); Point(b-side,color); Point(b+side,color);
        }

        public void Prepare(RenderFrame data,string tool,int locked)
        {
            count=segments=0;
            if (data.Selected is not { } obj) return;
            scale=new(2f/data.Width,-2f/data.Height);
            if (UiLayout.TryResolve(obj,data.Width,data.Height,out var box))
            {
                if (!box.Visible || !obj.ActiveInHierarchy) return;
                var a = new Vector2(box.X,box.Y);
                var b = a + new Vector2(box.Width,0);
                var c = b + new Vector2(0,box.Height);
                var d = new Vector2(a.X,c.Y);
                var color = new Vector4(.22f,.72f,1,1);
                Line(a,b,2,color,0); Line(b,c,2,color,0);
                Line(c,d,2,color,0); Line(d,a,2,color,0);
                segments=0; // The screen-space border is never a 3D transform handle.
                return;
            }
            if (tool=="pan") return;
            var m=data.View*data.Projection;
            var p=Vector4.Transform(new Vector4(obj.WorldPosition,1),m);
            if (p.W<=0 || p.Z<0 || p.Z>p.W || MathF.Abs(p.X)>p.W || MathF.Abs(p.Y)>p.W) return;
            var center=(new Vector2(p.X,p.Y)/p.W+new Vector2(1,-1))/scale;
            var parent=obj.Parent?.World ?? Matrix4x4.Identity;
            Span<Vector2> dirs = stackalloc Vector2[3];
            for (int i=0;i<3;i++)
            {
                Vector3 axis = i == 0 ? Vector3.UnitX : i == 1 ? Vector3.UnitY : Vector3.UnitZ;
                var worldAxis=Vector3.TransformNormal(axis,parent);
                if (worldAxis.LengthSquared()<1e-10f) {dirs[i]=default;continue;}
                var view=Vector3.TransformNormal(Vector3.Normalize(worldAxis),data.View);
                dirs[i]=new(view.X,-view.Y);
            }
            for (int i=2;i>=0;i--)
            {
                Vector4 color = i==locked ? new(1,.83f,.2f,1) : i switch
                { 0=>new(.99f,.25f,.24f,1),1=>new(.39f,.9f,.32f,1),_=>new(.22f,.61f,1,1) };
                if (tool=="rotate")
                {
                    var a=dirs[(i+1)%3]*64;
                    var b=dirs[(i+2)%3]*64;
                    var last=center+a;
                    for(int k=1;k<=48;k++)
                    {
                        var (s,c)=MathF.SinCos(k*MathF.Tau/48);
                        var next=center+a*c+b*s;
                        Line(last,next,2.5f,color,i);
                        last=next;
                    }
                    continue;
                }
                var d=dirs[i];
                if (d.LengthSquared()<.012f) continue;
                var delta=Vector2.Normalize(d);
                var tip=center+d*86;
                var side=new Vector2(-delta.Y,delta.X)*5;
                Line(center,tip,3,color,i);
                if (tool=="scale")
                {
                    var dx=new Vector2(5,0);
                    var dy=new Vector2(0,5);
                    Point(tip-dx-dy,color); Point(tip+dx-dy,color); Point(tip-dx+dy,color);
                    Point(tip+dx-dy,color); Point(tip+dx+dy,color); Point(tip-dx+dy,color);
                }
                else
                {
                    var tail=tip-delta*14;
                    Point(tip,color); Point(tail+side,color); Point(tail-side,color);
                }
            }
        }

        public unsafe void Draw(ID3D11Texture2D image)
        {
            if (count==0) return;
            var context=renderer._context;
            var mapped=context.Map(buffer,0,MapMode.WriteDiscard);
            try { vertices.AsSpan(0,count).CopyTo(new Span<Vector4>(mapped.DataPointer.ToPointer(),count)); }
            finally { context.Unmap(buffer,0); }
            using var target=renderer._device.CreateRenderTargetView(image);
            context.OMSetRenderTargets(target);
            try
            {
                context.VSSetConstantBuffer(4,buffer);
                context.VSSetShader(vs);
                context.PSSetShader(ps);
                context.Draw((uint)count/2,0);
            }
            finally { context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>()); }
        }
    }
}
