using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using CuiGuang.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace CuiGuang.Editor;

static class GameCompiler
{
    public record Issue(string Message, string? File, int Line);
    public record Result(byte[]? Assembly, Issue[] Issues)
    {
        public int TotalErrors { get; init; } = Issues.Length;
        public byte[]? Symbols { get; init; }
        internal IReadOnlyDictionary<string,string>? SymbolMap { get; init; }
        internal ScriptOptions? Options { get; init; }
    }

    // Preview, static analysis, player builds and generated IDE projects must agree on #if branches.
    internal sealed record ScriptOptions(CSharpParseOptions Parse, bool AllowUnsafe, bool DevelopmentBuild)
    {
        internal static ScriptOptions From(ProjectSettings? settings)
        {
            string[] symbols = settings?.DefineSymbols() ?? [];
            bool development = settings?.DevelopmentBuild == true;
            if (development) symbols = [.. symbols, "DEBUG", "DEVELOPMENT_BUILD"];
            return new(CSharpParseOptions.Default.WithPreprocessorSymbols(symbols), settings?.AllowUnsafeCode == true, development);
        }
    }

    static readonly string[] ImplicitUsings =
    [
        "CuiGuang", "CuiGuang.Core", "System", "System.Collections", "System.Collections.Generic",
        "System.Linq", "System.Numerics"
    ];

    // Keep global imports in their own tree, just like the generated IDE project.
    // Inserting them into user files changes the source hashes in the portable PDB.
    static readonly SyntaxTree Imports = CSharpSyntaxTree.ParseText(
        string.Join("\n", ImplicitUsings.Select(ns => $"global using global::{ns};")),
        path: "CuiGuang.Implicit.g.cs", encoding: Encoding.UTF8);

    static SyntaxTree ReadScript(string file, CSharpParseOptions parse)
    {
        using var stream = File.OpenRead(file);
        var text = SourceText.From(stream, Encoding.UTF8, SourceHashAlgorithm.Sha256, throwIfBinaryDetected: true);
        return CSharpSyntaxTree.ParseText(text, parse, path: file);
    }

    static readonly Lazy<MetadataReference[]> references = new(() =>
    {
        var names = new[]
        {
            "System.Runtime", "System.Collections", "System.Collections.Concurrent",
            "System.Linq", "System.Console", "System.Numerics.Vectors",
            "System.Runtime.Extensions", "System.ObjectModel",
            "System.Threading", "System.Threading.Tasks", "System.Threading.Tasks.Parallel",
            "System.IO", "System.Net.Primitives", "System.Net.Sockets", "System.Net.Http", "System.Private.Uri",
            "System.Text.Json", "System.Text.RegularExpressions",
            "System.Memory", "System.Buffers",
            "System.Xml.ReaderWriter", "System.Xml.XDocument", "System.Private.Xml", "System.Private.Xml.Linq",
            "System.Security.Cryptography", "System.Security.Cryptography.Primitives", "System.Security.Cryptography.Algorithms",
            "System.ComponentModel", "System.ComponentModel.Primitives", "Microsoft.Win32.Primitives",
            "netstandard"
        };
        var loaded = new List<Assembly> { typeof(object).Assembly, typeof(Scene).Assembly, typeof(CuiGuang.Gameplay.Quest).Assembly };
        foreach (var name in names)
        {
            try { loaded.Add(Assembly.Load(name)); }
            catch (FileNotFoundException) { }
        }
        return loaded.Distinct().Select(Reference).ToArray();
    });

    // Raw metadata also works when the editor is distributed as a single-file app.
    static unsafe MetadataReference Reference(Assembly assembly)
    {
        if (!assembly.TryGetRawMetadata(out byte* blob, out int size))
            throw new InvalidOperationException("无法读取程序集 " + assembly.GetName().Name);
        return AssemblyMetadata.Create(ModuleMetadata.CreateFromMetadata((IntPtr)blob, size)).GetReference();
    }

