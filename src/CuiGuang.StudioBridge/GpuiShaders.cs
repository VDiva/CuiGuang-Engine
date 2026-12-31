using Vortice.D3DCompiler;

// Portable builds can use the D3D compiler present on Windows in place of the SDK's fxc.exe.
// GPUI consumes these through GPUI_SHADERS_DIR, matching gpui_renderer_d3d11 0.3.0's build.rs.
static class GpuiShaders
{
    public static void Build(string sourcePath, string directory)
    {
        Directory.CreateDirectory(directory);
        string source = File.ReadAllText(sourcePath);
        foreach (string module in new[] { "quad", "opaque_quad", "shadow", "path_tile", "underline",
            "monochrome_sprite", "subpixel_sprite", "polychrome_sprite" })
        foreach (var (stage, profile) in new[] { ("vertex","vs"), ("fragment","ps") })
        {
            var code = Compiler.Compile(source, $"{module}_{stage}", sourcePath,
                $"{profile}_4_1", ShaderFlags.OptimizationLevel3);
            File.WriteAllBytes(Path.Combine(directory, $"{module}_{profile}.cso"), code.ToArray());
        }
    }
}
