using System.Numerics;
using System.Runtime.CompilerServices;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    const int TileColumns=16, TileRows=9, TileCount=TileColumns*TileRows;
    // One cbuffer register per two tiles, each tile has a bit per active light.
    [InlineArray(TileCount)]
    struct TileMasks { ulong first; }
    public bool EnableLightTiles { get; set; }=true;
    public bool TightLightTiles { get; set; }=true;
    public float AverageTileLights { get; private set; }
    public int OmittedLightCount=>Math.Max(0,_pendingLights.Count-MaxLocalLights);

    // A light intersects the positive half-space if the maximum signed
    // distance over its spherical sector is nonnegative. This works when
    // the near plane cuts the light, even for a narrow spotlight.
    static bool Reaches(Vector4 plane,Vector4 centre,Vector4 cone)
    {
        var n=new Vector3(plane.X,plane.Y,plane.Z);
        float side=plane.W+Vector3.Dot(n,new(centre.X,centre.Y,centre.Z));
        float support=1;
        if(cone.W>0)
        {
            float axis=Vector3.Dot(n,new(cone.X,cone.Y,cone.Z));
            if(axis<cone.W)
                support=Math.Max(0,axis*cone.W+MathF.Sqrt(Math.Max(0,(1-axis*axis)*(1-cone.W*cone.W))));
        }
        return side+centre.W*support>=-.0001f*(1+centre.W);
    }

    static void HalfSpaces(Span<Vector4> planes,Vector4 axis,Vector4 w,float guard)
    {
        for(int i=0;i<planes.Length;i++)
        {
            var plane=axis+w*(1+guard-2f*i/planes.Length);
            planes[i]=plane/Math.Max(1e-12f,new Vector3(plane.X,plane.Y,plane.Z).Length());
        }
    }

    void PrepareLightTiles(ref FrameData frame, bool enabled)
    {
        AverageTileLights=ActiveLightCount;
        if(!enabled || !EnableLightTiles || ActiveLightCount<9) return;
        int references=0;
        Span<Vector4> left=stackalloc Vector4[TileColumns], right=stackalloc Vector4[TileColumns];
        Span<Vector4> top=stackalloc Vector4[TileRows], bottom=stackalloc Vector4[TileRows];
        if(TightLightTiles)
        {
            var m=frame.ViewProjection;
            Vector4 x=new(m.M11,m.M21,m.M31,m.M41), y=new(m.M12,m.M22,m.M32,m.M42), w=new(m.M14,m.M24,m.M34,m.M44);
            HalfSpaces(left,x,w,4f/_width);
            HalfSpaces(right,-x,w,4f/_width);
            HalfSpaces(top,-y,w,4f/_height);
            HalfSpaces(bottom,y,w,4f/_height);
        }
        for(int i=0;i<ActiveLightCount;i++)
        {
            var center=frame.LocalLights[i].PositionRange;
            float range=center.W;
            // A world-space cube encloses both point and spot volumes. If its
            // projection crosses the eye plane the conservative bound is full screen.
            Vector2 min=new(float.PositiveInfinity), max=new(float.NegativeInfinity);
            for(int corner=0;corner<8;corner++)
            {
                var p=Vector4.Transform(new Vector4(
                    center.X+((corner&1)==0?-range:range),
                    center.Y+((corner&2)==0?-range:range),
                    center.Z+((corner&4)==0?-range:range),1),frame.ViewProjection);
                if(p.W<=.0001f || !float.IsFinite(p.X+p.Y+p.W))
                { min=Vector2.Zero; max=Vector2.One; break; }
                var screen=new Vector2(.5f+.5f*(p.X/p.W),.5f-.5f*(p.Y/p.W));
                min=Vector2.Min(min,screen);
                max=Vector2.Max(max,screen);
            }
            var guard=new Vector2(2f/_width,2f/_height);
            min-=guard; max+=guard;
            if(min.X>1 || max.X<0 || min.Y>1 || max.Y<0) continue;
            int x0=(int)(Math.Max(0,min.X)*TileColumns);
            int x1=Math.Min(TileColumns-1,(int)(Math.Min(1,max.X)*TileColumns));
            int y0=(int)(Math.Max(0,min.Y)*TileRows);
            int y1=Math.Min(TileRows-1,(int)(Math.Min(1,max.Y)*TileRows));
            if(TightLightTiles)
            {
                var cone=frame.LocalLights[i].AxisOuter;
                while(x0<=x1 && !Reaches(right[TileColumns-x0-1],center,cone)) x0++;
                while(x1>=x0 && !Reaches(left[x1],center,cone)) x1--;
                while(y0<=y1 && !Reaches(bottom[TileRows-y0-1],center,cone)) y0++;
                while(y1>=y0 && !Reaches(top[y1],center,cone)) y1--;
                if(x0>x1 || y0>y1) continue;
            }
            for(int y=y0;y<=y1;y++) for(int x=x0;x<=x1;x++)
                frame.TileLights[y*TileColumns+x]|=1UL<<i;
            references+=(x1-x0+1)*(y1-y0+1);
        }
        // Dense, overlapping light volumes favour the ordinary linear loop.
        if(references>=ActiveLightCount*TileCount*.70f) return;
        AverageTileLights=(float)references/TileCount;
        frame.TileScale=new((float)TileColumns/_width,(float)TileRows/_height,1,0);
    }
}
