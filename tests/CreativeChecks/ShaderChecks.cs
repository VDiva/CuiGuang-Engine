using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using CuiGuang.Core;

internal static class ShaderChecks
{
    [DllImport("d3dcompiler_47.dll", ExactSpelling = true)]
    static extern int D3DCompile(byte[] code, nuint length, string name, IntPtr defines, IntPtr include, string entry,
        string target, uint flags, uint effectFlags, out IntPtr result, out IntPtr errors);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate IntPtr Pointer(IntPtr blob);

    static void Compile(string name, SurfaceShaderProgram program, bool vertex = false)
    {
        if (!OperatingSystem.IsWindows()) return;
        string shader = "float4 CgSample(int i,float2 uv){return float4(uv,1,1);}\nfloat CgDepthFade(){return .6;}\n"
            + program.Hlsl + "\nfloat4 main(float4 p:POSITION):" + (vertex ? "SV_Position" : "SV_Target") + """

            {
                float3 color,emission,n,offset; float m,r,ao,a;
                CgSurface(p.xy,p.xyz,p.yzw,p.zxy,p.w,color,m,r,emission,n,ao,a,offset);
                return float4(color + emission + offset + n + (m+r+ao).xxx,a);
            }
            """;
        var code = Encoding.UTF8.GetBytes(shader);
        int status = D3DCompile(code, (nuint)code.Length, name, default, default, "main", vertex ? "vs_5_0" : "ps_5_0",
            4, 0, out var blob, out var errors);
        try
        {
            if (status >= 0) return;
            string? message = null;
            if (errors != IntPtr.Zero)
            {
                var address = Marshal.ReadIntPtr(Marshal.ReadIntPtr(errors), 3 * IntPtr.Size);
                var pointer = Marshal.GetDelegateForFunctionPointer<Pointer>(address);
                message = Marshal.PtrToStringAnsi(pointer(errors));
            }
            throw new InvalidOperationException($"{name} HLSL failed: {message ?? status.ToString()}\n{shader}");
        }
        finally
        {
            if (blob != IntPtr.Zero) Marshal.Release(blob);
            if (errors != IntPtr.Zero) Marshal.Release(errors);
        }
    }

