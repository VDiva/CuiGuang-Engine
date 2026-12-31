using System.Reflection.Metadata;
using System.IO;
using System.Reflection;
using System.Text;
using CuiGuang.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CuiGuang.Editor;

static class GameCompiler
{
    public record Issue(string Message, string? File, int Line);
    public record Result(byte[]? Assembly, Issue[] Issues);
    static readonly UsingDirectiveSyntax[] LegacyUsings = CSharpSyntaxTree.ParseText(
        "using CuiGuang; using CuiGuang.Core; using System; using System.Collections; using System.Collections.Generic; using System.Linq; using System.Numerics;")
        .GetCompilationUnitRoot().Usings.ToArray();

    // A project may contain both old scripts relying on implicit imports and
    // migrated scripts using UnityEngine.Vector3, Debug, GameObject and others.
    // Add imports without newlines so diagnostics retain source line numbers.
    static SyntaxTree ReadScript(string file)
    {
        var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file, encoding: Encoding.UTF8);
        var root = tree.GetCompilationUnitRoot();
        if (root.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u => u.Alias == null &&
            u.Name?.ToString() is "UnityEngine" or "global::UnityEngine"))
            return tree;
        return tree.WithRootAndOptions(root.AddUsings(LegacyUsings), tree.Options);
    }
    static readonly Lazy<MetadataReference[]> references = new(() =>
    {
        var names = new[] { "System.Runtime", "System.Collections", "System.Linq", "System.Console", "System.Numerics.Vectors",
            "System.Runtime.Extensions", "System.ObjectModel", "System.Collections.Concurrent", "System.Threading",
            "System.Threading.Tasks","System.IO","System.Net.Primitives","System.Net.Sockets","System.Text.Json", "netstandard" };
        return names.Select(n => Assembly.Load(n)).Append(typeof(object).Assembly).Append(typeof(Scene).Assembly)
            .Distinct().Select(Reference).ToArray();
    });

    // Raw metadata also works when the editor is distributed as a single-file app.
    static unsafe MetadataReference Reference(Assembly assembly)
    {
        if (!assembly.TryGetRawMetadata(out byte* blob, out int size))
            throw new InvalidOperationException("无法读取程序集 " + assembly.GetName().Name);
        return AssemblyMetadata.Create(ModuleMetadata.CreateFromMetadata((IntPtr)blob, size)).GetReference();
    }

    // Semantic analysis is shared by the add-component panel and the compiler.
    // The panel never emits or loads project assemblies.
    internal static CSharpCompilation Analyze(IEnumerable<string> sources) =>
        CSharpCompilation.Create("CuiGuangGame_" + Guid.NewGuid().ToString("N"), sources.Select(ReadScript), references.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));

    public static Result Compile(string[] sources)
    {
        if (sources.Length == 0) return new(null, []);
        var compilation = Analyze(sources);
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        var errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(50).Select(d =>
        {
            var loc = d.Location.GetLineSpan();
            return new Issue(d.Id + "  " + d.GetMessage(), loc.Path, loc.StartLinePosition.Line + 1);
        }).ToArray();
        return new(result.Success ? stream.ToArray() : null, errors);
    }

    public static string CreateIdeProject(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        root = Path.GetFullPath(root);
        var assets = Path.Combine(root,"Assets");
        if (!Directory.Exists(assets)) throw new DirectoryNotFoundException("项目缺少 Assets 目录 · " + assets);
        var installed = Path.Combine(AppContext.BaseDirectory, "CuiGuang.Core.dll");
        if (!File.Exists(installed)) throw new FileNotFoundException("找不到编辑器附带的 CuiGuang.Core.dll · " + installed,installed);
        string file = Path.Combine(root, "CuiGuang.Game.csproj");
        var current = new FileInfo(file);
        byte[]? original = null;
        if (current.Exists)
        {
            if (current.Length > 256*1024 || current.Attributes.HasFlag(FileAttributes.ReparsePoint)) return file;
            original = File.ReadAllBytes(file);
            if (!GeneratedIdeProject(Encoding.UTF8.GetString(original))) return file;
        }

        // A global Using applies to every script. In a mixed project the native
        // scripts use explicit imports to avoid shadowing UnityEngine names.
        var options = new EnumerationOptions { RecurseSubdirectories = true,
            IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };
        bool unity = Directory.EnumerateFiles(assets,"*.cs",options).Any(ImportsUnity);
        var bytes = Encoding.UTF8.GetBytes(IdeProjectText(installed,unity));
        if (original != null && original.AsSpan().SequenceEqual(bytes)) return file;

        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp,FileMode.CreateNew,FileAccess.Write)) output.Write(bytes);
            // Do not replace a project created or edited while the script scan was running.
            bool replace = original != null && File.Exists(file);
            if (replace && !original.AsSpan().SequenceEqual(File.ReadAllBytes(file))) return file;
            File.Move(temp,file,overwrite:replace);
            return file;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    static bool ImportsUnity(string file)
    {
        var text = File.ReadAllText(file);
        return text.Contains("UnityEngine",StringComparison.Ordinal) &&
            CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot().DescendantNodes().OfType<UsingDirectiveSyntax>()
                .Any(u => u.Alias == null && u.Name?.ToString() is "UnityEngine" or "global::UnityEngine");
    }

    static string IdeProjectText(string installed, bool unity)
    {
        // Escape MSBuild syntax before XML. In particular a literal %xx or
        // $(...) in the installation directory must not change the HintPath.
        var escaped = new StringBuilder();
        foreach (char ch in installed)
            if ("%$@();'*?".Contains(ch)) escaped.Append('%').Append(((int)ch).ToString("X2"));
            else escaped.Append(ch);
        string path = System.Security.SecurityElement.Escape(escaped.ToString());
        var imports = unity ? "" : string.Join("\n    ", LegacyUsings.Select(u => $"<Using Include=\"{u.Name}\" />"));
        var project = $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <EnableDefaultItems>false</EnableDefaultItems>
                <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
                <ImplicitUsings>disable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="Assets/**/*.cs" />
                {imports}
                <Reference Include="CuiGuang.Core"><HintPath>{path}</HintPath></Reference>
              </ItemGroup>
            </Project>
            """;
        return MarkIdeProject(project.ReplaceLineEndings("\n"));
    }

    const string IdeMarker = "<!-- CuiGuang generated project ";
    static string MarkIdeProject(string project) =>
        IdeMarker + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(project))) + " -->\n" + project;

    static bool GeneratedIdeProject(string text)
    {
        if (text.StartsWith(IdeMarker,StringComparison.Ordinal))
        {
            int line = text.IndexOf('\n');
            return line >= 0 && text == MarkIdeProject(text[(line+1)..]);
        }

        // Old editors wrote no marker. Recognize only their exact templates,
        // including both historical indentations of the second Using line.
        text = text.ReplaceLineEndings("\n");
        int start = text.IndexOf("<HintPath>",StringComparison.Ordinal);
        int end = text.IndexOf("</HintPath>",StringComparison.Ordinal);
        if (start < 0 || end <= start + "<HintPath>".Length) return false;
        string path = text[(start+"<HintPath>".Length)..end];
        if (!Path.IsPathFullyQualified(path) || Path.GetFileName(path) != "CuiGuang.Core.dll" ||
            System.Security.SecurityElement.Escape(System.Net.WebUtility.HtmlDecode(path)) != path) return false;
        bool unity = text.Contains("<ImplicitUsings>disable</ImplicitUsings>",StringComparison.Ordinal);
        string imports = unity ? "" : "<Using Include=\"CuiGuang\" /><Using Include=\"CuiGuang.Core\" />\n" +
            "<Using Include=\"System.Numerics\" /><Using Include=\"System.Collections\" />";
        var old = $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
                <ImplicitUsings>{(unity ? "disable" : "enable")}</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="Assets/**/*.cs" />
                {imports}
                <Reference Include="CuiGuang.Core"><HintPath>{path}</HintPath></Reference>
              </ItemGroup>
            </Project>
            """;
        old = old.ReplaceLineEndings("\n");
        return text == old || text == old.Replace("\n<Using ","\n    <Using ");
    }
}
