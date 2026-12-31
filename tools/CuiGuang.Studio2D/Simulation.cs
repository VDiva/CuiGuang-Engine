namespace CuiGuang.Studio2D;

internal sealed class Simulation
{
    internal const double Step = 1d / 120;
    const double Half = 5, Height = 16;
    internal double X, Y, Vx, Vy;
    internal bool Ground, Left;
    internal readonly HashSet<int> Collected = [];
    internal int Total, Deaths;
    double pending, coyote, buffer;
    internal bool Cleared => Total > 0 && Collected.Count == Total;

    internal void Reset(Stage s)
    {
        Collected.Clear();
        Total = s.Tiles.Count(t => t == (byte)Tile.Crystal);
        Deaths = 0;
        pending = 0;
        Respawn(s);
    }

    void Respawn(Stage s)
    {
        X = (s.SpawnX + .5) * Stage.Unit;
        Y = (s.SpawnY + 1) * Stage.Unit;
        Vx = Vy = coyote = buffer = 0;
        Ground = Left = false;
    }

    internal void Tick(Stage s, double elapsed, int direction, bool jump)
    {
        if (jump) buffer = .12;
        pending += Math.Clamp(elapsed,0,.1);
        while (pending >= Step)
        {
            pending -= Step;
            coyote = Ground ? .08 : Math.Max(0, coyote - Step);
            if (buffer > 0 && coyote > 0)
            {
                Vy = -s.Jump;
                buffer = coyote = 0;
            }
            buffer = Math.Max(0, buffer-Step);
            if (direction != 0) Left = direction < 0;
            Vx += Math.Clamp(direction * 96 - Vx,-900*Step,900*Step);
            Vy = Math.Min(300, Vy + s.Gravity * Step);
            Move(s,true);
            Ground = false;
            Move(s,false);
            if (Y > Stage.H + 28)
            {
                Deaths++;
                Respawn(s);
                Collected.Clear();
            }

            int cx=(int)(X/16), cy=(int)(Y/16);
            for (int y=cy-2;y<=cy;y++)
                for(int x=cx-1;x<=cx+1;x++)
                    if (s.At(x,y) == Tile.Crystal && Math.Abs(x*16+8-X)<11 && Math.Abs(y*16+8-Y+8)<14)
                        Collected.Add(y*Stage.Columns+x);
        }
    }

    // The velocity caps keep every fixed step shorter than a single tile.
    void Move(Stage s, bool horizontal)
    {
        if (horizontal) X = Math.Clamp(X+Vx*Step, Half, Stage.W-Half);
        else
        {
            Y += Vy * Step;
            if (Y<Height) { Y=Height; Vy=0; }
        }

        int x0=(int)((X-Half)/16), x1=(int)((X+Half-.00001)/16);
        int y0=(int)((Y-Height)/16), y1=(int)((Y-.00001)/16);
        for(int y=y0;y<=y1;y++)
            for(int x=x0;x<=x1;x++)
            {
                if(!s.Solid(x,y)) continue;
                if(horizontal)
                {
                    X = Vx > 0 ? x*16-Half : (x+1)*16+Half;
                    Vx = 0;
                }
                else
                {
                    Ground = Vy > 0;
                    Y = Ground ? y*16 : (y+1)*16+Height;
                    Vy = 0;
                }
                return;
            }
    }
}
