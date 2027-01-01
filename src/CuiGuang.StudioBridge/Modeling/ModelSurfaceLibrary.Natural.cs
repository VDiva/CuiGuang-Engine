using System.Numerics;
using static System.MathF;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelSurfaceLibrary
{
    static Sample Natural(Kind kind, float u, float v) => kind switch
    {
        Kind.Walnut => NaturalWalnut(u,v),
        Kind.Oak => NaturalOak(u,v),
        Kind.Marble => NaturalMarble(u,v),
        Kind.Granite => NaturalGranite(u,v),
        Kind.Terrazzo => NaturalTerrazzo(u,v),
        Kind.Slate => NaturalSlate(u,v),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    static float NaturalRamp(float a, float b, float x)
    {
        float t = Math.Clamp((x-a)/(b-a),0,1);
        return t*t*(3-2*t);
    }

    // The saw plane cuts broad arches through the heartwood. Bend the fine
    // grain and the growth boundaries with the same coordinate field.
    static Sample NaturalWalnut(float u, float v)
    {
        float y = v + .15f*(Noise(u,v,3,3,11)-.5f) + .019f*(Noise(u,v,7,9,12)-.5f);
        float arch = Sin(PI*(y+.19f));
        float ring = 18*y + 2.25f*Cos(Tau*u)*arch*arch + .46f*Noise(u,y,4,13,13);
        float growth = .5f+.5f*Cos(Tau*ring);
        float late = growth*growth*growth;
        float bands = Noise(u,y,3,26,14);
        float fibre = Noise(u,y,12,188,15);
        float pores = NaturalRamp(.66f,.91f,Noise(u,y,59,353,16));
        float t = .16f+.49f*bands+.20f*fibre+.20f*growth-.29f*late-.125f*pores;
        var color = Vector3.Lerp(new(.26f,.19f,.17f),new(.91f,.83f,.75f),Math.Clamp(t,0,1));
        return new Sample(color,.43f+.11f*fibre+.05f*bands-.08f*late-.16f*pores,.42f+.17f*pores+.06f*bands);
    }

    // Quarter-sawn oak has elongated open vessels and lighter medullary
    // rays cutting across the much straighter longitudinal fibres.
    static Sample NaturalOak(float u, float v)
    {
        float x = u+.053f*(Noise(u,v,5,2,20)-.5f)+.007f*(Noise(u,v,12,5,21)-.5f);
        float band = .5f+.5f*Sin(Tau*(16*x+.53f*Noise(x,v,12,2,22)));
        float early = band*band;
        float fibre = Noise(x,v,256,13,23);
        float pores = (.14f+.86f*early)*NaturalRamp(.6f,.87f,Noise(x,v,339,60,24));
        float rays = NaturalRamp(.76f,.95f,Noise(x,v+.07f*Noise(u,v,6,5,25),29,168,26));
        float t = .52f+.23f*Noise(x,v,24,3,27)+.17f*fibre-.15f*early-.48f*pores+.24f*rays;
        var color = Vector3.Lerp(new(.47f,.32f,.23f),new(1,.97f,.92f),Math.Clamp(t,0,1));
        return new Sample(color,.46f+.09f*fibre-.22f*pores+.04f*rays,.51f+.22f*pores-.08f*rays);
    }

    static Sample NaturalMarble(float u, float v)
    {
        // Veins live inside polished stone. Broad cloudy halos darken the
        // colour without carving a trench into the specular surface.
        float x = u+v+.31f*Noise(u,v,3,3,30)+.086f*Noise(u,v,9,8,31)
            +.029f*Noise(u,v,26,24,32)+.009f*Noise(u,v,85,79,33);
        float y = v+.17f*Noise(u,v,4,4,34);
        float cloud = Noise(x,y,5,4,35);
        float fine = Noise(x,y,28,18,36);
        float vein = Abs(.77f*Noise(x,y,3,2,37)+.19f*cloud+.04f*fine-.51f);
        float branch = Abs(.74f*Noise(x,y,7,4,38)+.26f*fine-.48f);
        float ink = (.28f*Exp(-vein*14)+.48f*Exp(-vein*111))*(.42f+.58f*cloud)
            + .28f*Exp(-branch*90)*NaturalRamp(.32f,.78f,cloud);
        var color = new Vector3(.91f+.066f*cloud+.024f*fine)-ink*new Vector3(.82f,.74f,.66f);
        return new Sample(color,.49f+.016f*fine-.024f*ink,.17f+.06f*cloud+.08f*ink);
    }

    // Periodic nearest-seed cells. The distance margin leaves room for
    // cement around each chip. Hash wrapped IDs but measure unwrapped points.
    static (float Mineral, float Margin) NaturalCell(float u, float v, int count, int seed)
    {
        float x = u*count, y = v*count;
        int ix = (int)Floor(x), iy = (int)Floor(y);
        float first = float.MaxValue, second = float.MaxValue;
        int cx = 0, cy = 0;
        for (int j=iy-1;j<=iy+1;j++)
        for (int i=ix-1;i<=ix+1;i++)
        {
            int a = (i%count+count)%count, b = (j%count+count)%count;
            float dx = i+.12f+.76f*Hash(a,b,seed)-x;
            float dy = j+.12f+.76f*Hash(a,b,seed+1)-y;
            float d = dx*dx+dy*dy;
            if (d<first) { second=first; first=d; cx=a; cy=b; }
            else second=Min(second,d);
        }
        return (Hash(cx,cy,seed+2),Sqrt(second)-Sqrt(first));
    }

    static Sample NaturalGranite(float u, float v)
    {
        float grain = Noise(u,v,396,388,40);
        float x = u+.014f*Noise(u,v,93,97,41)+.006f*grain;
        float y = v+.014f*Noise(u,v,85,89,42);
        var (mineral,edge) = NaturalCell(x,y,58,43);
        float flake = Noise(x,y,145,126,46);
        float mica = NaturalRamp(.62f,.82f,.67f*flake+.33f*grain);
        Vector3 color = mineral switch
        {
            <.17f => new(.26f,.25f,.29f),
            <.49f => new(.71f,.68f,.68f),
            <.75f => new(.88f,.69f,.61f),
            _ => new(.99f,.97f,.96f)
        };
        color *= .73f+.16f*grain+.11f*NaturalRamp(0,.16f,edge);
        return new Sample(Vector3.Lerp(color,new(.12f),mica),.44f+.058f*grain+.053f*flake-.04f*mica,
            .26f+.16f*flake-.08f*mica);
    }

    static Sample NaturalTerrazzo(float u, float v)
    {
        float grit = Noise(u,v,329,351,50);
        float x = u+.008f*Noise(u,v,21,25,51), y = v+.009f*Noise(u,v,28,23,52);
        var (mineral,margin) = NaturalCell(x,y,15,53);
        float mask = NaturalRamp(.27f,.33f,margin);
        if (mask<1)
        {
            var small = NaturalCell(u,v,44,56);
            float chips = NaturalRamp(.32f,.49f,small.Margin);
            if (chips>mask) { mask=chips; mineral=small.Mineral; }
        }
        Vector3 color = mineral switch
        {
            <.18f => new(.21f,.22f,.24f),
            <.36f => new(.86f,.47f,.35f),
            <.51f => new(.42f,.58f,.56f),
            <.71f => new(.95f,.74f,.48f),
            _ => new(1,.99f,.98f)
        };
        var mix = Vector3.Lerp(new(.81f,.82f,.84f),color,mask)*(.94f+.06f*grit);
        return new Sample(mix,.47f+.038f*grit+.03f*mask,.43f-.16f*mask+.045f*grit);
    }

    static Sample NaturalSlate(float u, float v)
    {
        float y = v+.095f*Noise(u,v,4,5,61)+.026f*Noise(u,v,15,13,62);
        float bed = Noise(u,y,4,15,63);
        float chip = Noise(u,y,18,51,64);
        float grit = Noise(u,v,215,279,65);
        float lamina = .58f*bed+.29f*Noise(u,y,8,28,66)+.13f*chip;
        // A few fractured steps with fine parallel striations on each plane.
        float ridge = NaturalRamp(.43f,.49f,lamina)+NaturalRamp(.61f,.66f,lamina);
        float line = Noise(u,y,13,185,67);
        float shade = .28f+.17f*bed+.12f*chip+.10f*ridge+.12f*line+.09f*grit;
        var color = new Vector3(shade,shade,shade*(.93f+.07f*bed));
        return new Sample(color,.23f+.16f*bed+.11f*ridge+.12f*chip+.12f*line+.06f*grit,
            .71f+.12f*chip+.08f*grit);
    }
}
