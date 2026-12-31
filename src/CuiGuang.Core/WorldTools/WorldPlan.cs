using System.Numerics;

namespace CuiGuang.Core;

public enum GroundTool { Raise, Lower, Smooth, Level, Turf, Sand, Stone, Snow }
public enum Foliage { Fir, Grass }
public enum LineKind { Road, River, Fence, Patrol }
public enum BlockKind { Wall, Stairs, Room, Cabin }
public sealed record Plant(Foliage Kind, Vector2 At, float Scale, float Yaw);
public sealed record WorldBlock(BlockKind Kind, Vector2 At, Vector3 Size, float Yaw, int Steps = 8);
public sealed record WorldLine(LineKind Kind, Vector2[] Nodes, float Width, float Speed = 3);

/// <summary>Local X/Z in metres. Height interpolation matches the actual triangle split in the mesh.</summary>
public sealed class WorldPlan
{
    public const int N = 97;
    public const float Half = 24, Step = Half * 2 / (N - 1);
    public float[] Heights { get; set; } = new float[N * N];
    public Vector4[] Layers { get; set; } = Enumerable.Repeat(Vector4.UnitX, N * N).ToArray();
    public List<Plant> Plants { get; set; } = [];
    public List<WorldBlock> Blocks { get; set; } = [];
    public List<WorldLine> Lines { get; set; } = [];
    public int Seed { get; set; } = 73;
    public bool IncludeTerrain { get; set; } = true;
    public WorldPlan Copy() => new()
    {
        Heights = (float[])Heights.Clone(), Layers = (Vector4[])Layers.Clone(),
        Seed = Seed, IncludeTerrain = IncludeTerrain, Plants = [.. Plants], Blocks = [.. Blocks],
        Lines = Lines.Select(l => l with { Nodes = [.. l.Nodes] }).ToList()
    };
    public static Vector2 At(int x, int z) => new(x * Step - Half, z * Step - Half);

    public void Validate()
    {
        static bool OnMap(Vector2 p) => Math.Max(Math.Abs(p.X), Math.Abs(p.Y)) <= Half;
        if (Heights?.Length != N*N || Layers?.Length != N*N || Heights.Any(h => !(Math.Abs(h) <= 32))
            || Layers.Any(c => !float.IsFinite(c.LengthSquared()) || Vector4.Clamp(c,Vector4.Zero,Vector4.One) != c)
            || Plants == null || Plants.Count > 2500 || Plants.Any(p => p == null || !Enum.IsDefined(p.Kind) || !OnMap(p.At) || !(p.Scale is > 0 and <= 10) || !float.IsFinite(p.Yaw))
            || Blocks == null || Blocks.Count > 200 || Blocks.Any(b => b == null || !Enum.IsDefined(b.Kind) || !OnMap(b.At) || b.Steps is < 1 or > 32 ||
                !float.IsFinite(b.Yaw) || b.Size != Vector3.Clamp(b.Size,new(.05f),new(48)))
            || Lines == null || Lines.Count > 64 || Lines.Any(l => l?.Nodes == null || !Enum.IsDefined(l.Kind) || l.Nodes.Length is < 2 or > 96 ||
                l.Nodes.Any(p => !OnMap(p)) || !(l.Width is >= .05f and <= 24) || !float.IsFinite(l.Speed)))
            throw new InvalidDataException("世界草图数据超出范围。");
        if (Lines.Sum(line=>(long)PathSamples(line.Nodes).Length * Math.Clamp((int)MathF.Ceiling(line.Width/.26f)+1,3,65))>800_000)
            throw new InvalidDataException("样条曲线的总长度或宽度过大，请缩短或拆分到不同草图中。");
    }
    float Cell(int x, int z) => Heights[Math.Clamp(z,0,N-1)*N + Math.Clamp(x,0,N-1)];
    public float Height(Vector2 p)
    {
        var q = Vector2.Clamp((p + new Vector2(Half)) / Step, Vector2.Zero, new(N-1));
        int x = (int)q.X, z = (int)q.Y;
        float s = q.X - x, t = q.Y - z;
        float a = Cell(x,z), b = Cell(x+1,z), c = Cell(x,z+1), d = Cell(x+1,z+1);
        return s+t <= 1 ? a + (b-a)*s + (c-a)*t : d + (b-d)*(1-t) + (c-d)*(1-s);
    }
    public Vector3 Point(Vector2 p, float up = 0) => new(p.X, Height(p)+up, p.Y);
    public Vector3 Normal(int x,int z) => Vector3.Normalize(new Vector3(
        Cell(x-1,z)-Cell(x+1,z), 2*Step, Cell(x,z-1)-Cell(x,z+1)));
    public Vector4 Color(int i)
    {
        var w = Layers[i];
        return new(new Vector3(.39f,.56f,.31f)*w.X + new Vector3(.84f,.70f,.49f)*w.Y +
            new Vector3(.47f,.48f,.50f)*w.Z + new Vector3(.94f,.96f,1)*w.W,1);
    }