    static bool IsSafePath(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static string[] PluginDirectories(IEnumerable<string> sources, string? projectRoot = null)
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void TryAddAssets(string? assetsDir)
        {
            if (string.IsNullOrWhiteSpace(assetsDir)) return;
            string plugins = Path.Combine(assetsDir, "Plugins");
            if (Directory.Exists(plugins) && IsSafePath(assetsDir) && IsSafePath(plugins))
                dirs.Add(Path.GetFullPath(plugins));
        }

        if (!string.IsNullOrWhiteSpace(projectRoot))
            TryAddAssets(Path.Combine(Path.GetFullPath(projectRoot), "Assets"));

        foreach (var source in sources)
        {
            if (string.IsNullOrWhiteSpace(source)) continue;
            try
            {
                for (var dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(source)) ?? "");
                    dir != null; dir = dir.Parent)
                {
                    if (string.Equals(dir.Name, "Assets", StringComparison.OrdinalIgnoreCase))
                    {
                        TryAddAssets(dir.FullName);
                        break;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { }
        }
        return dirs.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    sealed record PluginImage(string Name, string Path, byte[] Bytes);

    static string? ManagedName(byte[] bytes)
    {
        try
        {
            using var pe = new PEReader(new MemoryStream(bytes, writable: false));
            if (!pe.HasMetadata || pe.PEHeaders.CorHeader?.Flags.HasFlag(CorFlags.ILOnly) != true) return null;
            var metadata = pe.GetMetadataReader();
            if (!metadata.IsAssembly) return null;
            var name = metadata.GetString(metadata.GetAssemblyDefinition().Name);
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch (BadImageFormatException) { return null; }
    }

    // Use one snapshot for Roslyn, the IDE and runtime embedding. A project DLL is
    // never loaded into the editor's default context just to inspect its metadata.
    static IEnumerable<PluginImage> ReadPlugins(IEnumerable<string> sources, string? projectRoot = null)
    {
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
        };
        var seen = new Dictionary<string,PluginImage>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in PluginDirectories(sources, projectRoot))
        {
            foreach (var dll in Directory.EnumerateFiles(dir, "*.dll", opts).Order(StringComparer.OrdinalIgnoreCase))
            {
                if (!IsSafePath(dll) || Path.GetRelativePath(dir, dll).Split(Path.DirectorySeparatorChar)
                    .Any(part => part.StartsWith('.') || part.Equals("Editor", StringComparison.OrdinalIgnoreCase))) continue;
                byte[] bytes = File.ReadAllBytes(dll);
                if (ManagedName(bytes) is not { } name) continue;
                if (string.Equals(name, typeof(Scene).Assembly.GetName().Name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, typeof(CuiGuang.Gameplay.Quest).Assembly.GetName().Name, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (seen.TryGetValue(name, out var previous))
                {
                    if (bytes.AsSpan().SequenceEqual(previous.Bytes)) continue;
                    throw new InvalidDataException($"插件程序集重名 {name} · {previous.Path} · {dll}");
                }
                var plugin = new PluginImage(name, dll, bytes);
                seen.Add(name, plugin);
                yield return plugin;
            }
        }
    }

    // Semantic analysis is shared by the add-component panel and the compiler.
    // The panel never emits or loads project assemblies.
    internal static CSharpCompilation Analyze(IEnumerable<string> sources, ScriptOptions options)
    {
        var list = sources as IReadOnlyList<string> ?? sources.ToArray();
        return Analyze(list, OptimizationLevel.Debug, ReadPlugins(list), options);
    }

    static CSharpCompilation Analyze(IEnumerable<string> sources, OptimizationLevel optimization, IEnumerable<PluginImage> plugins,
        ScriptOptions options)
    {
        var refs = references.Value.Concat(plugins.Select(p => MetadataReference.CreateFromImage(p.Bytes))).ToArray();
        return CSharpCompilation.Create(
            "CuiGuangGame_" + Guid.NewGuid().ToString("N"),
            sources.Select(path => ReadScript(path, options.Parse)).Prepend(Imports),
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: optimization,
                allowUnsafe: options.AllowUnsafe));
    }

    public static Result Compile(string[] sources, bool forExport = false, bool? debug = null, string? projectRoot = null)
    {
        if (sources.Length == 0) return new(null, []);
        var settings = ProjectSettings.Load(projectRoot);
        var options = ScriptOptions.From(settings);
        bool emitDebug = debug ?? (!forExport || options.DevelopmentBuild);
        // Rebuilding unchanged business code must not produce a new DLL in a resource-only patch.
        var ordered = forExport ? sources.Order(StringComparer.OrdinalIgnoreCase).ToArray() : sources;
        var optimization = emitDebug ? OptimizationLevel.Debug : OptimizationLevel.Release;
        PluginImage[] plugins;
        try
        {
            if (projectRoot != null && Directory.Exists(Path.Combine(projectRoot,"Assets","Plugins")))
                new ProjectPackages(projectRoot).Validate();
            plugins = ReadPlugins(ordered, projectRoot).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        { return new(null, [new("CGPLUGIN001  " + e.Message, null, 0)]); }
        var compilation = Analyze(ordered, optimization, plugins, options);
        if (forExport)
            compilation = compilation.WithAssemblyName("CuiGuangGame").WithOptions(compilation.Options.WithDeterministic(true));
        Dictionary<string,string>? map = null;
        // Keep original diagnostics for broken input. Only release exports change identifiers.
        if (forExport && !emitDebug && !options.DevelopmentBuild && settings.ObfuscateScripts &&
            !compilation.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            map = new(StringComparer.Ordinal);
            compilation = ScriptObfuscator.Rewrite(compilation,map);
        }
        var networkIssues = new List<Issue>();
        compilation = NetworkMethods.Rewrite(compilation, networkIssues);
        if (networkIssues.Count != 0) return new(null, networkIssues.Take(50).ToArray()) { TotalErrors = networkIssues.Count };
        compilation = MotionMethods.Mark(compilation);

        using var peStream = new MemoryStream();
        // Scripts.dll is an authenticated unit during updates. Keep managed dependencies
        // in the same unit instead of allowing executable files in content-only packages.
        var resources = plugins.Select(plugin => new ResourceDescription(ScriptLibrary.PluginResourceName(plugin.Name),
            () => new MemoryStream(plugin.Bytes, writable: false), isPublic: false));
        var emitOptions = emitDebug ? new EmitOptions(debugInformationFormat: DebugInformationFormat.Embedded) : null;
        var result = compilation.Emit(peStream, manifestResources: resources, options: emitOptions);
        var errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(50).Select(d =>
        {
            var loc = d.Location.GetLineSpan();
            return new Issue(d.Id + "  " + d.GetMessage(), loc.Path, loc.StartLinePosition.Line + 1);
        }).ToArray();
        if (!result.Success) return new(null, errors)
            { TotalErrors = result.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error) };
        var assemblyBytes = peStream.ToArray();
        byte[]? symbols = emitDebug ? ExtractEmbeddedPdb(assemblyBytes) : null;
        return new(assemblyBytes, errors) { Symbols = symbols, Options = options, SymbolMap = map };
    }

    static byte[]? ExtractEmbeddedPdb(byte[] peBytes)
    {
        try
        {
            using var pe = new PEReader(new MemoryStream(peBytes, writable: false));
            foreach (var entry in pe.ReadDebugDirectory())
            {
                if (entry.Type != DebugDirectoryEntryType.EmbeddedPortablePdb) continue;
                if (entry.DataSize < 8 || entry.DataPointer < 0 || entry.DataPointer + entry.DataSize > peBytes.Length)
                    return null;
                if (peBytes[entry.DataPointer] != (byte)'M' || peBytes[entry.DataPointer + 1] != (byte)'P' ||
                    peBytes[entry.DataPointer + 2] != (byte)'D' || peBytes[entry.DataPointer + 3] != (byte)'B')
                    return null;
                int uncompressedSize = BitConverter.ToInt32(peBytes, entry.DataPointer + 4);
                if (uncompressedSize <= 0 || uncompressedSize > 64 * 1024 * 1024) return null;
                var pdb = new byte[uncompressedSize];
                using var compressed = new MemoryStream(peBytes, entry.DataPointer + 8, entry.DataSize - 8, writable: false);
                using var deflate = new DeflateStream(compressed, CompressionMode.Decompress);
                deflate.ReadExactly(pdb);
                return pdb;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or BadImageFormatException or IOException) { }
        return null;
    }

    public static string CreateIdeProject(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        root = Path.GetFullPath(root);
        var assets = Path.Combine(root, "Assets");
        if (!Directory.Exists(assets)) throw new DirectoryNotFoundException("项目缺少 Assets 目录 · " + assets);
        var installed = Path.Combine(AppContext.BaseDirectory, "CuiGuang.Core.dll");
        if (!File.Exists(installed)) throw new FileNotFoundException("找不到编辑器附带的 CuiGuang.Core.dll · " + installed, installed);
        string file = Path.Combine(root, "CuiGuang.Game.csproj");
        var current = new FileInfo(file);
        byte[]? original = null;
        if (current.Exists)
        {
            if (current.Length > 256 * 1024 || current.Attributes.HasFlag(FileAttributes.ReparsePoint)) return file;
            original = File.ReadAllBytes(file);
            if (!GeneratedIdeProject(Encoding.UTF8.GetString(original))) return file;
        }

        var pluginDlls = ReadPlugins([], root)
            .Select(plugin => (plugin.Name, Path.GetRelativePath(root, plugin.Path).Replace('\\', '/'))).ToArray();
        var options = ScriptOptions.From(ProjectSettings.Load(root));
        var bytes = Encoding.UTF8.GetBytes(IdeProjectText(installed, pluginDlls, options));
        if (original != null && original.AsSpan().SequenceEqual(bytes)) return file;

        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write)) output.Write(bytes);
            // Do not replace a project created or edited while the script scan was running.
            bool replace = original != null && File.Exists(file);
            if (replace && !original.AsSpan().SequenceEqual(File.ReadAllBytes(file))) return file;
            File.Move(temp, file, overwrite: replace);
            return file;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    static string EscapeMsBuildPath(string value)
    {
        var escaped = new StringBuilder();
        foreach (char ch in value)
            if ("%$@();'*?".Contains(ch)) escaped.Append('%').Append(((int)ch).ToString("X2"));
            else escaped.Append(ch);
        return System.Security.SecurityElement.Escape(escaped.ToString());
    }

    static string IdeProjectText(string installed, (string Name, string Path)[] plugins, ScriptOptions options)
    {
        string path = EscapeMsBuildPath(installed);
        var defines = string.Join(";", options.Parse.PreprocessorSymbolNames.Select(EscapeMsBuildPath));
        var imports = string.Join("\n    ", ImplicitUsings.Select(ns => $"<Using Include=\"{ns}\" />"));
        string gameplay = Path.Combine(Path.GetDirectoryName(installed)!, "CuiGuang.Gameplay.dll");
        var libraries = File.Exists(gameplay) ? plugins.Prepend(("CuiGuang.Gameplay", gameplay)) : plugins.AsEnumerable();
        string pluginRefs = string.Concat(libraries.Select(item =>
            $"\n    <Reference Include=\"{EscapeMsBuildPath(item.Item1)}\"><HintPath>{EscapeMsBuildPath(item.Item2)}</HintPath></Reference>"));
        var project = $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <EnableDefaultItems>false</EnableDefaultItems>
                <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
                <ImplicitUsings>disable</ImplicitUsings>
                <DisableImplicitConfigurationDefines>true</DisableImplicitConfigurationDefines>
                <DefineConstants>{defines}</DefineConstants>
                <AllowUnsafeBlocks>{(options.AllowUnsafe ? "true" : "false")}</AllowUnsafeBlocks>
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="Assets/**/*.cs" Exclude="Assets/**/Editor/**/*.cs;Assets/**/.*/**/*.cs;Assets/**/.*.cs" />
                {imports}
                <Reference Include="CuiGuang.Core"><HintPath>{path}</HintPath></Reference>{pluginRefs}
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
        if (!text.StartsWith(IdeMarker, StringComparison.Ordinal)) return false;
        int line = text.IndexOf('\n');
        return line >= 0 && text == MarkIdeProject(text[(line+1)..]);
    }
}

// Emit hints in a separate tree so the original methods, sequence points and source hashes
// remain intact. Unrecognized operations keep the ordinary Behaviour callback.
sealed class MotionMethods(IAssemblySymbol core, INamedTypeSymbol vector)
{
    public static CSharpCompilation Mark(CSharpCompilation compilation)
    {
        var core = compilation.SourceModule.ReferencedAssemblySymbols.First(a => a.Name == typeof(Scene).Assembly.GetName().Name);
        const string marker = "CuiGuang.Core.BehaviourMotionAttribute";
        if (!Same(compilation.GetTypeByMetadataName(marker), core.GetTypeByMetadataName(marker)) ||
            compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly.GetTypeByMetadataName("System.Numerics.Vector3") is not { } vector)
            return compilation;
        var matcher = new MotionMethods(core, vector);
        var hints = new StringBuilder();
        var kernels = new BehaviourCompiler(core, vector.ContainingAssembly);
        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var method in tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
            {
                if (method.Identifier.ValueText is not ("Update" or "FixedUpdate" or "LateUpdate") ||
                    method.ContainsDiagnostics || method.AttributeLists.Count != 0 || method.ParameterList.Parameters.Count != 0)
                    continue;
                var body = method.ExpressionBody?.Expression ??
                    (method.Body?.Statements is [ExpressionStatementSyntax statement] ? statement.Expression : null);
                if (body != null && matcher.Match(model, method, body) is { } hint) hints.Append(hint);
                else kernels.TryCompile(model, method);
            }
        }
        if (hints.Length == 0) return kernels.AddTo(compilation);
        var generated = CSharpSyntaxTree.ParseText(hints.ToString(), path: "CuiGuang.Motion.g.cs", encoding: Encoding.UTF8);
        var marked = compilation.AddSyntaxTrees(generated);
        // A project can forbid references to its own type, e.g. [Obsolete(..., true)].
        return kernels.AddTo(marked.GetSemanticModel(generated).GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error)
            ? compilation : marked);
    }

