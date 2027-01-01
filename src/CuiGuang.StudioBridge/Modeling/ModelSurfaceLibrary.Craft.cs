using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelSurfaceLibrary
{
    static float CraftWrap(float x) => x - MathF.Floor(x);

    static float CraftRamp(float x, float low, float high)
    {
        float t = Math.Clamp((x-low)/(high-low), 0, 1);
        return t*t*(3-2*t);
    }

    static Sample Craft(Kind kind, float u, float v) => kind switch
    {
        Kind.Brushed => CraftBrushed(u,v),
        Kind.Hammered => CraftHammered(u,v),
        Kind.Rust => CraftRust(u,v),
        Kind.Carbon or Kind.Denim or Kind.Twill => CraftWeave(kind,u,v),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    static Sample CraftBrushed(float u, float v)
    {
        float y = CraftWrap(v + .002f*Noise(u,v,3,9,5));
        float band = Noise(u,y,2,28,11);
        float grain = Noise(u,y,8,250,12);
        float scratches = CraftRamp(Noise(u,y,4,373,13),.68f,.92f);
        float dust = Noise(u,v,93,401,14);
        float brightness = .69f + .09f*band + .15f*grain + .07f*dust - .14f*scratches;
        return new(new Vector3(brightness), .32f + .16f*grain + .04f*dust - .11f*scratches,
            .21f + .09f*band + .11f*grain + .12f*scratches, .99f);
    }

    static Sample CraftHammered(float u, float v)
    {
        // Adjacent hammer strikes meet on a raised lip. Wrap only the cell
        // identity so the nearest strike can lie beyond the edge of the tile.
        const int cells = 10;
        float x = u*cells + .18f*Noise(u,v,14,14,41) + .04f*Noise(u,v,31,33,47);
        float y = v*cells + .18f*Noise(u,v,14,14,42) + .04f*Noise(u,v,33,31,48);
        int ix = (int)x, iy = (int)y;
        float nearest = 4, second = 4, strike = 0;
        for (int j = iy-1; j <= iy+1; ++j)
        for (int i = ix-1; i <= ix+1; ++i)
        {
            int a = (i+cells)%cells, b = (j+cells)%cells;
            float dx = x-i-.2f-.6f*Hash(a,b,43), dy = y-j-.2f-.6f*Hash(a,b,44);
            float d = dx*dx + dy*dy;
            if (d < nearest)
            {
                second = nearest;
                nearest = d;
                strike = Hash(a,b,45);
            }
            else second = MathF.Min(second,d);
        }
        float edge = 1-CraftRamp(second-nearest,0,.33f);
        float bowl = 1-MathF.Exp(-2.7f*nearest);
        float grain = Noise(u,v,157,157,46);
        float polish = float.Lerp(.2f+.6f*strike,.68f,edge);
        float tone = .65f + .13f*polish + .13f*bowl + .04f*edge + .05f*grain;
        return new(new(tone,tone*(.88f+.12f*polish),tone*(.81f+.18f*polish)),
            .09f + .7f*bowl + .12f*edge + .04f*grain, .39f-.15f*polish-.05f*edge+.05f*grain, .97f);
    }

    static Sample CraftRust(float u, float v)
    {
        float grain = Noise(u,v,212,212,37);
        float specks = Noise(u,v,89,89,36);
        float field = .43f*Noise(u,v,4,5,32) + .24f*Noise(u,v,10,11,33)
            + .16f*Noise(u,v,26,26,34) + .11f*specks + .06f*grain;
        float oxide = CraftRamp(field,.445f,.495f);
        float scale = CraftRamp(field,.48f,.57f);
        float pits = CraftRamp(.66f*specks+.34f*grain,.65f,.86f);
        float wear = Noise(u,v,6,136,35);
        var steel = new Vector3(.52f,.66f,.91f)*(.69f+.19f*wear+.12f*grain);
        var rust = Vector3.Lerp(new(.30f,.135f,.08f),new(1,.68f,.29f),
            scale*(.42f+.34f*grain+.24f*Noise(u,v,17,18,38)));
        var color = Vector3.Lerp(steel,rust,oxide)*(1-.45f*pits);
        return new(color, .30f + .055f*wear + .09f*grain - .13f*oxide + .44f*scale - .15f*pits,
            float.Lerp(.28f+.18f*wear,.76f+.2f*grain,oxide), .95f*(1-oxide));
    }

    static Sample CraftWeave(Kind kind, float u, float v)
    {
        bool resin = kind == Kind.Carbon, denim = kind == Kind.Denim;
        int count = resin ? 16 : 64;
        float x = (denim ? 80 : count)*u, y = count*v;
        if (!resin)
        {
            x += .47f*Noise(u,v,34,17,51);
            y += .47f*Noise(u,v,17,34,52);
        }
        // Denim uses three warp floats over one pick. Mirror the wool draft
        // every eight threads to turn the 2/2 twill into a herringbone.
        if (kind == Kind.Twill && ((int)x & 8) != 0) x = 16-x%16;
        int phase = ((int)x+(int)y)&3;
        int over = denim ? 3 : 2;
        bool warp = phase < over;
        float across = CraftWrap(warp ? x : y);
        float along = warp ? (phase+CraftWrap(y))/over : (phase-over+CraftWrap(x))/(4-over);
        float arch = MathF.Pow(MathF.Max(0,MathF.Sin(MathF.PI*across)*MathF.Sin(MathF.PI*along)),.36f);
        float grain = Noise(u,v,312,312,54);
        float filament = .5f+.5f*MathF.Cos(MathF.Tau*((resin ? 9 : 2)*across + along + .13f*grain));
        if (resin)
        {
            float tow = (warp ? .74f : .48f)*(.26f+.50f*arch+.18f*filament+.06f*grain);
            return new(new Vector3(tow),.17f+.36f*arch+.06f*filament, .21f+.08f*(1-arch)+.04f*filament);
        }
        float slub = warp ? Noise(u,v,155,16,56) : Noise(u,v,16,155,57);
        float fiber = .28f*slub + .56f*grain + .16f*filament;
        Vector3 dye;
        if (denim)
        {
            float fade = warp ? .28f*CraftRamp(grain,.57f,.94f) : .35f+.65f*slub;
            dye = Vector3.Lerp(new(.27f,.47f,.73f),new(.98f,.98f,.94f),fade);
        }
        else dye = warp ? new(.99f,.95f,.9f) : new(.72f,.64f,.6f);
        return new(dye*(.42f+.24f*arch+.34f*fiber), .13f+.45f*arch+.32f*fiber, .79f+.17f*fiber);
    }
}
