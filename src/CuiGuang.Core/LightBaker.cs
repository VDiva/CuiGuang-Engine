using System.Diagnostics;
using System.Numerics;
using System.Text.Json.Serialization;
using SecondaryMaps = CuiGuang.Core.MaterialSlot.SecondaryMaps;

namespace CuiGuang.Core;

/// <summary>Six axis-aligned charts in a linear BGRA atlas. Alpha stores sun visibility.</summary>
[ComponentDiscriminator("bakedSurface")]
public sealed class BakedSurfaceComponent : Component
{
    [JsonInclude] public string Fingerprint { get; internal set; } = "";
    [JsonInclude] public TextureMap? Lightmap { get; internal set; }
    [JsonInclude] public Vector3 Minimum { get; internal set; }
    [JsonInclude] public Vector3 Span { get; internal set; }
    [JsonInclude] public Matrix4x4 Transform { get; internal set; }
    [JsonInclude] public Vector3 Direction { get; internal set; }
    public override void Update(GameObject owner, float dt) { }
}

public sealed record BakedProbe(Vector3 Position, Vector3 Ambient, TextureMap Reflection)
{
    public string Fingerprint { get; init; } = "";
}

[ComponentDiscriminator("bakedProbes")]
public sealed class BakedProbesComponent : Component
{
    [JsonInclude] public BakedProbe[] Probes { get; internal set; } = [];
    public float Strength { get; set; } = 1;
    public override void Update(GameObject owner, float dt) { }
}

public enum BakeQuality { Preview, Standard, High }
public sealed record BakeSettings(BakeQuality Quality = BakeQuality.Standard, bool Shadows = true,
    int ProbeGrid = 2, int TimeLimitSeconds = 120, bool StaticCollidersOnly = false, int ProbeAnchor = -1)
{
    /// <summary>One preserves the original single-hit bake. Higher values trace up to three further surfaces.</summary>
    public int DiffuseBounces { get; init; } = 1;
    /// <summary>Reuse complete lightmaps and probe captures only when their transport inputs match.</summary>
    public bool Incremental { get; init; }
    [JsonIgnore] public string? AssetRoot { get; init; }
    public const int MaxDiffuseBounces = 4;
}
public sealed record BakeStatistics(int Receivers, int Triangles, int Probes, long Bytes, double Seconds)
{
    /// <summary>Continuation rays only. Does not include primary samples or light visibility tests.</summary>
    public long SecondaryRays { get; init; }
    public int ReusedReceivers { get; init; }
    public int ReusedProbes { get; init; }
}

/// <summary>CPU light transport for static scenes. Work on a snapshot and install only after the full bake succeeds.</summary>
public static partial class LightBaker
{
    const float BounceGain = .64f;

    readonly record struct Scatter(Vector3 Origin, Vector3 GeometricNormal, Vector3 Normal, Vector3 Reflectance);

    // Stratified cosine-weighted hemisphere. The odd stride permutes the radial strata
    // of a power-of-two sample set. Each bounce gets a different rotation and permutation.
    // Integer seeds depend only on the receiver and depth, never on worker scheduling.
    static Vector3 DiffuseDirection(Vector3 normal, uint seed, int sample, int count)
    {
        uint bits = unchecked((seed ^ (seed >> 16)) * 0x7feb352du);
        bits = unchecked((bits ^ (bits >> 15)) * 0x846ca68bu);
        bits ^= bits >> 16;
        int rank = unchecked((int)((uint)sample * ((bits >> 8) | 1u) + bits)) & (count-1);
        float r2 = (rank+.5f)/count;
        var (s,c) = MathF.SinCos(sample*2.399963f + (bits >> 8)*(MathF.Tau/16777216f));
        var t = Vector3.Normalize(Vector3.Cross(normal,MathF.Abs(normal.Y)>.9f ? Vector3.UnitZ : Vector3.UnitY));
        return (t*c+Vector3.Cross(normal,t)*s)*MathF.Sqrt(r2)+normal*MathF.Sqrt(1-r2);
    }

