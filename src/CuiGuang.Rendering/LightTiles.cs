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
    public float AverageTileLights { get; private set; }
    public int OmittedLightCount=>Math.Max(0,_pendingLights.Count-MaxLocalLights);

    void PrepareLightTiles(ref FrameData frame, bool enabled)
    {
        AverageTileLights=ActiveLightCount;
        if(!enabled || !EnableLightTiles || ActiveLightCount<9) return;
        int references=0;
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
