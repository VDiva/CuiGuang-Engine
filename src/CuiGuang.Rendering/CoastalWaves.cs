using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

internal sealed partial class WaterPatch
{
    // Both channels store a fraction of incident amplitude lost, so a zero
    // border or a missing map means ordinary offshore waves. R is bottom
    // attenuation, G is shelter propagated along the dominant wave heading.
    internal Vector2[] Shore { get; private set; } = [];
    internal int ShoreVersion { get; private set; }
    internal bool HasShore { get; private set; }
    float[] bed = [], obstruction = [];
    Vector2[] propagation = [];
    bool touchesBottom;

    WaterObstacles? runup;
    float[] upperLevels=[];
    byte[] upperSolid=[];
    float[]? surveyedLevels;
    float reach;

    // The still-water contour can be several metres seaward of the real
    // impact face. A second slice finds rock and masonry exposed to high
    // crests. Its bed also records how much sand a crest must overtop.
    bool SurveyRunup(Scene scene,GameObject owner,float amplitude)
    {
        float lift=Math.Min(.5f,amplitude*.42f);
        if (runup==null || surveyedLevels!=levels || reach!=lift)
        {
            runup ??= new();
            if (upperSolid.Length==0) upperSolid=new byte[Count];
            upperLevels=new float[Count];
            for (int i=0;i<Count;i++) upperLevels[i]=levels[i]+lift;
            surveyedLevels=levels;
            reach=lift;
        }
        runup.Rasterize(scene,owner,Origin,Cell,Size,upperLevels,upperSolid);
        var top=obstacles.Top;
        for(int i=0;i<Count;i++)
        {
            if (upperSolid[i]!=0)
            {
                solid[i]=1;
                top[i]=Math.Max(top[i],runup.Top[i]);
            }
            else if (runup.Bed[i]>levels[i] && top[i]<upperLevels[i])
            {
                // A low lip is allowed to flood. Retain the actual floor
                // height so dry sand cannot launch spray between crests.
                top[i]=runup.Bed[i];
                if(!float.IsFinite(obstacles.Bed[i]) && top[i]-levels[i]<.5f*lift) solid[i]=0;
            }
        }
        return solid.AsSpan().Contains((byte)1);
    }

    void UpdateCoast(Vector2 heading, float amplitude, float wavelength, bool occupied, bool invalidate)
    {
        if (amplitude<=0)
        {
            HasShore=false;
            return;
        }
        var floor=obstacles.Bed;
        if (!bed.AsSpan().SequenceEqual(floor))
        {
            bed = bed.Length==0 ? new float[Count] : bed;
            floor.CopyTo(bed,0);
            touchesBottom=bed.AsSpan().IndexOfAnyExcept(float.NegativeInfinity)>=0;
            invalidate=true;
        }
        HasShore=occupied || touchesBottom;
        if (!HasShore) return;
        if (Shore.Length==0)
        {
            Shore=new Vector2[Count];
            propagation=new Vector2[Count];
            obstruction=new float[Count];
            invalidate=true;
        }

        // A rising rock or floating hull can change freeboard even while
        // occupying the very same cells. Quantise the submerged edge response.
        for (int i=0;i<Count;i++)
        {
            float block=solid[i]==0 ? 0 : Math.Clamp((obstacles.Top[i]-levels[i])/amplitude,.18f,1);
            if (Math.Abs(block-obstruction[i])>.03f) { obstruction[i]=block; invalidate=true; }
        }
        if (!invalidate) return;
        ShoreVersion++;
        float depthScale=Math.Min(1.25f,Math.Max(.06f,amplitude*1.2f));
        bool xMajor=Math.Abs(heading.X)>Math.Abs(heading.Y);
        float major=xMajor ? heading.X : heading.Y, minor=xMajor ? heading.Y : heading.X;
        int forward=(xMajor ? 1 : Size)*Math.Sign(major);
        int side=xMajor ? Size : 1, neighbor=side*Math.Sign(minor);
        float mix=Math.Abs(minor/major);
        float transmission=MathF.Exp(-Cell/(Math.Abs(major)*Math.Clamp(wavelength*.59f,1,9)));
        // One upwind sweep traces the incident wave back toward open water.
        // Lateral diffusion lets energy wrap around corners, with a longer,
        // calmer wake behind a wide breakwater than behind a narrow piling.
        for (int row=0;row<Size;row++)
        {
            int start=(major>0 ? row : Size-1-row)*Math.Abs(forward);
            for (int col=0;col<Size;col++)
            {
                int i=start+col*side;
                float shade=0;
                if(row!=0 && col>0 && col<Size-1)
                {
                    int p=i-forward;
                    shade=transmission*(.88f*((1-mix)*propagation[p].Y+mix*propagation[p-neighbor].Y)
                        +.06f*(propagation[p+side].Y+propagation[p-side].Y));
                }
                float depth=levels[i]-bed[i];
                float shoal=depth>=0 && depth<3 && solid[i]==0 ? MathF.Exp(-depth/depthScale) : 0;
                // Retain a travelling swash on a gently inclining beach.
                // A flat submerged shelf still damps the entire crest.
                if(shoal>0 && row!=0 && col>0 && row<Size-1 && col<Size-1)
                {
                    var h=runup!.Bed;
                    float slope=Math.Max(Math.Abs(h[i-1]-h[i+1]),Math.Abs(h[i-Size]-h[i+Size]))/(2*Cell);
                    if(float.IsFinite(slope))
                        shoal*=1-.78f*Math.Clamp((slope-.015f)/.06f,0,1)*Math.Clamp((.52f-slope)/.26f,0,1);
                }
                propagation[i]=new(shoal,Math.Max(.96f*obstruction[i],shade));
            }
        }
        // Avoid discontinuities and folds where a horizontally displaced
        // vertex crosses a one-cell vertical edge.
        for (int i=0;i<Count;i++)
        {
            int x=i%Size, z=i/Size;
            if (x<2 || x>=Size-2 || z<2 || z>=Size-2) { Shore[i]=default; continue; }
            Shore[i]=(.36f*propagation[i]+.115f*(propagation[i+1]+propagation[i-1]+propagation[i+Size]+propagation[i-Size])
                +.045f*(propagation[i+2]+propagation[i-2]+propagation[i+2*Size]+propagation[i-2*Size]));
        }
    }

    float WaveScale(int i, float interaction)
    {
        if (!HasShore) return 1;
        var loss=Shore[i]*Math.Min(1,interaction);
        return (1-loss.X)*(1-loss.Y);
    }
}
