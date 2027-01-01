using System.Numerics;
using System.Text;
using System.Text.Json.Serialization;
using System.Globalization;

namespace CuiGuang.Core;

public sealed record SurfaceTrack(float Duration, Vector2[] Keys)
{
    public static SurfaceTrack Linear(float duration=2)=>new(duration,[new(0,0),new(.5f,1),new(1,0)]);
    internal void Validate()
    {
        if(Duration is not (>=.05f and <=600) || Keys is not {Length:>=2 and <=5} || Keys[0].X!=0 || Keys[^1].X!=1)
            throw new InvalidDataException("关键帧需要 2 到 5 个控制点，首尾应在周期边界。");
        for(int i=0;i<Keys.Length;i++)
            if(Keys[i].Y is not (>=0 and <=1) || !float.IsFinite(Keys[i].X) || i>0 && Keys[i].X-Keys[i-1].X<.0001f)
                throw new InvalidDataException("材质关键帧应按时间递增，权重在 0 到 1 之间。");
    }
    public float At(float time)
    {
        float u=time/Duration;u-=MathF.Floor(u);
        for(int i=1;i<Keys.Length;i++)
            if(u<=Keys[i].X)
                return float.Lerp(Keys[i-1].Y,Keys[i].Y,(u-Keys[i-1].X)/(Keys[i].X-Keys[i-1].X));
        return Keys[^1].Y;
    }
}

/// <summary>Trusted HLSL emitted from a validated graph. Never load compiled code from an asset.</summary>
public sealed class SurfaceShaderProgram
{
    internal SurfaceShaderProgram() { }
    public string Hlsl { get; internal init; } = "";
    public bool Dynamic { get; internal init; }
    public int OperationCount { get; internal init; }
    public TextureMap[] Textures { get; internal init; } = [];
    public bool UsesParticles { get; internal init; }
    internal Vector4[] Constants { get; init; } = [];
    internal const int ConstantCount = 64 * 3 + 1;
    public bool HasColor { get; internal init; }
    public bool HasMetallic { get; internal init; }
    public bool HasRoughness { get; internal init; }
    public bool HasNormal { get; internal init; }
    public bool HasAO { get; internal init; }
    public bool HasEmission { get; internal init; }
    public bool HasAlpha { get; internal init; }
    public bool HasVertex { get; internal init; }
}

