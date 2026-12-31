using System.Diagnostics;
using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

/// <summary>Six axis-aligned charts in a linear BGRA atlas. Alpha stores sun visibility.</summary>
[ComponentDiscriminator("bakedSurface")]
public sealed class BakedSurfaceComponent : Component
{
    [JsonInclude] public TextureMap? Lightmap { get; internal set; }
    [JsonInclude] public Vector3 Minimum { get; internal set; }
    [JsonInclude] public Vector3 Span { get; internal set; }
    [JsonInclude] public Matrix4x4 Transform { get; internal set; }
    [JsonInclude] public Vector3 Direction { get; internal set; }
    public override void Update(GameObject owner, float dt) { }
}

public sealed record BakedProbe(Vector3 Position, Vector3 Ambient, TextureMap Reflection);

[ComponentDiscriminator("bakedProbes")]
public sealed class BakedProbesComponent : Component
{
    [JsonInclude] public BakedProbe[] Probes { get; internal set; } = [];
    public float Strength { get; set; } = 1;
    public override void Update(GameObject owner, float dt) { }
}

public enum BakeQuality { Preview, Standard, High }
public sealed record BakeSettings(BakeQuality Quality = BakeQuality.Standard, bool Shadows = true,
    int ProbeGrid = 2, int TimeLimitSeconds = 120, bool StaticCollidersOnly = false, int ProbeAnchor = -1);
public sealed record BakeStatistics(int Receivers, int Triangles, int Probes, long Bytes, double Seconds);

/// <summary>CPU light transport for static scenes. Work on a snapshot and install only after the full bake succeeds.</summary>
public static class LightBaker
{
    readonly record struct Face(Vector3 A, Vector3 B, Vector3 C, Vector3 N, Vector3 Color, bool Caster)
    {
        public Vector3 Min => Vector3.Min(A,Vector3.Min(B,C));
        public Vector3 Max => Vector3.Max(A,Vector3.Max(B,C));
    }
    sealed class Tree
    {
        public Vector3 Lower, Upper;
        readonly Tree? left, right;
        readonly int start, end;

        public Tree(Face[] faces, int first, int length, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            start = first;
            end = first + length;
            Lower = new(float.MaxValue); Upper = new(float.MinValue);
            for (int i = first; i < end; ++i)
            {
                Lower = Vector3.Min(Lower, faces[i].Min);
                Upper = Vector3.Max(Upper, faces[i].Max);
            }
            if (length <= 8) return;
            int axis = Major(Upper - Lower);
            Array.Sort(faces, first, length, Comparer<Face>.Create((a,b) =>
                (a.Min[axis]+a.Max[axis]).CompareTo(b.Min[axis]+b.Max[axis])));
            int half = length/2;
            left = new(faces, first, half, token);
            right = new(faces, first+half, length-half, token);
        }

        public int Ray(Face[] faces, Vector3 p, Vector3 d, float limit)
        {
            static float Inv(float a) => MathF.Abs(a) < 1e-10f ? 1e20f : 1f/a;
            int index = -1;
            Visit(faces,p,d,new(Inv(d.X), Inv(d.Y), Inv(d.Z)),ref limit,ref index);
            return index;
        }

        void Visit(Face[] f, Vector3 p, Vector3 d, Vector3 inv, ref float nearest, ref int hit)
        {
            var a = (Lower-p)*inv; var b = (Upper-p)*inv;
            var lo = Vector3.Min(a,b); var hi = Vector3.Max(a,b);
            if (MathF.Max(0,MathF.Max(lo.X,MathF.Max(lo.Y,lo.Z))) >
                MathF.Min(nearest,MathF.Min(hi.X,MathF.Min(hi.Y,hi.Z)))) return;
            if (left != null)
            {
                left.Visit(f,p,d,inv,ref nearest,ref hit);
                right!.Visit(f,p,d,inv,ref nearest,ref hit);
                return;
            }
            for (int i=start; i<end; ++i)
            {
                ref readonly var face = ref f[i];
                if (!face.Caster) continue;
                var e = face.B-face.A; var g = face.C-face.A;
                var h = Vector3.Cross(d,g);
                float det = Vector3.Dot(e,h);
                if (MathF.Abs(det) < 1e-9f) continue;
                var s = p-face.A;
                float u = Vector3.Dot(s,h)/det;
                if (u < 0 || u > 1) continue;
                var q = Vector3.Cross(s,e);
                float v = Vector3.Dot(d,q)/det;
                if (v < 0 || u+v > 1) continue;
                float t = Vector3.Dot(g,q)/det;
                if (t > .00025f && t < nearest) { nearest = t; hit = i; }
            }
        }
    }