    readonly record struct TriangleUV(Vector2 A, Vector2 AB, Vector2 AC)
    {
        public Vector2 At(Vector2 bary) => A + bary.X*AB + bary.Y*AC;
    }
    // Keep the UV streams on the mesh. Two million triangles can share one material
    // without copying two complete UV charts into every face and its BVH copy.
    sealed class BakeMaterial(GameObject owner, Mesh mesh, MaterialSlot? slot, TextureMap? albedo)
    {
        public readonly int Channels=(owner.Get<MeshRendererComponent>()?.LightingChannels ?? 1)&7;
        public readonly LightSampling? Albedo = albedo is {Valid:true} ? new(albedo,true) : null;
        public readonly LightSampling? Glow = slot?.EmissionMap is {Valid:true} emission ? new(emission,false) : null;
        public readonly LightSampling? Normal = slot?.Normal is {Valid:true} normal ? new(normal,false) : null;
        public readonly LightSampling? Orm = slot?.Orm is {Valid:true} orm ? new(orm,false) : null;
        public readonly float Emission = slot is {Emission:>=0} ? slot.Emission : mesh.Material.Emission;
        public readonly float NormalStrength = slot?.NormalStrength ?? 1;
        public readonly float Metal = Math.Clamp(slot is {Metallic:>=0} ? slot.Metallic :
            owner.Metallic>=0 ? owner.Metallic : mesh.Material.Metallic,0,1);
        public readonly float Rough = Math.Clamp(slot is {Roughness:>=0} ? slot.Roughness :
            owner.Roughness>=0 ? owner.Roughness : mesh.Material.Roughness,.095f,1);
        readonly Vector2 scale = slot?.Tiling ?? Vector2.One, offset = slot?.Offset ?? Vector2.Zero;
        readonly bool worldXZ = slot?.Animation?.WorldXZ == true;
        readonly Vertex[] vertices = mesh.Vertices;
        readonly int[] indices = mesh.Indices;
        readonly Vector2[]? second = slot?.SecondaryUV;
        public readonly SecondaryMaps Flags = slot?.SecondaryUV?.Length == mesh.VertexCount &&
            slot.Animation?.WorldXZ != true ? slot.UseSecondaryUV : SecondaryMaps.None;

        public TriangleUV Coordinates(in Face face, bool secondary)
        {
            int first = face.First;
            Vector2 UV(int i, Vector3 p)
            {
                var uv = worldXZ ? new Vector2(p.X,p.Z) : secondary ? second![indices[i]] : vertices[indices[i]].UV;
                return uv*scale+offset;
            }
            var a=UV(first,face.A);
            return new(a,UV(first+1,face.B)-a,UV(first+2,face.C)-a);
        }
    }
    readonly record struct Face(Vector3 A, Vector3 B, Vector3 C, Vector3 N, Vector3 Color, bool Caster,
        int First, BakeMaterial Surface)
    {
        public Vector3 Min => Vector3.Min(A,Vector3.Min(B,C));
        public Vector3 Max => Vector3.Max(A,Vector3.Max(B,C));
    }
    static Vector3 ShadingNormal(in Face f, TriangleUV chart, Vector2 uv)
    {
        if (f.Surface.Normal is not { } normal || !(f.Surface.NormalStrength>0)) return f.N;
        var ab=f.B-f.A; var ac=f.C-f.A;
        var du=chart.AB; var dv=chart.AC;
        float det=du.X*dv.Y-du.Y*dv.X;
        if (!(Math.Abs(det)>1e-12f)) return f.N;
        var t=(ab*dv.Y-ac*du.Y)*Math.Sign(det);
        t-=f.N*Vector3.Dot(t,f.N);
        if (t.LengthSquared()<1e-22f) return f.N;
        t=Vector3.Normalize(t);
        var b=Vector3.Cross(f.N,t);
        if (Vector3.Dot(b,(ac*du.X-ab*dv.X)*Math.Sign(det))<0) b=-b;
        var map=2*normal.Sample(uv.X,uv.Y,true)-Vector3.One;
        return Vector3.Normalize((t*map.X+b*map.Y)*f.Surface.NormalStrength+f.N*MathF.Max(map.Z,.001f));
    }

    // Only directional captures store view-dependent specular light. The lightmap
    // and irradiance grid transport diffuse energy, so highlights do not get baked twice.
    static Vector3 Specular(Vector3 f0, float rough, Vector3 n, Vector3 view, Vector3 l, float nl)
    {
        Vector3 h=view+l;
        if (nl<=0 || h.LengthSquared()<1e-12f) return default;
        h=Vector3.Normalize(h);
        float nv=Math.Max(.001f,Vector3.Dot(n,view)), nh=Math.Clamp(Vector3.Dot(n,h),0,1);
        float a=rough*rough, a2=a*a, denom=1+(a2-1)*nh*nh;
        float distribution=a2/Math.Max(1e-6f,MathF.PI*denom*denom);
        float smith=nl*MathF.Sqrt(nv*nv*(1-a2)+a2)+nv*MathF.Sqrt(nl*nl*(1-a2)+a2);
        float edge=1-Math.Clamp(Vector3.Dot(view,h),0,1);
        var fresnel=Vector3.Lerp(f0,Vector3.One,edge*edge*edge*edge*edge);
        return fresnel*(distribution*.5f*nl/Math.Max(smith,1e-4f));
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
            => Ray(faces, p, d, limit, out _, out _);

        public int Ray(Face[] faces, Vector3 p, Vector3 d, float limit, out float distance, out Vector2 bary)
        {
            static float Inv(float a) => MathF.Abs(a) < 1e-10f ? 1e20f : 1f/a;
            int index = -1;
            bary=default;
            Visit(faces,p,d,new(Inv(d.X), Inv(d.Y), Inv(d.Z)),ref limit,ref index,ref bary);
            distance = limit;
            return index;
        }

        void Visit(Face[] f, Vector3 p, Vector3 d, Vector3 inv, ref float nearest, ref int hit, ref Vector2 bary)
        {
            var a = (Lower-p)*inv; var b = (Upper-p)*inv;
            var lo = Vector3.Min(a,b); var hi = Vector3.Max(a,b);
            if (MathF.Max(0,MathF.Max(lo.X,MathF.Max(lo.Y,lo.Z))) >
                MathF.Min(nearest,MathF.Min(hi.X,MathF.Min(hi.Y,hi.Z)))) return;
            if (left != null)
            {
                left.Visit(f,p,d,inv,ref nearest,ref hit,ref bary);
                right!.Visit(f,p,d,inv,ref nearest,ref hit,ref bary);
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
                if (t > .00025f && t < nearest) { nearest = t; hit = i; bary = new(u,v); }
            }
        }
    }