public sealed partial class SurfaceGraph
{
    [JsonIgnore] public bool UsesShader => LiveShader || VertexInput != 0 ||
        Nodes.Any(n => n.Kind >= SurfaceNodeKind.UV) && RequiresShader(Compile());
    bool RequiresShader(Plan plan) => LiveShader || plan.Vertex >= 0 ||
        plan.Ops.Any(op => op.Kind >= SurfaceNodeKind.UV && op.Kind != SurfaceNodeKind.Reroute);
    public SurfaceShaderProgram CompileShader() => Emit(Compile());
    // HLSL helpers mirror the CPU bake, including tileable integer noise and masked mixes.
    const string Helpers = """
cbuffer CgGraphParameters : register(b12) { float4 cgParam[193]; };
#ifndef CG_PARTICLE_GRAPH
static const float3 cgParticleTint = 1, cgVelocityWS = 0, cgCustomData = 0;
static const float cgAge = .5, cgRandom = .5, cgRadius = 1, cgDistance = 1, cgSceneZ = 1;
#endif
float3 cgQuot(float3 x, float3 y) {
    return float3(y.x == 0 ? 0 : x.x/y.x, y.y == 0 ? 0 : x.y/y.y, y.z == 0 ? 0 : x.z/y.z);
}
float3 cgUnit(float3 v) { return dot(v,v) > 1e-12 ? normalize(v) : 0; }
float3 cgSmooth(float3 a, float3 b, float3 v) {
    float3 x = saturate(cgQuot(v-a, b-a)); return x*x*(3-2*x);
}
float cgL(float3 c) { return dot(c,float3(.2126,.7152,.0722)); }
float3 cgRotate(float3 a, float angle) {
    float2 p=a.xy-.5; float s=sin(angle), c=cos(angle);
    return float3(float2(p.x*c-p.y*s,p.x*s+p.y*c)+.5,a.z);
}
float cgHash(uint2 p, uint n) {
    p %= n;
    uint h = p.x*374761393u + p.y*668265263u;
    h = (h ^ (h >> 13)) * 1274126177u;
    return (h ^ (h >> 16)) / 4294967295.0;
}
float cgNoise(float2 p, uint n) {
    uint2 cell = uint2(floor(p)); float2 f = frac(p); f = f*f*(3-2*f);
    return lerp(lerp(cgHash(cell,n),cgHash(cell+uint2(1,0),n),f.x),
        lerp(cgHash(cell+uint2(0,1),n),cgHash(cell+uint2(1,1),n),f.x),f.y);
}
float cgCloud(float2 p, uint n) {
    return (8*cgNoise(p,n)+4*cgNoise(2*p,2*n)+2*cgNoise(4*p,4*n)+cgNoise(8*p,8*n))/15;
}
bool cgBrick(float2 p, float gap) {
    float y=2*p.y; float2 d=abs(frac(float2(p.x+frac(floor(y)*.5),y))*2-1);
    return d.x < 1-gap*.5 && d.y < 1-gap;
}
float3 cgHue(float3 c, float shift) {
    float hi=max(c.x,max(c.y,c.z)),lo=min(c.x,min(c.y,c.z)),d=hi-lo;
    if(d<.000001) return c;
    float h=hi==c.r ? (c.g-c.b)/d : hi==c.g ? 2+(c.b-c.r)/d : 4+(c.r-c.g)/d;
    h=6*frac((h+shift/60)/6); float mid=lo+d*(1-abs(fmod(h,2)-1));
    return h<1 ? float3(hi,mid,lo) : h<2 ? float3(mid,hi,lo) : h<3 ? float3(lo,hi,mid)
        : h<4 ? float3(lo,mid,hi) : h<5 ? float3(mid,lo,hi) : float3(hi,lo,mid);
}
float3 cgOverlay(float3 x, float3 y) {
    return lerp(2*x*y,1-2*(1-x)*(1-y),step(.5,x));
}
void CgSurface(float2 uv, float3 world, float3 normalWS, float3 viewDir, float time,
    out float3 color, out float metallic, out float roughness, out float3 emission,
    out float3 normalTS, out float ao, out float alpha, out float3 offsetWS) {
""";