    public void Brush(GroundTool tool, Vector2 center, float radius, float strength, float level = 0)
    {
        if (!(radius > 0) || !float.IsFinite(level) || !float.IsFinite(strength)) return;
        float[] before = tool == GroundTool.Smooth ? (float[])Heights.Clone() : Heights;
        for (int z=0; z<N; z++)
        for (int x=0; x<N; x++)
        {
            var d = Vector2.Distance(At(x,z),center) / radius;
            if (d >= 1) continue;
            int i = z*N+x;
            float mix = Math.Clamp(strength,0,1) * (1-d*d*(3-2*d));
            if (tool >= GroundTool.Turf)
            {
                var layer = Vector4.Zero;
                layer[(int)tool-(int)GroundTool.Turf] = 1;
                Layers[i] = Vector4.Lerp(Layers[i],layer,mix);
                continue;
            }
            float target = level;
            if (tool == GroundTool.Smooth)
            {
                target = 0;
                for(int a=-1; a<=1; a++) for(int b=-1; b<=1; b++)
                    target += before[Math.Clamp(z+a,0,N-1)*N+Math.Clamp(x+b,0,N-1)]/9f;
            }
            if (tool is GroundTool.Raise or GroundTool.Lower)
                target = before[i] + (tool == GroundTool.Raise ? 1 : -1);
            Heights[i] = Math.Clamp(before[i]+(target-before[i])*mix,-32,32);
        }
    }

    public void Scatter(Foliage kind, Vector2 center, float radius, int count, float scale, Random random)
    {
        for (int i=0; i<count && Plants.Count < 2500; i++)
        {
            float angle = random.NextSingle() * MathF.Tau;
            var p = center + new Vector2(MathF.Cos(angle),MathF.Sin(angle))*radius*MathF.Sqrt(random.NextSingle());
            if (Math.Max(Math.Abs(p.X), Math.Abs(p.Y)) > Half || Height(p) < -.25f) continue;
            float size = scale * (.72f + .56f * random.NextSingle());
            float spacing = (kind == Foliage.Fir ? 1.25f : .18f)*size;
            if (Plants.Any(q => q.Kind == kind && Vector2.DistanceSquared(p,q.At) < spacing*spacing)) continue;
            Plants.Add(new(kind,p,size,random.NextSingle()*360));
        }
    }