    static int Major(Vector3 n)
    {
        n = Vector3.Abs(n);
        return n.X >= n.Y && n.X >= n.Z ? 0 : n.Y >= n.Z ? 1 : 2;
    }

    readonly record struct BakeLight(Vector3 Position, Vector3 Axis, Vector3 Color, float Range,
        bool Shadow, float Inner, float Outer, bool Rect, Vector3 Right, Vector3 Up,
        Vector4 Doors, IesDistribution? Profile, LightSampling? Cookie, float Radius, bool BakeHighlight,
        int Channels, float CookieScale)
    {
        public Vector3 Distribution(Vector3 ray)
        {
            float strength=Photometry.Filter(ray,Axis,Right,Up,Doors,Profile);
            if (Cookie==null) return new(strength);
            float scale=.5f*Outer/(CookieScale*Math.Max(.00001f,Vector3.Dot(ray,Axis)*MathF.Sqrt(1-Outer*Outer)));
            float u=.5f+Vector3.Dot(ray,Right)*scale, v=.5f-Vector3.Dot(ray,Up)*scale;
            if (u<0 || u>1 || v<0 || v>1) return Vector3.Zero;
            return Cookie.Sample(u,v)*strength;
        }
        public float Attenuation(Vector3 ray)
        {
            if (Outer < -1) return 1;
            float cosine = Vector3.Dot(Axis,ray);
            if (Rect) return Math.Max(0,cosine);
            float t = Math.Clamp((cosine-Outer)/Math.Max(1e-6f,Inner-Outer),0,1);
            return t*t*(3-2*t);
        }
    }

    static List<BakeLight> BakeLights(Scene scene,string? root)
    {
        var result = new List<BakeLight>();
        var profiles=new Dictionary<string,IesDistribution>();
        foreach (var obj in scene.Objects)
        {
            if (!obj.ActiveInHierarchy) continue;
            foreach (var c in obj.Components)
            {
                if (!c.Enabled) continue;
                Vector3 color;
                float range, inner=0, outer=0;
                IesDistribution? profile=null;
                TextureMap? cookie=null;
                float radius=0, cookieScale=1;
                int channels;
                bool shadow;
                if (c is LocalLightComponent lamp)
                {
                    if (lamp.BakeMode==LightBakeMode.Movable) continue;
                    channels=lamp.LightingChannels&7;
                    color=lamp.Color*Photometry.Tint(lamp.TemperatureKelvin)*Photometry.Candela(lamp);
                    if (lamp is not RectLightComponent) radius=Math.Clamp(lamp.SourceRadius,0,100);
                    if (!string.IsNullOrWhiteSpace(lamp.IesPath))
                    {
                        if (string.IsNullOrWhiteSpace(root)) throw new InvalidDataException("烘焙 IES 灯光需指定项目目录。");
                        if (!profiles.TryGetValue(lamp.IesPath,out profile))
                            profiles[lamp.IesPath]=profile=IesDistribution.Load(root,lamp.IesPath);
                    }
                    range = lamp.Range;
                    shadow = lamp.CastShadows;
                    if (lamp is SpotLightComponent spot)
                        (inner,outer,cookie,cookieScale)=(spot.InnerAngle,spot.OuterAngle,spot.Cookie,spot.CookieScale);
                }
                else if (c is LightComponent {Kind: not LightKind.Directional} light)
                {
                    color = light.Color * light.Intensity;
                    range = light.Range;
                    shadow = light.CastShadows;
                    channels=light.LightingChannels&7;
                    if (light.Kind == LightKind.Spot)
                        (inner,outer,cookie,cookieScale)=(light.InnerAngle,light.OuterAngle,light.Cookie,light.CookieScale);
                }
                else continue;
                var axis = Vector3.TransformNormal(-Vector3.UnitZ,obj.World);
                if (range<=0 || axis.LengthSquared()<1e-10f || color.LengthSquared()<=0) continue;
                axis=Vector3.Normalize(axis);
                var right=Vector3.Cross(axis,Vector3.TransformNormal(Vector3.UnitY,obj.World));
                if (right.LengthSquared()<1e-12f) continue;
                right=Vector3.Normalize(right);
                var source=new BakeLight(obj.WorldPosition,axis,color,range,shadow,
                    MathF.Cos(inner*.5f*GameObject.Rad), outer>0 ? MathF.Cos(outer*.5f*GameObject.Rad) :
                    (c is RectLightComponent ? 0 : -2), c is RectLightComponent,right,Vector3.Cross(right,axis),
                    Photometry.Doors(c as RectLightComponent),profile,cookie is {Valid:true} ? new(cookie,true) : null,
                    radius,c is not LocalLightComponent {BakeMode:LightBakeMode.Stationary},channels,
                    float.IsFinite(cookieScale) ? Math.Clamp(cookieScale,.01f,64) : 1);
                if (c is not RectLightComponent rect)
                {
                    result.Add(source);
                    continue;
                }
                // The raster path uses two Gaussian samples per emitter dimension.
                // Split the flux once and trace each visibility ray independently.
                const float gaussian=.5f*.57735027f;
                var dx=source.Right*(gaussian*Math.Clamp(rect.Width,.01f,1000));
                var dy=source.Up*(gaussian*Math.Clamp(rect.Height,.01f,1000));
                for (int q=0;q<4;q++)
                    result.Add(source with
                    {
                        Position=source.Position+((q&1)==0?-dx:dx)+((q&2)==0?-dy:dy),
                        Color=source.Color*.25f
                    });
            }
        }
        return result;
    }