    SurfaceShaderProgram Emit(Plan plan)
    {
        var textures = new List<TextureMap>();
        var source = new StringBuilder(Helpers).AppendLine();
        // A fixed layout keeps the HLSL stable while dragging values, including constant-folded branches.
        var constants = new Vector4[1 + 3 * plan.Ops.Length];
        constants[0] = new(Metallic, Roughness, Emission, 1);
        static string Ref(int index) => index < 0 ? "float3(0,0,0)" : "cgN" + index.ToString(CultureInfo.InvariantCulture);
        string Sample(SurfaceNode n, string uv, string st)
        {
            if (n.Texture == null) return "float3(1,1,1)";
            // JSON round trips preserve bytes but can split one shared map into several objects.
            int index = textures.FindIndex(t => ReferenceEquals(t, n.Texture) ||
                t.Width == n.Texture.Width && t.Height == n.Texture.Height && t.Bgra.AsSpan().SequenceEqual(n.Texture.Bgra));
            if (index < 0)
            {
                if (textures.Count >= 8) throw NodeError(n.Id, "实时材质最多使用 8 张独立贴图。");
                index = textures.Count;
                textures.Add(n.Texture);
            }
            return $"CgSample({index},{uv}*{st}.xy+{st}.zw)." + (n.SampleAlpha ? "aaa" : "rgb");
        }
        int operations = 0;
        string Curve(SurfaceTrack? track,int offset,string a,string b)
        {
            track??=SurfaceTrack.Linear();
            var keys=track.Keys;
            Vector2 Point(int id)=>keys[Math.Min(keys.Length-1,id)];
            Vector4 Pack(int i)=>new(Point(i).X,Point(i).Y,Point(i+1).X,Point(i+1).Y);
            constants[offset]=Pack(0);constants[offset+1]=Pack(2);
            constants[offset+2]=new(Point(4),track.Duration,0);
            string K(int index)=>$"cgParam[{offset+index/2}]."+(index%2==0?"xy":"zw");
            var time=$"frac(time/cgParam[{offset+2}].z)";
            string mix=K(0)+".y";
            for(int j=1;j<keys.Length;j++)
            {
                var left=K(j-1);var right=K(j);
                mix+=$"+({right}.y-{left}.y)*saturate(({time}-{left}.x)/({right}.x-{left}.x))";
            }
            return $"lerp({a},{b},saturate({mix}))";
        }
        for (int i = 0; i < plan.Ops.Length; i++)
        {
            ref readonly var op = ref plan.Ops[i];
            var n = op.Node;
            int slot = i * 3 + 1;
            constants[slot] = new(op.Color, op.Value);
            constants[slot+1] = new(op.Frequency, op.Weight, 0, 0);
            constants[slot+2] = new(n.UVScale.X,n.UVScale.Y,n.UVOffset.X,n.UVOffset.Y);
            string a = Ref(op.A), b = Ref(op.B), f = $"cgParam[{slot+1}].x", v = $"cgParam[{slot}].w";
            string st = $"cgParam[{slot+2}]";
            string weight = op.Mask < 0 ? $"cgParam[{slot+1}].y" : $"saturate(cgL({Ref(op.Mask)}))";
            string p = $"(frac(uv)*{f})";
            string scalar = $"({v}).xxx";
            string expression = !op.Spatial ? $"cgParam[{slot}].xyz" : op.Kind switch
            {
                SurfaceNodeKind.Texture => Sample(n, "uv",st),
                SurfaceNodeKind.TextureUV => Sample(n, a + ".xy",st),
                SurfaceNodeKind.UV => $"float3(uv*{st}.xy+{st}.zw,0)",
                SurfaceNodeKind.ParticleAge => "cgAge.xxx", SurfaceNodeKind.ParticleColor => "cgParticleTint",
                SurfaceNodeKind.KeyTrack => Curve(n.Track,slot,a,b),
                SurfaceNodeKind.ParticleSpeed => "length(cgVelocityWS).xxx", SurfaceNodeKind.ParticleRandom => "cgRandom.xxx",
                SurfaceNodeKind.ParticlePosition => "world", SurfaceNodeKind.ParticleDirection => "cgUnit(cgVelocityWS)",
                SurfaceNodeKind.ParticleSize => "cgRadius.xxx", SurfaceNodeKind.ParticleData => "cgCustomData",
                SurfaceNodeKind.CameraDistance => "cgDistance.xxx", SurfaceNodeKind.SceneDepth => "cgSceneZ.xxx",
                SurfaceNodeKind.WorldPosition => "world", SurfaceNodeKind.WorldNormal => "normalWS",
                SurfaceNodeKind.ViewDirection => "viewDir", SurfaceNodeKind.Time => $"(time*{v}).xxx",
                SurfaceNodeKind.DepthFade => "CgDepthFade().xxx",
                SurfaceNodeKind.Fresnel => $"pow(1-saturate(dot(normalWS,viewDir)),{v}).xxx",
                SurfaceNodeKind.Panner => $"{a}+float3({st}.xy*time,0)",
                SurfaceNodeKind.Rotator => $"cgRotate({a},6.283185307*time*{v})",
                SurfaceNodeKind.Sine => $"sin({a})", SurfaceNodeKind.Cosine => $"cos({a})",
                SurfaceNodeKind.Abs => $"abs({a})", SurfaceNodeKind.Floor => $"floor({a})",
                SurfaceNodeKind.Fract => $"frac({a})", SurfaceNodeKind.Saturate => $"saturate({a})",
                SurfaceNodeKind.Normalize => $"cgUnit({a})", SurfaceNodeKind.Length => $"length({a}).xxx",
                SurfaceNodeKind.Distance => $"distance({a},{b}).xxx", SurfaceNodeKind.Dot => $"dot({a},{b}).xxx",
                SurfaceNodeKind.Cross => $"cross({a},{b})", SurfaceNodeKind.Step => $"step({a},{b})",
                SurfaceNodeKind.SmoothStep => $"cgSmooth(0,{scalar},{a})",
                SurfaceNodeKind.SignedSubtract => $"{a}-{b}", SurfaceNodeKind.Reroute => a,
                SurfaceNodeKind.Custom or SurfaceNodeKind.Function => op.Formula!.Shader(a,b),
                SurfaceNodeKind.Checker => $"fmod(floor({p}.x)+floor({p}.y),2)<.5?{a}:{b}",
                SurfaceNodeKind.Stripe => $"frac({p}.x)<.5?{a}:{b}",
                SurfaceNodeKind.Gradient => $"lerp({a},{b},frac({p}.x))",
                SurfaceNodeKind.Noise => $"lerp({a},{b},cgNoise({p},(uint){f}))",
                SurfaceNodeKind.Clouds => $"lerp({a},{b},cgCloud({p},(uint){f}))",
                SurfaceNodeKind.Radial => $"lerp({a},{b},saturate(length(2*frac({p})-1)))",
                SurfaceNodeKind.Rings => $"lerp({a},{b},.5-.5*cos(length(2*frac(uv)-1)*{f}*6.283185307))",
                SurfaceNodeKind.Dots => $"length(2*frac({p})-1)<{v}?{a}:{b}",
                SurfaceNodeKind.Bricks => $"cgBrick({p},{v})?{a}:{b}",
                SurfaceNodeKind.Add => op.HasScalar ? $"{a}+{b}" : $"min(1.0,{a}+{b})",
                SurfaceNodeKind.Multiply => $"{a}*{b}", SurfaceNodeKind.Mix => $"lerp({a},{b},{weight})",
                SurfaceNodeKind.Subtract => $"max(0.0,{a}-{b})", SurfaceNodeKind.Divide => $"cgQuot({a},{b})",
                SurfaceNodeKind.Minimum => $"min({a},{b})", SurfaceNodeKind.Maximum => $"max({a},{b})",
                SurfaceNodeKind.Difference => $"abs({a}-{b})", SurfaceNodeKind.Power => $"pow(max(0.0,{a}),{v})",
                SurfaceNodeKind.Threshold => $"step({v},cgL({a})).xxx",
                SurfaceNodeKind.Invert => $"1.0-saturate({a})", SurfaceNodeKind.Grayscale => $"cgL({a}).xxx",
                SurfaceNodeKind.Saturation => $"saturate(lerp(cgL(saturate({a})).xxx,saturate({a}),{v}))",
                SurfaceNodeKind.Contrast => $"saturate((saturate({a})-.5)*{v}+.5)",
                SurfaceNodeKind.Posterize => $"round(saturate({a})*({v}-1))/({v}-1)",
                SurfaceNodeKind.Hue => $"cgHue(saturate({a}),{v})",
                SurfaceNodeKind.Screen => $"1-(1-saturate({a}))*(1-saturate({b}))",
                SurfaceNodeKind.Overlay => $"cgOverlay(saturate({a}),saturate({b}))",
                SurfaceNodeKind.Red => $"{a}.xxx", SurfaceNodeKind.Green => $"{a}.yyy", SurfaceNodeKind.Blue => $"{a}.zzz",
                _ => throw NodeError(n.Id,"无法生成着色器。")
            };
            source.Append("    float3 ").Append(Ref(i)).Append(" = ").Append(expression).AppendLine(";");
            operations += op.Formula?.Count ?? 1;
        }
        string Factor(int id, string channel) => id < 0 ? "cgParam[0]."+channel : $"cgL({Ref(id)})";
        source.AppendLine($"    color = saturate({Ref(plan.Color)});");
        source.AppendLine($"    metallic = saturate({Factor(plan.Metal,"x")});");
        source.AppendLine($"    roughness = saturate({Factor(plan.Rough,"y")});");
        string light = plan.Emissive >= 0 ? $"max(0.0,{Ref(plan.Emissive)})" : "(color*color)";
        source.AppendLine($"    emission = {light}*clamp({Factor(plan.Glow,"z")},0.0,16.0);");
        source.AppendLine("    normalTS = " + (plan.Normal < 0 ? "float3(.5,.5,1)" : $"saturate({Ref(plan.Normal)})") + ";");
        source.AppendLine($"    ao = saturate({Factor(plan.AO,"w")});");
        source.AppendLine($"    alpha = saturate({Factor(plan.Alpha,"w")});");
        source.AppendLine($"    offsetWS = {Ref(plan.Vertex)};");
        source.AppendLine("}");
        return new()
        {
            Hlsl = source.ToString(), Dynamic = plan.Ops.Any(op => op.Dynamic),
            OperationCount = operations, Textures = [.. textures],
            Constants = constants, UsesParticles = plan.Ops.Any(o => o.Kind is >= SurfaceNodeKind.ParticleAge and <= SurfaceNodeKind.SceneDepth),
            HasColor = TintSource == null,
            HasMetallic = plan.Metal >= 0, HasRoughness = plan.Rough >= 0,
            HasNormal = plan.Normal >= 0, HasAO = plan.AO >= 0, HasAlpha = plan.Alpha >= 0,
            HasEmission = plan.Emissive >= 0 || plan.Glow >= 0 || Emission > 0, HasVertex = plan.Vertex >= 0
        };
    }

