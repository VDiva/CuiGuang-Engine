using System.Text;
using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.D3DCompiler;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    bool writingGBuffer;
    public string? GraphCompileError { get; private set; }
    public int SurfacePixelInstructions { get; private set; }
    public int SurfaceTextureInstructions { get; private set; }
    public long ShaderDiskHits => Interlocked.Read(ref GraphBytecode.Hits);
    public long ShaderCompilations => Interlocked.Read(ref GraphBytecode.Misses);
    public int ResidentGraphs => graphCache.Count;
    ID3D11Buffer? parameters;
    unsafe void BindParameters(SurfaceShaderProgram graph,bool vertex)
    {
        parameters??=Own(_device.CreateBuffer(SurfaceShaderProgram.ConstantCount*16,BindFlags.ConstantBuffer,
            ResourceUsage.Dynamic,CpuAccessFlags.Write));
        var mapped=_context.Map(parameters,0,MapMode.WriteDiscard);
        try {graph.Constants.AsSpan().CopyTo(new Span<System.Numerics.Vector4>(mapped.DataPointer.ToPointer(),SurfaceShaderProgram.ConstantCount));}
        finally {_context.Unmap(parameters,0);}
        _context.PSSetConstantBuffer(12,parameters);
        if(vertex)_context.VSSetConstantBuffer(12,parameters);
    }
    sealed record GraphPass(ID3D11PixelShader? Pixel, ID3D11VertexShader? Vertex,
        int Instructions, int Samples, string? Error) : IDisposable
    {
        public void Dispose() { Pixel?.Dispose(); Vertex?.Dispose(); }
    }
    readonly Dictionary<(string Code, bool Deferred, string Vertex),GraphPass> graphCache = [];
    public bool BackgroundGraphCompilation {get;set;}
    public bool CompilingSurface {get;private set;}
    sealed record GraphCode(ReadOnlyMemory<byte> Pixel,ReadOnlyMemory<byte> Vertex,int Instructions,int Samples,string? Error);
    Task<GraphCode>? building;
    (string Code,bool Deferred,string Vertex) compiling;
    string? graphSceneSource;

    public bool MaterialHeatmap { get; set; }
    readonly (int Instructions,int Samples) baseStats;
    // The whole pixel stage includes the shared BRDF and scene lighting.
    static (int Instructions, int Samples) ShaderStats(ReadOnlySpan<byte> bytes)
    {
        using var reflection=Compiler.Reflect<Vortice.Direct3D11.Shader.ID3D11ShaderReflection>(bytes);
        var desc=reflection.Description;
        return ((int)desc.InstructionCount, (int)(desc.TextureNormalInstructions+desc.TextureLoadInstructions+
            desc.TextureCompInstructions+desc.TextureBiasInstructions+desc.TextureGradientInstructions));
    }

    static string GraphSource(SurfaceShaderProgram graph)
    {
        var b = new StringBuilder("#define CG_GRAPH 1\n");
        void Set(string key,bool yes) { if (yes) b.Append("#define CG_").Append(key).AppendLine(" 1"); }
        Set("GRAPH_COLOR",graph.HasColor);
        Set("GRAPH_NORMAL",graph.HasNormal);
        Set("GRAPH_METAL",graph.HasMetallic);
        Set("GRAPH_ROUGH",graph.HasRoughness);
        Set("GRAPH_AO",graph.HasAO);
        Set("GRAPH_ALPHA",graph.HasAlpha);
        Set("GRAPH_EMISSION",graph.HasEmission);
        Set("VERTEX_OFFSET",graph.HasVertex);
        b.AppendLine("""
            Texture2D<float4> CgTextures[8] : register(t80);
            float4 CgSample(int i,float2 uv)
            {
            #ifdef CG_IN_VERTEX
                return CgTextures[i].SampleLevel(BaseColorSampler,uv,0);
            #else
                return CgTextures[i].Sample(BaseColorSampler,uv);
            #endif
            }
            static float cgGap=1;
            float CgDepthFade() { return cgGap; }
            struct CgValues
            {
                float3 color; float metal; float rough; float3 emission;
                float3 normalTS; float ao; float alpha; float3 offsetWS;
            };
            """);
        b.AppendLine(graph.Hlsl);
        b.AppendLine("""
            CgValues CgEvaluate(float2 uv,float3 pos,float3 n,float3 view)
            {
                CgValues val;
            #ifndef CG_IN_VERTEX
                if (RenderFlags.x > .5)
                {
                    float4 projected=mul(float4(pos,1),ViewProjection);
                    float2 ndc=projected.xy/projected.w;
                    uint w,h;
                    PostDepth.GetDimensions(w,h);
                    float depth=PostDepth.Load(int3((ndc*float2(.5,-.5)+.5)*float2(w,h),0));
                    float4 hit=mul(float4(ndc,depth,1),InverseViewProjection);
                    cgGap=depth<=0 || depth>=1 ? 1 : saturate(length(hit.xyz/hit.w-pos));
                }
            #endif
                CgSurface(uv,pos,n,view,CameraTime.w,val.color,val.metal,val.rough,val.emission,
                          val.normalTS,val.ao,val.alpha,val.offsetWS);
                return val;
            }
            """);
        return b.ToString();
    }

    static GraphCode CompileGraph(string scene,string code,bool deferred,string vertex)
    {
        try
        {
            bool particle=vertex=="@particles";
            string source=scene.Replace("// CG_GRAPH_PROGRAM",code,StringComparison.Ordinal);
            var compiled=GraphBytecode.Compile(source,particle ? "PS" : deferred ? "PSGBuffer" : "PSMain","ps_5_0");
            var (instructions, samples)=ShaderStats(compiled.Span);
            var vs=vertex.Length==0 || particle ? default : GraphBytecode.Compile(
                "#define CG_IN_VERTEX 1\n"+source,vertex,"vs_5_0");
            return new(compiled,vs,instructions,samples,null);
        }
        catch(Exception ex){return new(default,default,0,0,ex.GetBaseException().Message);}
    }

    GraphPass UploadGraph(GraphCode code)
    {
        if(code.Error!=null)return new(null,null,0,0,code.Error);
        ID3D11PixelShader? pixel=null;
        try
        {
            pixel=_device.CreatePixelShader(code.Pixel.Span);
            var vs=code.Vertex.IsEmpty?null:_device.CreateVertexShader(code.Vertex.Span);
            return new(pixel,vs,code.Instructions,code.Samples,null);
        }
        catch(Exception ex)
        {
            pixel?.Dispose();
            // A malformed material must not take down the rest of the scene.
            return new(null,null,0,0,ex.GetBaseException().Message);
        }
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SurfaceShaderProgram,string> graphSources=new();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SurfaceShaderProgram,string> particleSources=new();
    string? particleSceneSource;
    GraphPass? BindGraph(SurfaceShaderProgram graph,bool skinned,bool instanced,bool particle=false)
    {
        void Insert((string Code,bool Deferred,string Vertex) target,GraphCode code)
        {
            if (graphCache.Count>=32)
            {
                var oldest=graphCache.First();
                oldest.Value.Dispose();
                graphCache.Remove(oldest.Key);
            }
            graphCache[target]=UploadGraph(code);
        }
        if(building is {IsCompleted:true})
        {
            Insert(compiling,building.Result);
            building=null;
        }
        var key=particle ? (particleSources.GetValue(graph,ParticleSource),false,"@particles")
            : (graphSources.GetValue(graph,GraphSource),writingGBuffer,
                graph.HasVertex ? skinned ? "VSSkin" : instanced ? "VSBatch" : "VSMain" : "");
        if (!graphCache.TryGetValue(key,out var shader))
        {
            var scene=particle ? (particleSceneSource ??= ShaderLibrary.Read("Particles")) :
                (graphSceneSource ??= ShaderLibrary.Source("Scene", profile.ToString(), 1, ShaderLibrary.Read));
            if (BackgroundGraphCompilation)
            {
                // Use baked slots during a drag. Only one compilation can be in flight.
                if(building==null)
                {
                    compiling=key;
                    building=Task.Run(()=>CompileGraph(scene,key.Item1,key.Item2,key.Item3));
                }
                CompilingSurface=true;
                return null;
            }
            Insert(key,CompileGraph(scene,key.Item1,key.Item2,key.Item3));
            shader=graphCache[key];
        }
        GraphCompileError??=shader.Error;
        if (shader.Pixel==null) return null;
        SurfacePixelInstructions=shader.Instructions;
        SurfaceTextureInstructions=shader.Samples;
        BindParameters(graph,shader.Vertex!=null);
        for (int i=0;i<Math.Min(8,graph.Textures.Length);++i)
        {
            var resource=MapTexture(graph.Textures[i])??_white;
            _context.PSSetShaderResource(80u+(uint)i,resource);
            if (shader.Vertex!=null) _context.VSSetShaderResource(80u+(uint)i,resource);
        }
        _context.PSSetShader(shader.Pixel);
        if (shader.Vertex!=null) _context.VSSetShader(shader.Vertex);
        return shader;
    }
}