    // Objects with live geometry, animation, scripts or physics are probe receivers.
    static bool Static(GameObject obj, bool strict)
    {
        if (!obj.ActiveInHierarchy || obj.Meshes.Count == 0 || obj.Meshes.Any(m => m.Pose != null)) return false;
        var renderer=obj.Get<MeshRendererComponent>();
        if (renderer is {Enabled:false} or {BakeMode:LightBakeMode.Movable}) return false;
        if (strict && obj.Get<ColliderComponent>() is not { Static:true }) return false;
        if (renderer is {BakeMode:LightBakeMode.Static or LightBakeMode.Stationary}) return true;
        for (GameObject? parent = obj; parent != null; parent = parent.Parent)
            if (parent.Components.Any(c => c.Enabled && c is RigidBodyComponent or AnimatorComponent or
                ScriptComponent or RotateComponent or BobComponent or TimelineComponent or Graphic2DComponent or WaterFlowComponent
                or CharacterComponent or NavAgentComponent or FabricComponent or SuspendedMotionComponent or WaterFloatComponent
                or MeshRendererComponent {BakeMode:LightBakeMode.Movable})) return false;
        return true;
    }

    public static void Clear(Scene scene)
    {
        stagedBakes.Remove(scene);
        foreach (var obj in scene.Objects)
        {
            obj.Components.RemoveAll(c => c is BakedSurfaceComponent or BakedProbesComponent);
            foreach (var c in obj.Components)
            {
                if (c is ReflectionProbeComponent reflection) reflection.Capture = null;
                if (c is LightProbeVolumeComponent volume) volume.Capture = null;
            }
        }
    }