    static int Major(Vector3 n)
    {
        n = Vector3.Abs(n);
        return n.X >= n.Y && n.X >= n.Z ? 0 : n.Y >= n.Z ? 1 : 2;
    }

    // Objects with live geometry, animation, scripts or physics are probe receivers.
    static bool Static(GameObject obj, bool strict)
    {
        if (!obj.ActiveInHierarchy || obj.Meshes.Count == 0 || obj.Meshes.Any(m => m.Pose != null)) return false;
        if (strict && obj.Get<ColliderComponent>() is not { Static:true }) return false;
        for (GameObject? parent = obj; parent != null; parent = parent.Parent)
            if (parent.Components.Any(c => c.Enabled && c is RigidBodyComponent or AnimatorComponent or
                ScriptComponent or RotateComponent or BobComponent or TimelineComponent or Graphic2DComponent or WaterFlowComponent
                or CharacterComponent or NavAgentComponent)) return false;
        return true;
    }

    public static void Clear(Scene scene)
    {
        foreach (var obj in scene.Objects)
            obj.Components.RemoveAll(c => c is BakedSurfaceComponent or BakedProbesComponent);
    }

    public static void Apply(Scene target, Scene baked)
    {
        if (target.Objects.Count != baked.Objects.Count || !target.Objects.Zip(baked.Objects)
            .All(pair => pair.First.Name == pair.Second.Name && pair.First.World == pair.Second.World))
            throw new InvalidOperationException("场景已更改，请重新烘焙。");
        if (ReferenceEquals(target,baked)) return;
        Clear(target);
        for (int i=0;i<target.Objects.Count;i++)
            foreach (var c in baked.Objects[i].Components)
                if (c is BakedSurfaceComponent or BakedProbesComponent) target.Objects[i].Components.Add(c.Clone());
    }

