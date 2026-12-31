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

    public static Result Compile(string[] sources,bool forExport = false)
    {
        if (sources.Length == 0) return new(null, []);
        // Rebuilding unchanged business code must not produce a new DLL in a resource-only patch.
        var compilation = Analyze(forExport ? sources.Order(StringComparer.OrdinalIgnoreCase) : sources);
        if (forExport)
            compilation = compilation.WithAssemblyName("CuiGuangGame").WithOptions(compilation.Options.WithDeterministic(true));
        var networkIssues = new List<Issue>();
        compilation = NetworkMethods.Rewrite(compilation, networkIssues);
        if (networkIssues.Count != 0) return new(null, networkIssues.Take(50).ToArray());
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

// The editor, Studio bridge and game exporter all emit scripts here. Keep Analyze()
// on the original source so that generated receivers never appear in the inspector.
static class NetworkMethods
{
    const string ReceiverPrefix = "__cgnet_";

    public static CSharpCompilation Rewrite(CSharpCompilation original, List<GameCompiler.Issue> issues)
    {
        var core = original.SourceModule.ReferencedAssemblySymbols.Single(a => a.Name == typeof(Scene).Assembly.GetName().Name);
        var command = core.GetTypeByMetadataName("CuiGuang.Networking.CommandAttribute");
        var rpc = core.GetTypeByMetadataName("CuiGuang.Networking.ClientRpcAttribute");
        var behaviour = core.GetTypeByMetadataName("CuiGuang.Networking.NetworkBehaviour");
        var result = original;
        foreach (var tree in original.SyntaxTrees)
        {
            var root = tree.GetCompilationUnitRoot();
            var model = original.GetSemanticModel(tree);
            var sends = new Dictionary<MethodDeclarationSyntax, string>();
            foreach (var attribute in root.DescendantNodes().OfType<AttributeSyntax>())
            {
                if (model.GetSymbolInfo(attribute).Symbol is not IMethodSymbol ctor) continue;
                string? send = SymbolEqualityComparer.Default.Equals(ctor.ContainingType, command) ? "SendCommand" :
                    SymbolEqualityComparer.Default.Equals(ctor.ContainingType, rpc) ? "SendClientRpc" : null;
                if (send == null) continue;
                string? error;
                if (attribute.Parent?.Parent is not MethodDeclarationSyntax { Parent: ClassDeclarationSyntax } syntax ||
                    model.GetDeclaredSymbol(syntax) is not { } method)
                    error = "网络特性只能标记 NetworkBehaviour 类中的普通方法。";
                else if (!sends.TryAdd(syntax, send))
                    error = $"{method.Name} 只能标记一次 Command 或 ClientRpc。";
                else
                    error = Check(method, behaviour, send);
                if (error != null)
                    issues.Add(new("CGNET001  " + error, tree.FilePath, attribute.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
            }
            if (sends.Count == 0 || issues.Count != 0) continue;
            var classes = sends.Keys.Select(m => (ClassDeclarationSyntax)m.Parent!).Distinct();
            var rewritten = root.ReplaceNodes(classes, (source, updated) =>
            {
                var members = new List<MemberDeclarationSyntax>();
                for (int i = 0; i < source.Members.Count; ++i)
                {
                    if (source.Members[i] is MethodDeclarationSyntax method && sends.TryGetValue(method, out var send))
                    {
                        var name = method.Identifier;
                        members.Add(method.WithIdentifier(SyntaxFactory.Identifier(ReceiverPrefix + name.ValueText).WithTriviaFrom(name)));
                        members.Add(Wrapper(method, send));
                    }
                    else members.Add(updated.Members[i]);
                }
                return updated.WithMembers(SyntaxFactory.List(members));
            });
            result = result.ReplaceSyntaxTree(tree, tree.WithRootAndOptions(rewritten, tree.Options));
        }
        return result;
    }

    static string? Check(IMethodSymbol method, INamedTypeSymbol? behaviour, string send)
    {
        string name = method.Name;
        if (method.MethodKind != MethodKind.Ordinary || method.IsStatic || !method.ReturnsVoid || method.IsGenericMethod ||
            method.IsAbstract || method.IsVirtual || method.IsOverride || method.IsAsync || method.IsExtern ||
            method.IsPartialDefinition || method.PartialDefinitionPart != null || method.IsVararg)
            return $"{name} 必须是有实现的非泛型、非虚、同步 void 实例方法。";
        if (method.Parameters.Length > 8) return $"{name} 最多接受 8 个参数。";
        foreach (var p in method.Parameters)
            if (p.RefKind != RefKind.None || !Supported(p.Type))
                return $"{name} 的参数 {p.Name} 需要按值传递，支持布尔、整数、float、double、字符串、枚举和 System.Numerics 向量或四元数。";
        if (name.StartsWith(ReceiverPrefix, StringComparison.Ordinal)) return $"{name} 使用了保留前缀 {ReceiverPrefix}。";
        for (var type = method.ContainingType; type != null; type = type.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(type, behaviour)) return null;
            if (type.GetMembers(name).Any(other => !SymbolEqualityComparer.Default.Equals(other, method)) ||
                type.GetMembers(ReceiverPrefix + name).Length != 0 || type.GetMembers(send).Length != 0)
                return $"{name} 存在重载或命名冲突，请检查 {name}、{ReceiverPrefix + name} 和 {send}。";
        }
        return $"{name} 的声明类型须继承 CuiGuang.Networking.NetworkBehaviour。";
    }

    static bool Supported(ITypeSymbol type) =>
        type.TypeKind == TypeKind.Enum || type.SpecialType is SpecialType.System_Boolean or SpecialType.System_String
            or SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_UInt16
            or SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64
            or SpecialType.System_Single or SpecialType.System_Double ||
        type.ToDisplayString() is "System.Numerics.Vector2" or "System.Numerics.Vector3" or "System.Numerics.Vector4" or "System.Numerics.Quaternion";

    static MethodDeclarationSyntax Wrapper(MethodDeclarationSyntax method, string send)
    {
        var name = SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(method.Identifier.ValueText));
        var arguments = method.ParameterList.Parameters.Select(p => SyntaxFactory.Argument(SyntaxFactory.IdentifierName(p.Identifier)))
            .Prepend(SyntaxFactory.Argument(name));
        var call = SyntaxFactory.InvocationExpression(SyntaxFactory.ParseExpression("this." + send),
            SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(arguments)));
        var wrapper = method.WithAttributeLists(default).WithBody(null).WithExpressionBody(SyntaxFactory.ArrowExpressionClause(call))
            .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken));
        // Do not duplicate directives, comments or source lines. The handler keeps the original body and trivia.
        return wrapper.ReplaceTrivia(wrapper.DescendantTrivia(), static (_, _) => default);
    }
}