    public static void Run()
    {
        static void Check(bool valid, string name)
        {
            if (!valid) throw new InvalidOperationException(name);
        }
        var graph = SurfaceGraph.Create();
        Check(!graph.UsesShader && graph.BuildSlot(null, 4).Shader == null, "legacy material stays baked");
        var routed = graph.Copy();
        routed.Nodes.Add(new() { Id = 4, A = routed.Output, Kind = SurfaceNodeKind.Reroute });
        routed.Output = 4;
        Check(!routed.UsesShader && routed.BuildSlot(null, 4).Shader == null, "wire reroutes do not switch the renderer");
        routed.TintOutput = true;
        routed.Nodes[^1].A = 1;
        var prior = new MaterialSlot { Albedo = new("source", 1, 1, [10, 0, 0, 255]) };
        Check(!routed.CompileShader().HasColor && routed.BuildSlot(prior, 4).Albedo == prior.Albedo,
            "routing the tint through a knot preserves the source image");
        routed.Nodes.Add(new() { Id = 5, Kind = SurfaceNodeKind.Custom, Expression = "1.5 + 0.5" });
        routed.EmissionInput = 5;
        Check(routed.CanDriveEmission(5) && routed.BuildSlot(prior, 4).Emission == 2,
            "constant formulas can drive emission strength without a texture");
        var mapped = new SurfaceGraph { LiveShader = true };
        for (byte i = 1; i <= 9; i++)
        {
            int id = mapped.Nodes.Count + 1;
            mapped.Nodes.Add(new() { Id = id, Kind = SurfaceNodeKind.Texture, Texture = new("test", 1, 1, [i, 100, 150, 200]) });
            if (mapped.Output > 0)
                mapped.Nodes.Add(new() { Id = id + 1, A = mapped.Output, B = id, Kind = SurfaceNodeKind.Multiply });
            mapped.Output = mapped.Nodes.Count;
        }
        bool overLimit = false;
        try { mapped.CompileShader(); }
        catch (InvalidDataException ex) { overLimit = ex.Data["SurfaceNode"] as int? == mapped.Nodes[^2].Id; }
        Check(overLimit, "ninth independent texture identifies the offending node");
        mapped.Nodes[^2].Texture = new("same pixels", 1, 1, [1, 100, 150, 200]);
        mapped.Nodes[^2].SampleAlpha = true;
        Check(mapped.CompileShader().Textures.Length == 8, "identical maps share a shader texture slot across separate sample nodes");
        graph.Nodes[0].Kind = SurfaceNodeKind.UV;
        graph.Nodes[1].Kind = SurfaceNodeKind.WorldNormal;
        var output = graph.Nodes[2];
        foreach (var kind in Enum.GetValues<SurfaceNodeKind>())
        {
            output.Kind = kind;
            if (kind is SurfaceNodeKind.Texture or SurfaceNodeKind.TextureUV)
                output.Texture = new("test", 1, 1, [50, 100, 150, 200]);
            var result = graph.CompileShader();
            Check(result.Hlsl.Contains("void CgSurface") && result.OperationCount >= 1, "generated " + kind);
            Compile(kind.ToString(), result);
        }
        output.Kind=SurfaceNodeKind.KeyTrack;
        output.Track=new(2,[new(0,0),new(.25f,1),new(.45f,.6f),new(.7f,.8f),new(1,0)]);
        var five=graph.CompileShader();
        Compile("five-key material animation",five);
        var trackContext=new SurfaceContext(Vector2.One,Vector3.Zero,Vector3.UnitZ,Vector3.UnitZ,2.5f);
        Check(graph.EvaluateNode(output.Id,trackContext)==Vector3.UnitZ,"track wraps at two seconds");
        output.Track=new(3,[new(0,1),new(.3f,0),new(.46f,.7f),new(.55f,.5f),new(1,1)]);
        Check(five.Hlsl==graph.CompileShader().Hlsl,"moving keyframes only changes constants");
        output.Track=null;
        output.Kind = SurfaceNodeKind.Custom;
        output.Expression = "lerp(a,b,0.5 + 0.5*sin(time))";
        var context = new SurfaceContext(new(.25f, .125f), new(1, 2, 3), Vector3.UnitZ, Vector3.UnitY, MathF.PI / 2);
        Check(graph.UsesShader && graph.EvaluateNode(output.Id, context) == Vector3.UnitZ, "time and normal input");
        graph.VertexInput = output.Id;
        graph.EmissionInput = output.Id;
        graph.NormalInput = 2;
        graph.AlphaInput = graph.OcclusionInput = graph.EmissionMapInput = graph.RoughnessInput = graph.MetallicInput = 1;
        var live = graph.BuildSlot(null, 8).Shader!;
        Check(live is { HasColor: true, HasVertex: true, HasEmission: true, HasNormal: true, HasAO: true,
            HasAlpha: true, HasRoughness: true, HasMetallic: true, Dynamic: true }, "all output flags");
        Compile("dynamic", live, true);
        Compile("dynamic", live);
        graph.EmissionInput = 0;
        output.Kind = SurfaceNodeKind.Function;
        graph.Functions.Add(new("轻波", "float3(uv.x, sin(time)*0.05, depth)"));
        output.FunctionName = "轻波";
        var sample = graph.EvaluateNode(3, context);
        Check(Math.Abs(sample.X - .25f) < .0001f && Math.Abs(sample.Y - .05f) < .0001f && sample.Z == 1, "named function");
        Compile("function", graph.CompileShader(), true);
        string path = Path.Combine(Path.GetTempPath(), $"CuiGuang-functions-{Guid.NewGuid():N}.cgmat");
        try
        {
            output.Collapsed = true;
            output.HeaderColor = 0x743110;
            graph.Comments.Add(new("动态", [1, 2], 0x476879));
            var asset = new MaterialAsset(Vector4.One, 0, .4f, new() { [0] = graph.BuildSlot(null) })
            { Graphs = new() { [0] = graph } };
            asset.Save(path);
            var saved = MaterialAsset.Load(path);
            var back = saved.Graphs[0];
            Check(back.VertexInput == 3 && back.Nodes[2].Collapsed && back.Nodes[2].HeaderColor == 0x743110 &&
                back.Comments[0].Color == 0x476879 && back.Functions.SequenceEqual(graph.Functions) &&
                back.CompileShader().Hlsl == graph.CompileShader().Hlsl, "round-trip source, collapsed state, vertex and shared functions");
        }
        finally { if (File.Exists(path)) File.Delete(path); }
        var clone = graph.Copy();
        clone.Functions[0] = new("轻波", "normalize(abs(a-b)) + smoothstep(0,1,view) / 0");
        Check(graph.Functions[0] != clone.Functions[0] && float.IsFinite(clone.EvaluateNode(3, context).Length()), "safe expression arithmetic");
        Compile("math", clone.CompileShader());
        foreach (string invalid in new[] { "a; return b", "a.xyz", "sin()", "x(2)", "uv+1/2;", "1e999", "((a)", new string('-', 100) + "a" })
        {
            output.FunctionName = null;
            output.Kind = SurfaceNodeKind.Custom;
            output.Expression = invalid;
            bool rejected = false;
            try { graph.CompileShader(); }
            catch (InvalidDataException error) { rejected = error.Data["SurfaceNode"] as int? == 3; }
            Check(rejected, "reject invalid expression at its source");
        }
        Console.WriteLine($"PASS  Live surface programs, safe expressions, named functions and {Enum.GetValues<SurfaceNodeKind>().Length} node kinds" +
            (OperatingSystem.IsWindows() ? " (D3DCompile)" : ""));
    }
}
