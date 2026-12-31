using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public sealed partial class ViewHandles
    {
        public void TileOverlay(RenderFrame frame, float dpi, Matrix4x4 world, TilemapComponent map,
            (int X,int Y)? cursor, (int X,int Y)? start, string tool)
        {
            var vp = Matrix4x4.CreateScale(map.TileSize) * world * frame.View * frame.Projection;
            scale = new(2f/frame.Width,-2f/frame.Height);
            bool Project(float x,float y,out Vector2 p)
            {
                var clip = Vector4.Transform(new Vector4(x,y,0,1),vp);
                p=default;
                if (clip.W <= 0 || clip.Z < 0 || clip.Z > clip.W) return false;
                p = new((clip.X/clip.W+1)*frame.Width*.5f, (1-clip.Y/clip.W)*frame.Height*.5f);
                return float.IsFinite(p.LengthSquared());
            }
            void Edge(float x1,float y1,float x2,float y2,Vector4 color,float pen=1)
            {
                if (count+12 > vertices.Length || !Project(x1,y1,out var p) || !Project(x2,y2,out var q)) return;
                if (Math.Max(p.X,q.X)<0 || Math.Max(p.Y,q.Y)<0 || Math.Min(p.X,q.X)>frame.Width || Math.Min(p.Y,q.Y)>frame.Height) return;
                Line(p,q,dpi*pen,color,-1);
            }
            void Rectangle(float l,float b,float r,float t,Vector4 ink,float pen)
            {
                Edge(l,b,r,b,ink,pen); Edge(l,t,r,t,ink,pen);
                Edge(l,b,l,t,ink,pen); Edge(r,b,r,t,ink,pen);
            }
            if (cursor is {} c)
            {
                var origin = tool == "rect" && start.HasValue ? start.Value : c;
                var ink = tool=="erase" ? new Vector4(1,.27f,.18f,1) : new Vector4(.4f,.95f,1,1);
                Rectangle(Math.Min(c.X,origin.X),Math.Min(c.Y,origin.Y),
                    Math.Max(c.X,origin.X)+1,Math.Max(c.Y,origin.Y)+1,ink,3);
            }
            Rectangle(0,0,map.Width,map.Height,new(.25f,.65f,.92f,1),1.6f);
            var grid = new Vector4(.3f,.64f,.86f,.4f);
            int step = Math.Max(1,(map.Width+map.Height+105)/106);
            for (int x=step;x<map.Width;x+=step) Edge(x,0,x,map.Height,grid);
            for (int y=step;y<map.Height;y+=step) Edge(0,y,map.Width,y,grid);
            if ((uint)map.SolidLayer >= map.Layers) return;
            foreach(var (center,size) in map.SolidRuns())
            {
                if (count+48 > vertices.Length) break;
                var a = center - size*.5f + new Vector2(.06f);
                var b = center + size*.5f - new Vector2(.06f);
                Rectangle(a.X,a.Y,b.X,b.Y,new(.95f,.69f,.18f,.85f),1.5f);
            }
        }
    }
}