    public static void Apply(Scene target, Scene baked)
    {
        if (target.Objects.Count != baked.Objects.Count || !target.Objects.Zip(baked.Objects)
            .All(pair => pair.First.Name == pair.Second.Name && pair.First.World == pair.Second.World))
            throw new InvalidOperationException("场景已更改，请重新烘焙。");
        if (ReferenceEquals(target,baked)) return;
        if (stagedBakes.TryGetValue(baked,out var stage) && Fingerprint(target,stage.Settings)!=stage.Fingerprint)
            throw new InvalidOperationException("场景光照、探针、材质或静态几何已更改，请重新烘焙。");
        for (int i=0;i<target.Objects.Count;i++)
            if (!target.Objects[i].Components.OfType<LightVolumeComponent>().Select(c => (c.GetType(),c.Size))
                .SequenceEqual(baked.Objects[i].Components.OfType<LightVolumeComponent>().Select(c => (c.GetType(),c.Size))))
                throw new InvalidOperationException("探针区域已更改，请重新烘焙。");
        Clear(target);
        for (int i=0;i<target.Objects.Count;i++)
        {
            foreach (var c in baked.Objects[i].Components)
                if (c is BakedSurfaceComponent or BakedProbesComponent) target.Objects[i].Components.Add(c.Clone());
            foreach (var pair in target.Objects[i].Components.OfType<LightVolumeComponent>()
                .Zip(baked.Objects[i].Components.OfType<LightVolumeComponent>()))
            {
                if (pair.First is ReflectionProbeComponent a && pair.Second is ReflectionProbeComponent b) a.Capture = b.Capture;
                if (pair.First is LightProbeVolumeComponent x && pair.Second is LightProbeVolumeComponent y) x.Capture = y.Capture;
            }
        }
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
        if (settings.DiffuseBounces is < 1 or > BakeSettings.MaxDiffuseBounces)
            throw new ArgumentOutOfRangeException(nameof(settings.DiffuseBounces));
        bool multiBounce = settings.DiffuseBounces > 1;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(settings.TimeLimitSeconds));
        var token = limit.Token;
        long deadline = Stopwatch.Frequency*(long)settings.TimeLimitSeconds;
        void CheckBudget()
        {
            // During a CPU-heavy parallel bake the timer callback can be delayed.
            // Check wall time as well, especially before publishing any results.
            if (!token.IsCancellationRequested && timer.ElapsedTicks>=deadline) limit.Cancel();
            token.ThrowIfCancellationRequested();
        }
        CheckBudget();
        var light = World.FindPrimaryLight(scene) ?? throw new InvalidOperationException("请先启用一盏平行光。");
        Vector3 sun = World.Sun(light);
        var env = light.Get<EnvironmentComponent>();
        var sky = env?.Panorama is { Valid:true } panorama ? new LightSampling(panorama,true) : null;
        var directional = light.GetComponent<LightComponent>();
        var solar = (env?.SunRadiance / 4 ?? Vector3.One) *
            (directional?.Color ?? Vector3.One) * (directional?.Intensity ?? 1);
        var lights = BakeLights(scene,settings.AssetRoot);
        var inputs = new BakeInputs(scene,settings,lights,token);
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
                    slot?.AlphaMode is MaterialAlphaMode.Blend or MaterialAlphaMode.Overlay || tint.W < .99f) continue;
                var v = mesh.Vertices;
                TextureMap? albedo = slot?.Albedo;
                if (albedo == null && mesh.BaseColorBgra is { } raw)
                    albedo = new("Albedo",mesh.TextureWidth,mesh.TextureHeight,raw);
                var surface = new BakeMaterial(o,mesh,slot,albedo);
                for (int i=0;i+2<mesh.Indices.Length;i+=3)
                {
                    if ((i & 1023)==0) CheckBudget();
                    if (geometry.Count >= 2_000_000) throw new InvalidDataException("烘焙超过 200 万个三角形，请缩小静态集合。");
                    var x = v[mesh.Indices[i]]; var y = v[mesh.Indices[i+1]]; var z = v[mesh.Indices[i+2]];
                    var a = Vector3.Transform(x.Position,world);
                    var b = Vector3.Transform(y.Position,world);
                    var c = Vector3.Transform(z.Position,world);
                    var n = Vector3.Cross(b-a,c-a);
                    if (n.LengthSquared() < 1e-15f || !float.IsFinite(n.LengthSquared())) continue;
                    if (Vector3.Dot(n,Vector3.TransformNormal(x.Normal+y.Normal+z.Normal,normals)) < 0) n = -n;
                    var color = (x.Color+y.Color+z.Color)*tint/3;
                    var face = new Face(a,b,c,Vector3.Normalize(n),LightSampling.Linear(new(color.X,color.Y,color.Z)),
                        caster,i,surface);
                    lower=Vector3.Min(lower,face.Min); upper=Vector3.Max(upper,face.Max);
                    geometry.Add(face);
                }
            }
            if (geometry.Count > start && o.Get<MeshRendererComponent>()?.BakeMode!=LightBakeMode.Stationary)
                shapes.Add((o,start,geometry.Count,lower,Vector3.Max(upper-lower,new(.0001f))));
        }
        if (geometry.Count == 0) throw new InvalidOperationException("没有可烘焙的静态不透明网格。");
        long bytes = shapes.Count * (long)size*size*24;
        if (bytes > (128L<<20)) throw new InvalidDataException("光照贴图超过 128 MiB，请降低质量或缩小静态集合。");
        var faces = geometry.ToArray();
        var tree = new Tree(faces,0,faces.Length,token);
        Vector3 Trace(Vector3 p, Vector3 d, float max, bool reflection, out bool hit,
            out Vector3 highlights, out Scatter scatter)
        {
            highlights=default;
            scatter=default;
            int index = tree.Ray(faces,p,d,max,out float distance,out var bary);
            hit = index >= 0;
            if (!hit) return sky == null ?
                Vector3.Lerp(new(.19f,.17f,.16f),new(.58f,.73f,.94f),.5f+d.Y*.5f)*
                    (multiBounce ? Math.Max(0,env?.SkyBrightness ?? 1) : 1) :
                sky.Panorama(d,(env!.SkyRotation*GameObject.Rad))*env.SkyBrightness;
            ref readonly var f = ref faces[index];
            var pos = p + d*distance;
            var material=f.Surface;
            var color=f.Color;
            var normal=f.N;
            Vector3 glow=color;
            float ao=1, metal=material.Metal, rough=material.Rough;
            if (material.Albedo != null || material.Glow != null || material.Normal != null || material.Orm != null)
            {
                var first=material.Coordinates(f,false);
                var second=material.Flags==0 ? first : material.Coordinates(f,true);
                var uv=first.At(bary);
                var uv2=second.At(bary);
                if (material.Albedo != null) color*=material.Albedo.Sample(uv.X,uv.Y,true);
                // ImportGlow has already folded the linear emissive tint into this texture.
                // It is independent of base colour, occlusion and metallic response.
                var emissive=(material.Flags & SecondaryMaps.Emissive)!=0 ? uv2 : uv;
                glow=material.Glow?.Sample(emissive.X,emissive.Y,true) ?? color;
                if (material.Normal != null)
                    normal=(material.Flags & SecondaryMaps.Normal)!=0 ?
                        ShadingNormal(f,second,uv2) : ShadingNormal(f,first,uv);
                if (material.Orm is { } orm)
                {
                    var mr=(material.Flags & SecondaryMaps.MetallicRoughness)!=0 ? uv2 : uv;
                    var occlusion=(material.Flags & SecondaryMaps.Occlusion)!=0 ? uv2 : uv;
                    var packed=orm.Sample(mr.X,mr.Y,true);
                    ao=mr==occlusion ? packed.X : orm.Sample(occlusion.X,occlusion.Y,true).X;
                    metal*=packed.Z;
                    rough=Math.Max(.095f,rough*packed.Y);
                }
            }
            // Offset on the incoming side of thin geometry. A normal map must never
            // launch a continuation ray or a light visibility test through a wall.
            var geometric=f.N;
            if (multiBounce && Vector3.Dot(f.N,d)>0)
            {
                geometric=-geometric;
                normal=-normal;
            }
            pos += geometric*.001f;
            if (multiBounce)
            {
                var reflectance=Vector3.Clamp(color,Vector3.Zero,Vector3.One)*
                    (BounceGain*Math.Clamp(1-metal,0,1)*Math.Clamp(ao,0,1));
                scatter=new(pos,geometric,normal,reflectance);
            }
            float nl = MathF.Max(0,Vector3.Dot(normal,sun));
            if (multiBounce && Vector3.Dot(geometric,sun)<=0) nl=0;
            if (settings.Shadows && nl > 0 && tree.Ray(faces,pos,sun,float.MaxValue)>=0) nl=0;
            // The old fill approximates missing secondary illumination. Keep it only
            // on the compatibility path, never at each vertex of a traced light path.
            var irradiance = new Vector3(multiBounce ? 0 : .16f*ao) + solar*(.72f*nl);
            var f0=Vector3.Lerp(new(.04f),color,metal);
            if (reflection) highlights=solar*(.72f*MathF.PI)*Specular(f0,rough,normal,-d,sun,nl);
            foreach (var local in lights)
            {
                if ((local.Channels&material.Channels)==0) continue;
                Vector3 ray = local.Position-pos;
                float length = ray.Length();
                if (length >= local.Range || length < .0001f) continue;
                ray /= length;
                float facing = Vector3.Dot(ray,normal);
                if (facing <= 0 || (multiBounce && Vector3.Dot(geometric,ray)<=0)) continue;
                float angular = local.Attenuation(-ray);
                if (angular<=0 || (settings.Shadows && local.Shadow &&
                    tree.Ray(faces,pos,ray,length)>=0)) continue;
                float falloff = 1 - length*length/(local.Range*local.Range);
                var incident=local.Color*local.Distribution(-ray)*
                    (angular*falloff*falloff/Math.Max(.05f,Math.Max(local.Radius*local.Radius,length*length)));
                irradiance+=incident*(facing/MathF.PI);
                if (reflection && local.BakeHighlight) highlights+=incident*Specular(f0,rough,normal,-d,ray,facing);
            }
            return color*(1-metal)*irradiance + glow*material.Emission;
        }

        // Each primary sample continues along one path. For a reflection pixel only,
        // average a small fixed set of paths because it has no other angular samples.
        // There is no branching at subsequent hits and no per-ray heap allocation.
        Vector3 Radiance(Vector3 p, Vector3 d, float max, uint seed, int sample, int count,
            ref long rays, out bool hit, out Vector3 highlights, bool reflection=false)
        {
            var direct=Trace(p,d,multiBounce ? float.MaxValue : max,reflection,out hit,out highlights,out var first);
            if (!multiBounce || !hit) return direct;
            int paths=reflection ? count : 1;
            Vector3 extra=default;
            for (int i=0;i<paths;i++)
            {
                Scatter current=first;
                Vector3 weight=Vector3.One;
                for (int depth=1;depth<settings.DiffuseBounces;depth++)
                {
                    weight*=current.Reflectance;
                    if (Math.Max(weight.X,Math.Max(weight.Y,weight.Z))<1f/1024) break;
                    token.ThrowIfCancellationRequested();
                    var ray=DiffuseDirection(current.Normal,unchecked(seed+0x9e3779b9u*(uint)depth),sample+i,count);
                    if (Vector3.Dot(ray,current.GeometricNormal)<=0) break;
                    rays++;
                    var incoming=Trace(current.Origin,ray,float.MaxValue,false,out bool found,out _,out current);
                    extra+=weight*incoming;
                    if (!found) break;
                }
            }
            return direct+extra/paths;
        }
        static byte Pack(float v) => (byte)Math.Clamp((int)(v*255+.5f),0,255);
        static void Write(byte[] pixels,int k,Vector3 rgb,float visibility)
        {
            pixels[k]=Pack(rgb.Z); pixels[k+1]=Pack(rgb.Y); pixels[k+2]=Pack(rgb.X); pixels[k+3]=Pack(visibility);
        }
        var maps = new BakedSurfaceComponent[shapes.Count];
        long secondaryRays=0;
        int done=0, reusedReceivers=0, reusedProbes=0;
        Parallel.For(0,shapes.Count,new ParallelOptions { CancellationToken=token,
            MaxDegreeOfParallelism=Math.Clamp(Environment.ProcessorCount-1,1,8) }, index =>
        {
            var item = shapes[index];
            var stamp=inputs.Surface(item.Min,item.Span,index);
            if (settings.Incremental && item.Obj.Get<BakedSurfaceComponent>() is { Lightmap:{Valid:true} } cached &&
                cached.Fingerprint==stamp && cached.Transform==item.Obj.World &&
                cached.Lightmap.Width==size*3 && cached.Lightmap.Height==size*2)
            {
                maps[index]=cached;
                Interlocked.Increment(ref reusedReceivers);
                progress?.Report(Interlocked.Increment(ref done)*90/shapes.Count);
                return;
            }
            long localRays=0;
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
                    if ((x & 15)==0) CheckBudget();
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
                        uint seed=unchecked((uint)pos+0x85ebca6bu*(uint)index);
                        var incoming=Radiance(p,d,12,seed,sample,count,ref localRays,out bool hit,out _);
                        ambient+=hit ? incoming*BounceGain : incoming;
                    }
                    Write(pixels,pos*4,ambient/count,shadow ? 0 : 1);
                }
            }
            for (int p=0;p<depths.Length;p++)
                if (float.IsNegativeInfinity(depths[p])) Write(pixels,p*4,new(.45f,.49f,.53f),1);
            maps[index]=new(){ Lightmap=new("静态光照",width,size*2,pixels), Minimum=item.Min, Span=item.Span,
                Transform=item.Obj.World, Direction=sun, Fingerprint=stamp };
            Interlocked.Add(ref secondaryRays,localRays);
            progress?.Report(Interlocked.Increment(ref done)*90/shapes.Count);
        });
        var probes = new List<BakedProbe>();
        BakedProbe CaptureAt(Vector3 p,BakedProbe? previous)
        {
            int w=size*2;
            if (settings.Incremental && previous is {Reflection:{Valid:true}} &&
                previous.Position==p && previous.Fingerprint==inputs.Transport &&
                previous.Reflection.Width==w && previous.Reflection.Height==size)
            {
                bytes+=previous.Reflection.StoredByteCount;
                reusedProbes++;
                return previous;
            }
            var pixels = new byte[w*size*4];
            bytes += pixels.Length;
            Vector3 ambient=default;
            float weights=0;
            for(int y=0;y<size;y++)
            {
                CheckBudget();
                var (sy,cy)=MathF.SinCos((.5f-(y+.5f)/size)*MathF.PI);
                for(int i=0;i<w;i++)
                {
                    var (sn,cs)=MathF.SinCos(((i+.5f)/w-.5f)*MathF.Tau);
                    var color=Radiance(p,new(cs*cy,sy,sn*cy),float.MaxValue,(uint)(y*w+i),0,size/8,
                        ref secondaryRays,out _,out var highlights,reflection:true);
                    ambient+=color*cy; weights+=cy;
                    color+=highlights;
                    float peak = Math.Max(color.X,Math.Max(color.Y,color.Z));
                    if (peak <= 1e-15f) continue;
                    int e = Math.Clamp(MathF.ILogB(peak)+1,-127,127);
                    Write(pixels,(y*w+i)*4,color*MathF.ScaleB(256f/255,-e),(e+128)/255f);
                }
            }
            return new(p,ambient/weights,new("反射探针",w,size,pixels) { Radiance=true }) { Fingerprint=inputs.Transport };
        }
        int grid=settings.ProbeAnchor>=0 ? 1 : settings.ProbeGrid;
        for(int z=0;z<grid;z++)
        for(int x=0;x<grid;x++)
        {
            Vector3 p = tree.Lower+(tree.Upper-tree.Lower)*new Vector3((x+.5f)/grid,.5f,(z+.5f)/grid);
            p.Y = tree.Lower.Y + Math.Clamp(p.Y-tree.Lower.Y,1,2);
            if(settings.ProbeAnchor>=0) p=scene.Objects[settings.ProbeAnchor].WorldPosition;
            probes.Add(CaptureAt(p,light.Get<BakedProbesComponent>()?.Probes?.ElementAtOrDefault(probes.Count)));
        }
        var reflections = new List<(ReflectionProbeComponent Probe, BakedProbe Capture)>();
        var volumes = new List<(LightProbeVolumeComponent Volume, BakedLightVolume Capture)>();
        foreach (var obj in scene.Objects)
        {
            if (!obj.ActiveInHierarchy) continue;
            foreach (var component in obj.Components)
            {
                if (component is not LightVolumeComponent { Enabled:true, ValidSize:true }) continue;
                if (component is ReflectionProbeComponent { Panorama:null } reflection &&
                    string.IsNullOrWhiteSpace(reflection.PanoramaPath))
                    reflections.Add((reflection,CaptureAt(obj.WorldPosition,reflection.Capture)));
                if (component is not LightProbeVolumeComponent volume) continue;
                int n=volume.Grid;
                if (settings.Incremental && volume.Capture is { Samples:not null } previous &&
                    previous.Fingerprint==inputs.Transport && previous.Center==obj.WorldPosition &&
                    previous.Size==volume.Size && previous.Grid==n && previous.Samples.Length==n*n*n &&
                    (volume.VisibilityBias>0 ? previous.Clearance?.Length==2*n*n*n : previous.Clearance==null))
                {
                    reusedProbes+=previous.Samples.Length;
                    bytes+=previous.Samples.Length*48+(previous.Clearance?.Length??0)*12;
                    volumes.Add((volume,previous));
                    continue;
                }
                var samples = new LightSample[n*n*n];
                var clearance=volume.VisibilityBias>0 ? new Vector3[2*samples.Length] : null;
                for (int i=0; i<samples.Length; i++)
                {
                    CheckBudget();
                    Vector3 point = obj.WorldPosition + volume.Size *
                        (new Vector3(i%n,i/n%n,i/n/n)/(n-1) - new Vector3(.5f));
                    Vector3 avg=default, sx=default, sy=default, sz=default;
                    if (clearance!=null)
                    {
                        // A trilinear neighbour is at most one cell away on each axis.
                        for (int axis=0;axis<3;axis++)
                        {
                            Vector3 direction=default;
                            direction[axis]=1;
                            float cellSpan=volume.Size[axis]/(n-1);
                            tree.Ray(faces,point,direction,cellSpan,out float positive,out _);
                            tree.Ray(faces,point,-direction,cellSpan,out float negative,out _);
                            clearance[i*2][axis]=positive;
                            clearance[i*2+1][axis]=negative;
                        }
                    }
                    int rays = 4*size;
                    for (int k=0;k<rays;k++)
                    {
                        float h = 1 - 2*(k+.5f)/rays;
                        float r = MathF.Sqrt(1-h*h);
                        var (sin,cos)=MathF.SinCos(k*2.399963f);
                        Vector3 d = new(cos*r,h,sin*r);
                        var value = Radiance(point,d,float.MaxValue,(uint)i,k,rays,ref secondaryRays,out _,out _);
                        avg+=value; sx+=value*d.X; sy+=value*d.Y; sz+=value*d.Z;
                    }
                    // L1 radiance coefficients carry a factor of 3, cosine convolution contributes 2/3.
                    samples[i]=new(avg/rays,sx*(2f/rays),sy*(2f/rays),sz*(2f/rays));
                }
                bytes += samples.Length * 48 + (clearance?.Length??0)*12;
                volumes.Add((volume,new(obj.WorldPosition,volume.Size,n,samples){Clearance=clearance,Fingerprint=inputs.Transport}));
            }
        }
        CheckBudget();
        Clear(scene);
        for(int i=0;i<maps.Length;i++) shapes[i].Obj.Components.Add(maps[i]);
        if (probes.Count>0) light.Components.Add(new BakedProbesComponent { Probes=probes.ToArray() });
        foreach (var pair in reflections) pair.Probe.Capture = pair.Capture;
        foreach (var pair in volumes) pair.Volume.Capture = pair.Capture;
        stagedBakes.AddOrUpdate(scene,new(settings,inputs.Complete));
        progress?.Report(100);
        return new(maps.Length,faces.Length,probes.Count+reflections.Count+volumes.Sum(v=>v.Capture.Samples.Length),
            bytes,timer.Elapsed.TotalSeconds) { SecondaryRays=secondaryRays,ReusedReceivers=reusedReceivers,ReusedProbes=reusedProbes };
    }
}
