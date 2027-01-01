using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public sealed partial class ViewHandles
    {
        // Diagnostics only. Negative axis keeps the overlay out of gizmo hit testing.
        public void NavigationOverlay(RenderFrame frame, float dpi, Vector3 origin, NavAgentComponent agent)
        {
            var vp=frame.View*frame.Projection;
            scale=new(2f/frame.Width,-2f/frame.Height);
            Vector4 Clip(Vector3 p) => Vector4.Transform(new Vector4(p,1),vp);
            Vector2 Screen(Vector4 c) => new((c.X/c.W+1)*frame.Width*.5f,(1-c.Y/c.W)*frame.Height*.5f);
            var red=new Vector4(1,.18f,.12f,1);
            if (agent.LastBlockedPosition is {} obstacle && count+24<=vertices.Length)
            {
                var hit=Clip(obstacle);
                if (hit.W>0 && hit.Z>=0 && hit.Z<=hit.W && Math.Abs(hit.X)<=hit.W && Math.Abs(hit.Y)<=hit.W)
                {
                    var point=Screen(hit);
                    var d=new Vector2(6*dpi);
                    Line(point-d,point+d,3*dpi,red,-1);
                    d.X=-d.X;
                    Line(point-d,point+d,3*dpi,red,-1);
                }
            }
            var color=agent.IsBlocked ? red : new Vector4(.12f,1,.68f,1);
            var path=agent.CurrentPath;
            var from=Clip(origin);
            for(int i=Math.Max(0,path.Count-agent.RemainingPathCount);i<path.Count && count+12<=vertices.Length;i++)
            {
                var a=from;
                var b=from=Clip(path[i]);
                // Clip at the near plane before dividing by W when the agent is behind the camera.
                if(a.Z<0 && b.Z<0 || a.Z>a.W && b.Z>b.W) continue;
                if(a.Z<0) a=Vector4.Lerp(a,b,a.Z/(a.Z-b.Z));
                if(b.Z<0) b=Vector4.Lerp(b,a,b.Z/(b.Z-a.Z));
                if(a.W<=0 || b.W<=0) continue;
                var p=Screen(a);
                var q=Screen(b);
                if(float.IsFinite(p.LengthSquared()+q.LengthSquared())) Line(p,q,2.5f*dpi,color,-1);
            }
        }
    }
}
