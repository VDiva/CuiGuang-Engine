using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using CuiGuang.Core;
using CuiGuang.Editor;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckIdeProject(string output)
    {
        static void Require(bool ok,string detail)
        {
            if (!ok) throw new InvalidDataException("IDE project: " + detail);
        }
        string root = Path.GetFullPath(Path.Combine(output,"IDE 项目 & 测试"));
        try { GameCompiler.CreateIdeProject(root); throw new Exception("Missing Assets accepted"); }
        catch (DirectoryNotFoundException error) when (error.Message.Contains("Assets")) { }
        string scripts = Directory.CreateDirectory(Path.Combine(root,"Assets","Scripts","角色")).FullName;
        string native = Path.Combine(scripts,"Actor.cs");
        File.WriteAllText(native,"""
            public sealed class Actor : Behaviour
            {
                public Vector3 Origin;
                public HudComponent StartButton;
                public string Label = "开始";
            }
            """);
        string Refresh() => GameCompiler.CreateIdeProject(Path.GetRelativePath(Environment.CurrentDirectory,root));
        string path = Refresh();
        XDocument Read() => XDocument.Parse(File.ReadAllText(path));
        string Hint() => Uri.UnescapeDataString(Read().Descendants("Reference").Single(e=>(string?)e.Attribute("Include")=="CuiGuang.Core").Element("HintPath")!.Value);
        string installed = Path.Combine(AppContext.BaseDirectory,"CuiGuang.Core.dll");
        var project = Read();
        Require(path == Path.Combine(root,"CuiGuang.Game.csproj") && Hint() == installed,"absolute location and engine reference");
        Require(project.Descendants("TargetFramework").Single().Value == "net10.0" &&
            project.Descendants("EnableDefaultCompileItems").Single().Value == "false" &&
            (string?)project.Descendants("Compile").Single().Attribute("Include") == "Assets/**/*.cs","asset-only SDK project");
        Require(project.Descendants("Using").Select(u => (string?)u.Attribute("Include")).ToHashSet()
            .SetEquals(["CuiGuang","CuiGuang.Core","System","System.Collections","System.Collections.Generic","System.Linq","System.Numerics"]),
            "implicit native imports");
        File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddHours(-1));
        DateTime original = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(Path.Combine(scripts,"Extra.cs"),"public class Extra { }");
        Require(Refresh() == path && File.GetLastWriteTimeUtc(path) == original, "glob includes new files without rewriting");

        string plugin = Directory.CreateDirectory(Path.Combine(root,"Assets","Plugins","Libraries")).FullName;
        string dll = Path.Combine(plugin,"Helper.dll");
        string source = Path.Combine(root,"Helper.cs");
        File.WriteAllText(source,"public static class PluginHelper { public const int Value = 42; }");
        File.WriteAllBytes(dll,GameCompiler.Compile([source],forExport:true).Assembly!);
        File.WriteAllText(Path.Combine(plugin,"invalid.dll"),"not a managed image");
        Refresh();
        Require(Read().Descendants("HintPath").Any(x=>x.Value=="Assets/Plugins/Libraries/Helper.dll") &&
            Read().Descendants("Reference").Count()==project.Descendants("Reference").Count()+1, "IDE includes only managed plugin assemblies");
        File.Delete(dll);
        Refresh();
        Require(Hint()==installed, "removed plugins leave no stale references");
        Console.WriteLine("PASS IDE project location, recursive assets, implicit imports, plugins and no-op updates");

        string conditional = Path.Combine(scripts,"Conditional.cs");
        File.WriteAllText(conditional,"""
            #if FEATURE_X && FEATURE_2
            public sealed class Feature : Behaviour { public unsafe int Read(int* p) => *p; }
            #endif
            #if DEVELOPMENT_BUILD && DEBUG
            public sealed class Development : Behaviour {}
            #elif DEVELOPMENT_BUILD || DEBUG
            #error Development symbols must be set together
            #endif
            """);
        var asset = new ProjectAsset("",conditional,false,0,0);
        var catalog = new ComponentCatalog();
        catalog.Refresh([asset]);
        Require(catalog.Menu.Length == 0, "unconfigured script branches remain disabled");
        var settings = new ProjectSettings { ScriptingDefineSymbols = "FEATURE_X; FEATURE_2;FEATURE_X" };
        settings.Save(root);
        var denied = GameCompiler.Compile([conditional],projectRoot:root);
        Require(denied.Assembly == null && denied.Issues.Any(i=>i.Message.StartsWith("CS0227")),
            "custom symbols are applied and unsafe code is disabled by default");
        foreach (bool development in new[] { true, false })
        {
            settings = settings with { AllowUnsafeCode = true, DevelopmentBuild = development };
            settings.Save(root);
            ScriptIde.RefreshProject(root);
            var generated = Read();
            var defines = generated.Descendants("DefineConstants").Single().Value;
            Require(defines == (development ? "FEATURE_X;FEATURE_2;DEBUG;DEVELOPMENT_BUILD" : "FEATURE_X;FEATURE_2") &&
                generated.Descendants("AllowUnsafeBlocks").Single().Value == "true", "IDE compiler options");
            catalog.Refresh([asset],settings);
            Require(catalog.Menu.Any(m=>m.className=="Feature") &&
                catalog.Menu.Any(m=>m.className=="Development")==development,"component menu invalidation on settings edits");
            var preview = GameCompiler.Compile([conditional],projectRoot:root);
            Require(preview.Options == GameCompiler.ScriptOptions.From(settings), "script cache key matches saved settings");
            byte[] Export() => GameExport.Compile(StudioDocument.Blank(),root,[conditional],
                issues=>throw new InvalidDataException(issues.First().Message))!;
            var bytes = Export();
            using var pe = new PEReader(new MemoryStream(bytes));
            Require(pe.ReadDebugDirectory().Any(e=>e.Type==DebugDirectoryEntryType.EmbeddedPortablePdb)==development &&
                bytes.SequenceEqual(Export()), "deterministic export and embedded debug symbols");
            foreach (var image in new[] { preview.Assembly!, bytes })
            {
                using var scriptsAssembly = new ScriptLibrary(image);
                Require(scriptsAssembly.Has("Feature") && scriptsAssembly.Has("Development")==development,
                    "preview and export select the same branches");
            }
        }
        Require(GameCompiler.Compile([conditional]).Assembly != null, "standalone scripts keep independent defaults");
        foreach (string bad in new[] { "$(TargetPath)", "BAD</DefineConstants>", "FEATURE;/unsafe", "true", "DEBUG" })
        {
            try { (settings with { ScriptingDefineSymbols = bad }).Save(root); throw new Exception("Invalid define accepted"); }
            catch (InvalidDataException) { }
        }
        new ProjectSettings().Save(root);
        ScriptIde.RefreshProject(root);
        Require(Read().Descendants("DefineConstants").Single().Value=="" &&
            Read().Descendants("AllowUnsafeBlocks").Single().Value=="false","removed IDE options leave no stale values");
        Console.WriteLine("PASS compiler settings, semantic analysis, IDE generation and deterministic debug/release builds");

        // Simulate moving the editor without replacing any of the running app's files.
        const string baseKey = "APP_CONTEXT_BASE_DIRECTORY";
        object? previous = AppContext.GetData(baseKey);
        var relocated = Directory.CreateDirectory(Path.Combine(output,"引擎 & $(Game) @();' %25")).FullName;
        string moved = Path.Combine(relocated,"CuiGuang.Core.dll");
        try
        {
            AppContext.SetData(baseKey,relocated + Path.DirectorySeparatorChar);
            try { Refresh(); throw new Exception("Missing Core accepted"); }
            catch (FileNotFoundException error) when (error.FileName == moved) { }
            File.Copy(installed,moved);
            Refresh();
            Require(Hint() == moved && !File.ReadAllText(path).Contains("$(Game)"),"XML and MSBuild escaping after relocation");
        }
        finally { AppContext.SetData(baseKey,previous); }
        Refresh();
        Require(Hint() == installed,"editor location refreshed without stale references");
        string current = File.ReadAllText(path);
        string unmarked = current[(current.IndexOf('\n')+1)..];
        foreach (string custom in new[] { unmarked, current.Replace("net10.0","net10.0-windows"),
            "<Project><Target Name=\"Build\"><Error Text=\"must never execute\" /></Target></Project>" })
        {
            File.WriteAllText(path,custom);
            Require(Refresh() == path && File.ReadAllText(path) == custom,"preserve customized project");
        }
        Console.WriteLine("PASS IDE project relocation, special paths, missing Core and custom file preservation");

        var game = new StudioDocument();
        game.CreateProject(Path.GetFullPath(Path.Combine(output,"IDE 演示 & Demo")));
        string workspace = game.ProjectRoot;
        string folder = Directory.CreateDirectory(Path.Combine(workspace,"Assets","Scripts","角色")).FullName;
        var request = System.Text.Json.JsonSerializer.SerializeToElement(new {
            type="script", name="SpinActor", directory=folder });
        game.Change("createAsset",request,new CuiGuang.Core.FlyCamera());
        string code = Path.Combine(folder,"SpinActor.cs");
        string csproj = Path.Combine(workspace,"CuiGuang.Game.csproj");
        Require(File.Exists(csproj) && File.Exists(code) && !game.Dirty, "create script synchronizes workspace");
        Require(ScriptIde.FindRoot(null,code)==workspace && ScriptIde.FindRoot(workspace,native)==null,
            "resolve a project from Assets without granting trust to another workspace");
        var codeArgs = ScriptIde.Command("Code.exe",csproj,code,12);
        Require(!codeArgs.UseShellExecute && codeArgs.WorkingDirectory==workspace &&
            codeArgs.ArgumentList.SequenceEqual([workspace,"--goto",code+":12"]), "folder and goto literal arguments");
        Require(ScriptIde.Command("Code.exe",csproj,null,0).ArgumentList.SequenceEqual([workspace]),"open folder alone");
        Require(ScriptIde.Command("rider64.exe",csproj,code,7).ArgumentList.SequenceEqual([csproj,"--line","7",code]),
            "Rider project and file");
        Require(ScriptIde.Command("devenv.exe",csproj,code,7).ArgumentList.SequenceEqual([csproj,code,"/Command","Edit.GoTo 7"]),
            "Visual Studio project and file");
        Require(ScriptIde.Command("Other.exe",csproj,code,7).ArgumentList.SequenceEqual([code]),
            "keep custom editor file arguments");
        Console.WriteLine("PASS IDE project synchronization on script creation and IDE command arguments");

        // Use inert stand-ins and explicit inputs so checks never launch an IDE or change user settings.
        string editors = Directory.CreateDirectory(Path.Combine(output,"脚本编辑器 & IDE")).FullName;
        string Stub(string name)
        {
            var exe = Path.Combine(editors,name);
            File.WriteAllText(exe,"");
            return exe;
        }
        string vscode = Stub("Code.exe"), rider = Stub("rider64.exe"), vs = Stub("devenv.exe");
        ScriptEditor[] detected = [new("VS Code",vscode),new("Rider",rider),new("Visual Studio",vs)];
        Require(ScriptIde.ResolveEditor("",null,detected)==(vscode,null),"automatic selection follows detection order");
        Require(ScriptIde.ResolveEditor(rider,null,detected)==(rider,null),"explicit selection overrides automatic IDE");
        Require(ScriptIde.ResolveEditor(rider,vs,detected)==(vs,null),"environment overrides user preference");
        string other = Stub("My Editor.exe");
        Require(ScriptIde.ResolveEditor(other,null,[])==(other,null),"custom executable outside detected locations");
        foreach (var invalid in new[] { "Code.exe",code,Path.Combine(editors,"Missing.exe") })
        {
            var fallback = ScriptIde.ResolveEditor(invalid,null,detected);
            Require(fallback.Editor==vscode && fallback.Notice!=null,"invalid preference falls back with notice");
            try { ScriptIde.ResolveEditor(rider,invalid,detected); throw new Exception("Invalid environment override accepted"); }
            catch (FileNotFoundException e) when (e.Message.Contains("CUIGUANG_SCRIPT_EDITOR")) { }
        }
        Require(Path.GetFileName(ScriptIde.ResolveEditor("",null,[]).Editor)=="notepad.exe","no IDE fallback");
        Console.WriteLine("PASS IDE preferences, environment override, invalid paths and automatic fallback");
    }
}