    static bool Same(ISymbol? a, ISymbol? b) => a != null && SymbolEqualityComparer.Default.Equals(a, b);
    bool InCore(ISymbol member, string type) => Same(member.ContainingType, core.GetTypeByMetadataName(type));
    static bool Self(IOperation? op) => op is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance }
        && (op.IsImplicit || op.Syntax is ThisExpressionSyntax);
    static string? Field(IOperation value, INamedTypeSymbol owner) =>
        value is IFieldReferenceOperation { Field: { IsStatic: false, IsVolatile: false, RefKind: RefKind.None } field } access &&
        Self(access.Instance) && Same(field.ContainingType, owner) ? field.Name : null;
    static bool Constant(IOperation value, out float number)
    {
        number = value.ConstantValue is { HasValue: true, Value: float f } ? f : float.NaN;
        return float.IsFinite(number);
    }
    bool Product(IBinaryOperation op) => op.OperatorKind == BinaryOperatorKind.Multiply &&
        Same(op.OperatorMethod?.ContainingType, vector) && op.RightOperand.Type?.SpecialType == SpecialType.System_Single;

    string? Match(SemanticModel model, MethodDeclarationSyntax syntax, ExpressionSyntax body)
    {
        if (model.GetDeclaredSymbol(syntax) is not { MethodKind: MethodKind.Ordinary, ReturnsVoid: true } method ||
            method.IsStatic || method.IsAsync || method.IsGenericMethod || method.IsVirtual || method.IsOverride ||
            method.IsVararg || method.PartialDefinitionPart != null || method.ContainingType is not
                { TypeKind: TypeKind.Class, ContainingType: null, IsGenericType: false, IsFileLocal: false } owner)
            return null;

        bool rotate;
        IPropertyReferenceOperation receiver;
        IOperation value;
        switch (model.GetOperation(body))
        {
            case IInvocationOperation { TargetMethod.Name: "Translate" or "Rotate", Instance: IPropertyReferenceOperation target,
                Arguments: [var arg] } call when InCore(call.TargetMethod, "CuiGuang.Transform"):
                (rotate, receiver, value) = (call.TargetMethod.Name == "Rotate", target, arg.Value);
                break;
            case ICompoundAssignmentOperation { OperatorKind: BinaryOperatorKind.Add, Target: IPropertyReferenceOperation
                { Property.Name: "position" or "eulerAngles", Instance: IPropertyReferenceOperation target } property } add
                when InCore(property.Property, "CuiGuang.Transform") && Same(add.OperatorMethod?.ContainingType, vector):
                (rotate, receiver, value) = (property.Property.Name == "eulerAngles", target, add.Value);
                break;
            default: return null;
        }
        if (receiver.Property.Name != "transform" || !InCore(receiver.Property, "CuiGuang.Behaviour") || !Self(receiver.Instance))
            return null;

        // Peel multiplications from the right, preserving Vector3 * scalar * deltaTime rounding.
        bool delta = false;
        if (value is IBinaryOperation { RightOperand: IPropertyReferenceOperation { Property.Name: "deltaTime" } time } dt &&
            Product(dt) && InCore(time.Property, "CuiGuang.Time"))
        {
            delta = true;
            value = dt.LeftOperand;
        }
        float scale = 1;
        string scaleField = "", vectorField = "";
        if (value is IBinaryOperation product && Product(product))
        {
            if (Field(product.RightOperand, owner) is { } field) scaleField = field;
            else if (!Constant(product.RightOperand, out scale)) return null;
            value = product.LeftOperand;
        }
        if (!Same(value.Type, vector)) return null;
        Vector3 v = default;
        if (Field(value, owner) is { } direction) vectorField = direction;
        else if (value is IPropertyReferenceOperation { Property.IsStatic: true } unit && Same(unit.Property.ContainingType, vector))
        {
            v = unit.Property.Name switch
            {
                "UnitX" => Vector3.UnitX, "UnitY" => Vector3.UnitY, "UnitZ" => Vector3.UnitZ, "One" => Vector3.One, _ => default
            };
            if (v == default) return null;
        }
        else if (value is IObjectCreationOperation { Initializer: null, Arguments: var args } && args.Length is 1 or 3)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].Parameter?.Ordinal != i || !Constant(args[i].Value, out float number)) return null;
                v[i] = number;
            }
            if (args.Length == 1) v = new Vector3(v.X);
        }
        else return null;
        if (body.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(id => model.GetAliasInfo(id) != null)) return null;
        var type = owner.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var xyz = FormattableString.Invariant($"{v.X:R}f, {v.Y:R}f, {v.Z:R}f");
        var scalar = FormattableString.Invariant($"{scale:R}f");
        return $"[assembly: global::CuiGuang.Core.BehaviourMotionAttribute(typeof({type}), \"{method.Name}\", " +
            $"{(rotate ? "true" : "false")}, {xyz}, {SyntaxFactory.Literal(vectorField).Text}, {scalar}, " +
            $"{SyntaxFactory.Literal(scaleField).Text}, {(delta ? "true" : "false")})]\n";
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
            result = result.ReplaceSyntaxTree(tree, CSharpSyntaxTree.Create(rewritten, (CSharpParseOptions)tree.Options, tree.FilePath, Encoding.UTF8));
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