    static void EvaluatePlan(Plan plan, Span<Vector3> values, in SurfaceContext context)
    {
        var uv = context.UV;
        for (int i = 0; i < plan.Ops.Length; i++)
        {
            ref readonly var op = ref plan.Ops[i];
            if (!op.Spatial) { values[i] = op.Color; continue; }
            Vector3 a = op.A >= 0 ? values[op.A] : Vector3.Zero, b = op.B >= 0 ? values[op.B] : Vector3.Zero;
            float weight = op.Mask >= 0 ? Math.Clamp(Luminance(values[op.Mask]), 0, 1) : op.Weight;
            values[i] = op.Kind switch
            {
                SurfaceNodeKind.Texture => op.Texture?.Sample(uv.X, uv.Y) ?? Vector3.One,
                SurfaceNodeKind.TextureUV => op.Texture?.Sample(a.X, a.Y) ?? Vector3.One,
                SurfaceNodeKind.UV => new(uv * op.Node.UVScale + op.Node.UVOffset, 0),
                SurfaceNodeKind.Time => new(context.Time * op.Value),
                SurfaceNodeKind.ParticleAge => new(context.Particle?.Age ?? .5f),
                SurfaceNodeKind.KeyTrack => Vector3.Lerp(a,b,op.Node.Track?.At(context.Time) ?? 1-MathF.Abs(context.Time-2*MathF.Floor(context.Time/2)-1)),
                SurfaceNodeKind.ParticleColor => context.Particle?.Color ?? Vector3.One,
                SurfaceNodeKind.ParticleRandom => new(context.Particle?.Random ?? .5f),
                SurfaceNodeKind.ParticlePosition => context.World,
                SurfaceNodeKind.ParticleSpeed => new(context.Particle?.Velocity.Length() ?? 0),
                SurfaceNodeKind.ParticleDirection => context.Particle is { } p && p.Velocity.LengthSquared()>1e-12f ? Vector3.Normalize(p.Velocity) : Vector3.Zero,
                SurfaceNodeKind.ParticleSize => new(context.Particle?.Size ?? 1),
                SurfaceNodeKind.ParticleData => context.Particle?.Data ?? Vector3.Zero,
                SurfaceNodeKind.CameraDistance => new(context.Particle?.Distance ?? 1),
                SurfaceNodeKind.SceneDepth => new(context.Particle?.Depth ?? 1),
                SurfaceNodeKind.WorldNormal => context.Normal, SurfaceNodeKind.WorldPosition => context.World,
                SurfaceNodeKind.ViewDirection => context.View, SurfaceNodeKind.DepthFade => new(context.DepthFade),
                SurfaceNodeKind.Fresnel => new(MathF.Pow(1 - Math.Clamp(Vector3.Dot(context.Normal, context.View), 0, 1), op.Value)),
                SurfaceNodeKind.Panner => a + new Vector3(op.Node.UVScale * context.Time, 0),
                SurfaceNodeKind.Rotator => Rotate(a, context.Time * op.Value * MathF.Tau),
                SurfaceNodeKind.Custom or SurfaceNodeKind.Function => op.Formula!.Evaluate(a, b, context),
                _ => Evaluate(op, a, b, weight, uv.X, uv.Y)
            };
        }

        static Vector3 Rotate(Vector3 uv, float angle)
        {
            var (s, c) = MathF.SinCos(angle);
            float u = uv.X - .5f, v = uv.Y - .5f;
            return new(u * c - v * s + .5f, u * s + v * c + .5f, uv.Z);
        }
    }

    public Vector3 EvaluateNode(int id, SurfaceContext context)
    {
        var plan = Compile(id);
        Span<Vector3> values = stackalloc Vector3[plan.Ops.Length];
        EvaluatePlan(plan, values, context);
        return values[plan.Color];
    }
}
