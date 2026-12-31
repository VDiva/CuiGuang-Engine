using System.Numerics;
using CuiGuang.Core;
using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    /// <summary>Screen-space editor handles, drawn after post processing. The input
    /// layer picks the exact projected segments, including foreshortened rings.</summary>
    public sealed partial class ViewHandles
    {
        readonly Renderer renderer;
        readonly ID3D11VertexShader vs;
        readonly ID3D11PixelShader ps;
        readonly ID3D11Buffer buffer;
        // Keep the transform/outline budget independent of the orientation overlay.
        const int HandlePoints = 2048;
        readonly Vector4[] vertices = new Vector4[HandlePoints + 2048];
        readonly float[][] hits = Enumerable.Range(0,144).Select(_=>new float[5]).ToArray();
        int count, segments;
        Vector2 scale;
        public ArraySegment<float[]> Segments => new(hits,0,segments);
        public Vector3? PivotOverride { get; set; }
        public Matrix4x4? BasisOverride { get; set; }

        public void Marquee(Vector4 edges, int width, int height, float dpi)
        {
            if (count + 48 > vertices.Length) return;
            scale = new(2f / width, -2f / height);
            var a = new Vector2(edges.X * width, edges.Y * height);
            var b = new Vector2(edges.Z * width, edges.W * height);
            var c = new Vector2(b.X, a.Y);
            var d = new Vector2(a.X, b.Y);
            var ink = b.X >= a.X ? new Vector4(.18f,.62f,1,1) : new Vector4(.43f,.95f,.65f,1);
            float stroke = 1.5f * dpi;
            Line(a,c,stroke,ink,-1); Line(c,b,stroke,ink,-1);
            Line(b,d,stroke,ink,-1); Line(d,a,stroke,ink,-1);
        }

        public ViewHandles(Renderer owner)
        {
            renderer = owner;
            var device = owner._device;

            vs = owner.Own(device.CreateVertexShader(ShaderLibrary.Get("ViewHandles","VS").Span));
            ps = owner.Own(device.CreatePixelShader(ShaderLibrary.Get("ViewHandles","PS").Span));
            buffer = owner.Own(device.CreateBuffer((uint)vertices.Length*16,BindFlags.ConstantBuffer,ResourceUsage.Dynamic,CpuAccessFlags.Write));
        }

        void Point(Vector2 p,Vector4 color)
        {
            vertices[count++]=new(p*scale+new Vector2(-1,1),0,1);
            vertices[count++]=color;
        }
        void Line(Vector2 a,Vector2 b,float thickness,Vector4 color,int axis)
        {
            if (Vector2.DistanceSquared(a,b)<.01f) return;
            if (axis >= 0)
            {
                var row = hits[segments++];
                row[0]=a.X; row[1]=a.Y; row[2]=b.X; row[3]=b.Y; row[4]=axis;
            }
            var side=Vector2.Normalize(new(a.Y-b.Y,b.X-a.X))*(thickness*.5f);
            Point(a+side,color); Point(a-side,color); Point(b+side,color);
            Point(a-side,color); Point(b-side,color); Point(b+side,color);
        }

        void Outline(UiQuad quad, float thickness, Vector4 color)
        {
            for (int i=0;i<4;i++)
                if (quad.TryGetEdge(i,out var a,out var b)) Line(a,b,thickness,color,-1);
        }

        public void Prepare(RenderFrame data,string tool,int locked,UiView? ui = null,Scene? scene = null)
        {
            sceneMarkers.Clear();
            orientationCount=0;
            count=segments=0;
            if (data.Selected is not { } obj) return;
            scale=new(2f/data.Width,-2f/data.Height);
            if (scene != null && ui is {} sceneView)
            {
                foreach (var root in scene.Objects)
                {
                    // Reserve space for the selection outline and all three rotation rings.
                    if (count + (8 + hits.Length) * 12 > HandlePoints) break;
                    if (root != obj && root.Get<CanvasComponent>() != null && root.Parent?.Get<RectTransformComponent>() == null &&
                        sceneView.TryProject(root,out var canvas) && canvas.Visible)
                        Outline(canvas,1,new(.56f,.65f,.74f,1));
                }
            }
            var position = PivotOverride ?? obj.WorldPosition;
            var parent=BasisOverride ?? obj.Parent?.World ?? Matrix4x4.Identity;
            if (obj.Get<RectTransformComponent>() != null)
            {
                if (ui is not {} view || !view.TryProject(obj,out var quad)) return;
                if (quad.Visible) Outline(quad,2,new(.22f,.72f,1,1));
                if (!UiLayout.IsWorldRoot(obj) && !UiLayout.CanEditAnchors(obj)) return;
                position = quad.LocalToWorld.Translation;
                parent = quad.ParentToWorld;
            }
            if (tool=="pan") return;
            var m=data.View*data.Projection;
            var p=Vector4.Transform(new Vector4(position,1),m);
            if (p.W<=0 || p.Z<0 || p.Z>p.W || MathF.Abs(p.X)>p.W || MathF.Abs(p.Y)>p.W) return;
            var center=(new Vector2(p.X,p.Y)/p.W+new Vector2(1,-1))/scale;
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
            var target=renderer.AcquireRenderTargetView(image, out var owned);
            using var temporary = owned ? target : null;
            context.OMSetRenderTargets(target);
            try
            {
                context.VSSetConstantBuffer(4,buffer);
                context.VSSetShader(vs);
                context.PSSetShader(ps);
                context.Draw((uint)count/2,0);
            }
            finally
            {
                context.VSSetConstantBuffer(4,null!);
                context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
            }
        }
    }
}