    public static WorldPlan Generate(int seed, float relief = 7, int trees = 120, int cabins = 4)
    {
        var plan = new WorldPlan { Seed = seed };
        var rng = new Random(seed);
        // Sum progressively finer grids of smooth value noise. Retain a flat central valley.
        for (int cells=3; cells<=24; cells*=2)
        {
            var grid = new float[cells+1,cells+1];
            for (int x=0; x<=cells; x++) for (int z=0; z<=cells; z++) grid[x,z]=rng.NextSingle();
            static float Blend(float a,float b,float t) => a+(b-a)*(t*t*(3-2*t));
            for(int z=0; z<N; z++) for(int x=0; x<N; x++)
            {
                float u = x*cells/(N-1f), v = z*cells/(N-1f);
                int i=Math.Min(cells-1,(int)u), j=Math.Min(cells-1,(int)v);
                float n = Blend(Blend(grid[i,j],grid[i+1,j],u-i),Blend(grid[i,j+1],grid[i+1,j+1],u-i),v-j);
                float rim = Math.Clamp((At(x,z).Length()-10)/14,0,1);
                plan.Heights[z*N+x] += rim*rim*Math.Clamp(relief,0,15)*n*3/cells;
            }
        }
        plan.Lines.Add(new(LineKind.Road,[new(-2,23),new(1,13),new(0,4),new(0,-6),new(1,-10),new(2,-13),new(6,-15),new(13,-17),new(24,-18)],2.2f));
        plan.Lines.Add(new(LineKind.River,[new(-24,-12),new(-9,-10),new(-3,-12),new(7,-11),new(24,-16)],2.6f));
        var river=PathSamples(plan.Lines[1].Nodes);
        for(int x=0; x<N; x++)
        {
            float u=At(x,0).X;
            float bed=river.MinBy(p=>Math.Abs(p.X-u)).Y;
            for(int z=0;z<N;z++)
            {
                float v=At(x,z).Y;
                float edge=Math.Clamp((-v-16)/8,0,1);
                float channel=Math.Clamp((Math.Abs(v-bed)-1.85f)/4.5f,0,1);
                float high=plan.Heights[z*N+x]+Math.Clamp(relief,0,15)*edge*(.32f+.1f*MathF.Sin(.52f*u));
                // Let the valley open onto the distant atmospheric backdrop at either river outlet.
                high*=1-.78f*Math.Clamp((Math.Abs(u)-9)/14,0,1)*Math.Clamp((-v-3)/9,0,1);
                plan.Heights[z*N+x]=high*(channel*channel*(3-2*channel));
                if(Math.Abs(v-bed)<1.95f) plan.Layers[z*N+x]=Vector4.UnitY;
            }
        }
        for(int i=0; i<plan.Heights.Length; i++)
        {
            float h=plan.Heights[i];
            if(h==0)continue;
            plan.Layers[i] = h<6 ? Vector4.Lerp(Vector4.UnitX,Vector4.UnitZ,Math.Clamp((h-1)/5,0,1))
                : Vector4.Lerp(Vector4.UnitZ,Vector4.UnitW,Math.Clamp((h-6)/3,0,1));
        }
        for(int i=0; i<Math.Clamp(cabins,0,8); i++)
        {
            int side = (i%2 == 0 ? 1 : -1);
            plan.Blocks.Add(new(BlockKind.Cabin,new(side*(4+rng.NextSingle()),(i/2)*4.6f-6),new(3.4f,2.5f,3),-90*side));
        }
        plan.Scatter(Foliage.Fir,default,34,Math.Clamp(trees,0,350)*3,1,rng);
        plan.Scatter(Foliage.Grass,default,34,900,1,rng);
        var ribbons = plan.Lines.Select(l => (l.Width, PathSamples(l.Nodes))).ToList();
        plan.Plants.RemoveAll(p => plan.Blocks.Any(b=>Vector2.Distance(p.At,b.At)<3) ||
            ribbons.Any(r => r.Item2.Any(q => Vector2.Distance(p.At,q)<r.Width*.5f+.55f)));
        int kept = 0;
        plan.Plants.RemoveAll(p => p.Kind==Foliage.Fir && ++kept>trees);
        return plan;
    }

    /// <summary>Catmull-Rom interpolation with duplicated end tangents and short sampling steps.</summary>
    public static Vector2[] PathSamples(Vector2[] nodes)
    {
        if (nodes.Length < 2) return [..nodes];
        List<Vector2> result = [nodes[0]];
        for(int i=1; i<nodes.Length; i++)
        {
            var a=nodes[Math.Max(0,i-2)]; var b=nodes[i-1]; var c=nodes[i]; var d=nodes[Math.Min(nodes.Length-1,i+1)];
            int count = Math.Clamp((int)MathF.Ceiling(Vector2.Distance(b,c)*4),4,256);
            if (Vector2.DistanceSquared(b,c) < .00001f) continue;
            for (int k=1; k<=count; k++)
            {
                float t = k/(float)count;
                var p = b + (c-b)*(t*t*(3-2*t)) + ((c-a)*(1-t)-(d-b)*t)*(.5f*t*(1-t));
                if (Vector2.DistanceSquared(p,result[^1]) > .00001f) result.Add(p);
            }
        }
        return [..result];
    }
}
