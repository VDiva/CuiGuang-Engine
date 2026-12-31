using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public sealed partial class ViewHandles
    {
        // Draw after post-processing so control points stay legible through tall
        // trees. These segments must never be returned as transform handles.
        public void WorldBrushOverlay(RenderFrame frame, float dpi, Matrix4x4 world, WorldPlan plan,
            Vector2? cursor, float radius, Vector4 ink, IReadOnlyList<Vector2>? knots, WorldBlock? block)
        {
            var vp = world * frame.View * frame.Projection;
            scale = new(2f/frame.Width,-2f/frame.Height);
            bool Project(Vector3 p, out Vector2 screen)
            {
                Vector4 clip = Vector4.Transform(new Vector4(p,1), vp);
                screen = default;
                if (clip.W <= 0 || clip.Z < 0 || clip.Z > clip.W) return false;
                screen = new((clip.X/clip.W+1)*frame.Width*.5f, (1-clip.Y/clip.W)*frame.Height*.5f);
                return float.IsFinite(screen.LengthSquared());
            }
            void Edge(Vector3 a, Vector3 b, Vector4 color, float thickness = 1.7f)
            {
                if (count+12 <= vertices.Length && Project(a,out var p) && Project(b,out var q))
                    Line(p,q,thickness*dpi,color,-1);
            }
            void Cross(Vector2 p, float size, Vector4 color, float thickness)
            {
                if (count+24 > vertices.Length || !Project(plan.Point(p), out var c)) return;
                var x = Vector2.UnitX*(dpi*size);
                var y = Vector2.UnitY*(dpi*size);
                Line(c-x,c+x,dpi*thickness,color,-1);
                Line(c-y,c+y,dpi*thickness,color,-1);
            }
            if (cursor is {} center)
            {
                Cross(center,7,new(.04f,.04f,.04f,1),4);
                Cross(center,6,ink,2);
                if (radius > 0)
                {
                    Vector3 Tip(int i)
                    {
                        float a = i * (MathF.Tau/64);
                        var p = center + new Vector2(MathF.Cos(a),MathF.Sin(a))*radius;
                        return plan.Point(Vector2.Clamp(p,new(-WorldPlan.Half),new(WorldPlan.Half)),.035f);
                    }
                    var start = Tip(0);
                    for (int i=1;i<=64;i++)
                    {
                        var end = Tip(i);
                        Edge(start,end,new(.04f,.04f,.04f,1),3.5f);
                        Edge(start,end,ink);
                        start = end;
                    }
                }
            }
            if (block != null)
            {
                var pose = Matrix4x4.CreateRotationY(block.Yaw*GameObject.Rad) *
                    Matrix4x4.CreateTranslation(plan.Point(block.At));
                Vector3 Corner(int i, float h) => Vector3.Transform(
                    new Vector3(i%4 is 1 or 2 ? .5f : -.5f,h,i%4 >= 2 ? .5f : -.5f)*block.Size, pose);
                for (int i=0;i<4;i++)
                {
                    Edge(Corner(i,0), Corner(i+1,0),ink);
                    Edge(Corner(i,1), Corner(i+1,1),ink);
                    Edge(Corner(i,0), Corner(i,1),ink);
                }
            }
            if (knots is not { Count: > 0 }) return;
            // Reserve room for the path even at the 96 point authoring limit.
            int budget = Math.Clamp((vertices.Length-count)/12 - 2*knots.Count, 32, 125);
            var samples = WorldPlan.PathSamples([..knots]);
            int n = Math.Min(samples.Length-1,budget);
            for (int i=0;i<n;i++)
                Edge(plan.Point(samples[i*(samples.Length-1)/n]), plan.Point(samples[(i+1)*(samples.Length-1)/n]), ink,2.4f);
            for (int i=knots.Count-1;i>=0;i--)
                Cross(knots[i],4,i==knots.Count-1 ? new(1,.74f,.22f,1) : Vector4.One,3);
            if (cursor is {} next && next!=knots[^1])
            {
                for (int i=0;i<16;i+=2)
                    Edge(plan.Point(Vector2.Lerp(knots[^1],next,i/16f)),
                        plan.Point(Vector2.Lerp(knots[^1],next,(i+1)/16f)),ink,1.2f);
            }
        }
    }
}
