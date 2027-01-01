using System.Numerics;
using static System.MathF;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelTextile
{
    static readonly Lazy<Finish> Yarn = new(() => new YarnTile().Cords());
    static readonly Lazy<Finish> Knit = new(() => new YarnTile().Stockinette());
    static readonly Lazy<Finish> Terry = new(() => new YarnTile().Loops());

    // Texel centres match the repeating sampler in the renderer, including
    // for UVs to the left of or above the first tile.
    public static float Height(TextileKind kind, Vector2 uv)
    {
        var heights = Get(kind).Heights ?? throw new ArgumentException("该材质没有毛线高度场。", nameof(kind));
        float x = (uv.X - Floor(uv.X)) * YarnTile.Side - .5f;
        float y = (uv.Y - Floor(uv.Y)) * YarnTile.Side - .5f;
        int i = (int)Floor(x), j = (int)Floor(y);
        return float.Lerp(
            float.Lerp(heights[YarnTile.Index(i,j)], heights[YarnTile.Index(i+1,j)], x-i),
            float.Lerp(heights[YarnTile.Index(i,j+1)], heights[YarnTile.Index(i+1,j+1)], x-i), y-j);
    }

    sealed class YarnTile
    {
        internal const int Side = 512;
        internal static int Index(int x, int y) => (x & (Side-1)) + (y & (Side-1))*Side;
        readonly float[] loft = new float[Side*Side], phase = new float[Side*Side];

        // Project a round yarn in short connected segments. Z controls which
        // strand shows through at a crossing. Keep the twist aligned with
        // distance along the thread instead of the axes of the texture.
        void Strand(int steps, float radius, Func<float,Vector3> point, int turns = 0)
        {
            var previous = point(0);
            float distance = 0;
            for (int step = 1; step <= steps; step++)
            {
                var next = point((float)step/steps);
                var a = new Vector2(previous.X, previous.Y);
                var b = new Vector2(next.X, next.Y);
                var delta = b-a;
                float length = delta.Length();
                if (length > 1e-5f)
                {
                    var along = delta/length;
                    var low = Vector2.Min(a,b)-new Vector2(radius);
                    var high = Vector2.Max(a,b)+new Vector2(radius);
                    for (int y=(int)Ceiling(low.Y); y<=high.Y; y++)
                    for (int x=(int)Ceiling(low.X); x<=high.X; x++)
                    {
                        var p = new Vector2(x,y)-a;
                        float d = Math.Clamp(Vector2.Dot(p,along), 0, length);
                        float dome = 1-(p-d*along).LengthSquared()/(radius*radius);
                        if (dome<=0) continue;
                        float z = float.Lerp(previous.Z,next.Z,d/length);
                        float h = (.51f+.47f*z)*Sqrt(dome);
                        int k = Index(x,y);
                        if (h<=loft[k]) continue;
                        loft[k] = h;
                        float cross = along.X*p.Y-along.Y*p.X;
                        // Close the winding phase too where a continuous cord
                        // rejoins its start on the opposite side of a tile.
                        float twist = turns>0 ? Tau*turns*(step-1+d/length)/steps : (distance+d)/radius;
                        phase[k] = twist + 1.65f*cross/radius;
                    }
                    distance+=length;
                }
                previous = next;
            }
        }

        public Finish Cords()
        {
            // Each cord is made of three plies winding around a common axis.
            const int count = 29;
            const float pitch = (float)Side/count;
            for (int i=0;i<count;i++)
            for (int ply=0;ply<3;ply++)
            {
                Strand(384, .306f*pitch, t =>
                {
                    float a = Tau*t;
                    float axis = pitch*i + 2.8f*Sin(2*a) + 1.45f*Sin(5*a+Tau*i/count);
                    var (x,z) = SinCos(12*a + 1.3f*i + Tau*ply/3 + .32f*Sin(3*a));
                    return new(axis+.241f*pitch*x, t*Side, .5f+.49f*z);
                }, turns:17);
            }
            return Maps("毛线", .88f, 3.2f);
        }

        public Finish Stockinette()
        {
            // Trace a course continuously from left to right. The two visible
            // legs of each V pass in front of the crown of the next loop.
            const int columns = 11, rows = 14;
            Vector3[] loop =
            [
                new(-.5f,.49f,.13f), new(-.25f,.64f,.15f), new(-.105f,.39f,.78f),
                new(-.193f,.08f,.98f), new(-.360f,-.32f,.95f), new(-.347f,-.59f,.42f),
                new(-.231f,-.79f,.16f), new(0,-.88f,.08f),
                new(.231f,-.79f,.16f), new(.347f,-.59f,.42f), new(.360f,-.32f,.95f),
                new(.193f,.08f,.98f), new(.105f,.39f,.78f), new(.25f,.64f,.15f), new(.5f,.49f,.13f)
            ];
            for (int j=0;j<rows;j++)
            for (int i=0;i<columns;i++)
            {
                Strand(84, 9.48f, t =>
                {
                    float at = t*(loop.Length-1);
                    int k = Math.Min((int)at,loop.Length-2);
                    float u = at-k;
                    var a = loop[Math.Max(0,k-1)];
                    var b = loop[k];
                    var c = loop[k+1];
                    var d = loop[Math.Min(k+2,loop.Length-1)];
                    var p = Vector3.Lerp(b,c,u*u*(3-2*u)) + .5f*u*(1-u)*((c-a)*(1-u)-(d-b)*u);
                    float x = (i+p.X)/columns, y = (j+p.Y)/rows;
                    return new(Side*x+1.5f*Sin(Tau*(3*y+x)), Side*y+1.4f*Sin(Tau*(4*x+2*y)), p.Z);
                }, turns:3);
            }
            return Maps("针织", .91f, 4.2f);
        }

        public Finish Loops()
        {
            // Rounded, uneven loops with both ends sunk into the backing.
            // Neighbours lean together in broad swirls, with an offset row
            // underneath to fill the gaps without adding high frequency noise.
            const int rows = 23;
            var random = new Random(721);
            float Signed() => random.NextSingle()*2-1;
            for (int layer=0;layer<2;layer++)
            for (int j=0;j<rows;j++)
            for (int i=0;i<rows;i++)
            {
                float u = (i+.5f*layer+.36f*Signed())/rows;
                float v = (j+.5f*layer+.36f*Signed())/rows;
                float angle = 1.4f*Sin(Tau*(3*u+v)) + 1.7f*Cos(Tau*(2*v-u)) + .85f*Signed();
                var (s,c) = SinCos(angle);
                float rx = 6.35f+1.65f*Signed(), ry = 15+3.7f*Signed();
                float bend = 4.2f*Signed(), rise = (layer==0?.32f:.85f)+.145f*Signed();
                Strand(44, 4.72f+.65f*Signed(), t =>
                {
                    var (a,b) = SinCos(Tau*t);
                    float x = rx*a*(1-.28f*b)+bend*(1-b*b);
                    float y = ry*b;
                    return new(Side*u+c*x-s*y, Side*v+s*x+c*y, rise*Sin(PI*t));
                });
            }
            return Maps("毛圈绒", .94f, 2.9f);
        }

        Finish Maps(string name, float roughness, float strength)
        {
            // A twisted fibre ridge and the smaller parallel filaments follow
            // the curve even where the yarn turns back through the previous row.
            for (int k=0;k<loft.Length;k++)
            {
                float a = phase[k];
                loft[k] *= .925f+.05f*Cos(4*a)+.025f*Cos(9*a);
            }
            var color = new byte[Side*Side*4];
            var normal = new byte[color.Length];
            for (int y=0;y<Side;y++)
            for (int x=0;x<Side;x++)
            {
                int k=Index(x,y), p=k*4;
                var n = Vector3.Normalize(new Vector3(
                    strength*(loft[Index(x-1,y)]-loft[Index(x+1,y)]),
                    strength*(loft[Index(x,y-1)]-loft[Index(x,y+1)]),1));
                // The recesses trap light even on the brightly lit side of
                // the toy. Keep this contrast in the albedo at lower mips.
                byte shade = SurfacePaint.Unit(.41f+.68f*loft[k]);
                color[p]=color[p+1]=color[p+2]=shade;
                normal[p] = SurfacePaint.Unit(.5f+.5f*n.Z);
                normal[p+1] = SurfacePaint.Unit(.5f+.5f*n.Y);
                normal[p+2] = SurfacePaint.Unit(.5f+.5f*n.X);
                color[p+3]=normal[p+3]=255;
            }
            return new(ModelTexture.Encode(new(name+" · 底色",Side,Side,color))!,
                ModelTexture.Encode(new(name+" · 法线",Side,Side,normal))!,roughness,loft);
        }
    }
}