    public static BakeStatistics Bake(Scene scene, BakeSettings? settings = null, CancellationToken cancellationToken = default,
        IProgress<int>? progress = null)
    {
        settings ??= new();
        var timer = Stopwatch.StartNew();
        int size = settings.Quality switch { BakeQuality.Preview => 16, BakeQuality.Standard => 32, BakeQuality.High => 64,
            _ => throw new ArgumentOutOfRangeException(nameof(settings)) };
        if (settings.ProbeGrid is < 0 or > 4 || settings.TimeLimitSeconds is < 1 or > 3600 ||
            settings.ProbeAnchor < -1 || settings.ProbeAnchor >= scene.Objects.Count)
            throw new ArgumentOutOfRangeException(nameof(settings));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(settings.TimeLimitSeconds));
        var token = limit.Token;
        var light = World.FindPrimaryLight(scene) ?? throw new InvalidOperationException("请先启用一盏平行光。");
        Vector3 sun = World.Sun(light);
        var shapes = new List<(GameObject Obj, int Start, int End, Vector3 Min, Vector3 Span)>();
        var geometry = new List<Face>();
        foreach (var o in scene.Objects)
        {
            token.ThrowIfCancellationRequested();
            if (!Static(o,settings.StaticCollidersOnly)) continue;
            int start = geometry.Count;
            Vector3 lower = new(float.MaxValue), upper = new(float.MinValue);
            var world = o.World;
            if (!Matrix4x4.Invert(world, out var inverse)) continue;
            var normals = Matrix4x4.Transpose(inverse);
            bool caster = o.Get<MeshRendererComponent>()?.CastShadows != false;
            for (int j=0;j<o.Meshes.Count;j++)
            {
                var mesh = o.Meshes[j]; var slot = o.MaterialSlots.GetValueOrDefault(j);
                var tint = slot?.Tint ?? o.Tint;
                if (mesh.Material.Kind == (int)SurfaceModel.Water || slot?.Surface?.Model == SurfaceModel.Water ||
                    slot?.AlphaMode == MaterialAlphaMode.Blend || tint.W < .99f) continue;
                var v = mesh.Vertices;
                for (int i=0;i+2<mesh.Indices.Length;i+=3)
                {
                    if (geometry.Count >= 2_000_000) throw new InvalidDataException("烘焙超过 200 万个三角形，请缩小静态集合。");
                    var x = v[mesh.Indices[i]]; var y = v[mesh.Indices[i+1]]; var z = v[mesh.Indices[i+2]];
                    var a = Vector3.Transform(x.Position,world);
                    var b = Vector3.Transform(y.Position,world);
                    var c = Vector3.Transform(z.Position,world);
                    var n = Vector3.Cross(b-a,c-a);
                    if (n.LengthSquared() < 1e-15f || !float.IsFinite(n.LengthSquared())) continue;
                    if (Vector3.Dot(n,Vector3.TransformNormal(x.Normal+y.Normal+z.Normal,normals)) < 0) n = -n;
                    var color = (x.Color+y.Color+z.Color)*tint/3;
                    var face = new Face(a,b,c,Vector3.Normalize(n),new(color.X,color.Y,color.Z),caster);
                    lower=Vector3.Min(lower,face.Min); upper=Vector3.Max(upper,face.Max);
                    geometry.Add(face);
                }
            }
            if (geometry.Count > start)
                shapes.Add((o,start,geometry.Count,lower,Vector3.Max(upper-lower,new(.0001f))));
        }
        if (geometry.Count == 0) throw new InvalidOperationException("没有可烘焙的静态不透明网格。");
        long bytes = shapes.Count * (long)size*size*24;
        if (bytes > (128L<<20)) throw new InvalidDataException("光照贴图超过 128 MiB，请降低质量或缩小静态集合。");
        var faces = geometry.ToArray();
        var tree = new Tree(faces,0,faces.Length,token);
        Vector3 Radiance(Vector3 p, Vector3 d, float max, out bool hit)
        {
            int index = tree.Ray(faces,p,d,max);
            hit = index >= 0;
            if (!hit) return Vector3.Lerp(new(.19f,.17f,.16f),new(.58f,.73f,.94f),.5f+d.Y*.5f);
            var f = faces[index];
            return f.Color * (.16f + .72f*MathF.Max(0,Vector3.Dot(f.N,sun)));
        }
        static byte Pack(float v) => (byte)Math.Clamp((int)(v*255+.5f),0,255);
        static void Write(byte[] pixels,int k,Vector3 rgb,float visibility)
        {
            pixels[k]=Pack(rgb.Z); pixels[k+1]=Pack(rgb.Y); pixels[k+2]=Pack(rgb.X); pixels[k+3]=Pack(visibility);
        }
        var maps = new BakedSurfaceComponent[shapes.Count];
        int done=0;
        Parallel.For(0,shapes.Count,new ParallelOptions { CancellationToken=token,
            MaxDegreeOfParallelism=Math.Clamp(Environment.ProcessorCount-1,1,8) }, index =>
        {
            var item = shapes[index];
            int width = size*3;
            var pixels = new byte[width*size*2*4];
            var depths = new float[width*size*2];
            Array.Fill(depths,float.NegativeInfinity);
            // Project onto the dominant face. The outermost surface wins for overlapping charts.
            for (int i=item.Start;i<item.End;i++)
            {
                token.ThrowIfCancellationRequested();
                var f = geometry[i];
                int axis=Major(f.N), u=(axis+1)%3,v=(axis+2)%3;
                int sign=f.N[axis]>=0 ? 1 : -1;
                Vector2 UV(Vector3 q) => new((q[u]-item.Min[u])/item.Span[u]*(size-1),
                                            (q[v]-item.Min[v])/item.Span[v]*(size-1));
                var a=UV(f.A); var b=UV(f.B); var c=UV(f.C);
                var lo=Vector2.Min(a,Vector2.Min(b,c)); var hi=Vector2.Max(a,Vector2.Max(b,c));
                static float Cross(Vector2 x,Vector2 y) => x.X*y.Y-x.Y*y.X;
                float det=Cross(b-a,c-a);
                if (MathF.Abs(det)<1e-10f) continue;
                for(int y=Math.Max((int)lo.Y,0);y<=Math.Min(size-1,(int)MathF.Ceiling(hi.Y));y++)
                for(int x=Math.Max((int)lo.X,0);x<=Math.Min(size-1,(int)MathF.Ceiling(hi.X));x++)
                {
                    var r=new Vector2(x,y)-a;
                    float s=Cross(r,c-a)/det, t=Cross(b-a,r)/det;
                    if (s<-.0001f || t<-.0001f || s+t>1.0001f) continue;
                    Vector3 p=f.A+(f.B-f.A)*s+(f.C-f.A)*t;
                    int pos=(y+(sign<0?size:0))*width+x+axis*size;
                    float depth=sign*p[axis];
                    if (depth<=depths[pos]) continue;
                    depths[pos]=depth;
                    p+=f.N*.001f;
                    bool shadow=settings.Shadows && Vector3.Dot(f.N,sun)>0 && tree.Ray(faces,p,sun,float.MaxValue)>=0;
                    Vector3 tangent=Vector3.Normalize(Vector3.Cross(f.N,axis==1?Vector3.UnitZ:Vector3.UnitY));
                    Vector3 side=Vector3.Cross(f.N,tangent);
                    int count=size/4;
                    Vector3 ambient=default;
                    for(int sample=0;sample<count;sample++)
                    {
                        float q=(sample+.5f)/count;
                        var (sn,cs)=MathF.SinCos(sample*2.399963f);
                        var d=(tangent*cs+side*sn)*MathF.Sqrt(q)+f.N*MathF.Sqrt(1-q);
                        var incoming=Radiance(p,d,12,out bool hit);
                        ambient+=hit ? incoming*.64f : incoming;
                    }
                    Write(pixels,pos*4,ambient/count,shadow ? 0 : 1);
                }
            }
            for (int p=0;p<depths.Length;p++)
                if (float.IsNegativeInfinity(depths[p])) Write(pixels,p*4,new(.45f,.49f,.53f),1);
            maps[index]=new(){ Lightmap=new("静态光照",width,size*2,pixels), Minimum=item.Min, Span=item.Span,
                Transform=item.Obj.World, Direction=sun };
            progress?.Report(Interlocked.Increment(ref done)*90/shapes.Count);
        });
        var probes = new List<BakedProbe>();
        int grid=settings.ProbeAnchor>=0 ? 1 : settings.ProbeGrid;
        for(int z=0;z<grid;z++)
        for(int x=0;x<grid;x++)
        {
            Vector3 p = tree.Lower+(tree.Upper-tree.Lower)*new Vector3((x+.5f)/grid,.5f,(z+.5f)/grid);
            p.Y = tree.Lower.Y + Math.Clamp(p.Y-tree.Lower.Y,1,2);
            if(settings.ProbeAnchor>=0) p=scene.Objects[settings.ProbeAnchor].WorldPosition;
            int w=size*2;
            var pixels = new byte[w*size*4];
            bytes += pixels.Length;
            Vector3 ambient=default;
            float weights=0;
            for(int y=0;y<size;y++)
            {
                token.ThrowIfCancellationRequested();
                var (sy,cy)=MathF.SinCos((.5f-(y+.5f)/size)*MathF.PI);
                for(int i=0;i<w;i++)
                {
                    var (sn,cs)=MathF.SinCos(((i+.5f)/w-.5f)*MathF.Tau);
                    var color=Radiance(p,new(cs*cy,sy,sn*cy),float.MaxValue,out _);
                    ambient+=color*cy; weights+=cy;
                    Write(pixels,(y*w+i)*4,color,1);
                }
            }
            probes.Add(new(p,ambient/weights,new("反射探针",w,size,pixels)));
        }
        token.ThrowIfCancellationRequested();
        Clear(scene);
        for(int i=0;i<maps.Length;i++) shapes[i].Obj.Components.Add(maps[i]);
        if (probes.Count>0) light.Components.Add(new BakedProbesComponent { Probes=probes.ToArray() });
        progress?.Report(100);
        return new(maps.Length,faces.Length,probes.Count,bytes,timer.Elapsed.TotalSeconds);
    }
}
