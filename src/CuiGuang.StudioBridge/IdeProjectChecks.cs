using System.Xml.Linq;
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
            // using UnityEngine;
            using UnityEngine.UI;
            using U = UnityEngine;
            public sealed class Actor : Behaviour
            {
                public Vector3 Origin;
                public Button StartButton;
                public string Label = "using UnityEngine;";
            }
            """);
        string Refresh() => GameCompiler.CreateIdeProject(Path.GetRelativePath(Environment.CurrentDirectory,root));
        string path = Refresh();
        XDocument Read() => XDocument.Parse(File.ReadAllText(path));
        string Hint() => Uri.UnescapeDataString(Read().Descendants("HintPath").Single().Value);
        string installed = Path.Combine(AppContext.BaseDirectory,"CuiGuang.Core.dll");
        var project = Read();
        Require(path == Path.Combine(root,"CuiGuang.Game.csproj") && Hint() == installed,"absolute location and engine reference");
        Require(project.Descendants("TargetFramework").Single().Value == "net8.0" &&
            project.Descendants("EnableDefaultCompileItems").Single().Value == "false" &&
            (string?)project.Descendants("Compile").Single().Attribute("Include") == "Assets/**/*.cs","asset-only SDK project");
        Require(project.Descendants("Using").Select(u => (string?)u.Attribute("Include")).ToHashSet()
            .SetEquals(["CuiGuang","CuiGuang.Core","System","System.Collections","System.Collections.Generic","System.Linq","System.Numerics"]),
            "implicit native imports, ignoring aliases, comments, strings and UI-only imports");
        File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddHours(-1));
        DateTime original = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(Path.Combine(scripts,"Extra.cs"),"public class Extra { }");
        Require(Refresh() == path && File.GetLastWriteTimeUtc(path) == original, "glob includes new files without rewriting");

        string unity = Path.Combine(scripts,"UnityActor.cs");
        File.WriteAllText(unity,"""
            using global::UnityEngine ;
            public sealed class UnityActor : MonoBehaviour
            {
                public Vector3 Direction = Vector3.up;
                public static string Marker = "未执行";
            }
            """);
        Refresh();
        Require(!Read().Descendants("Using").Any() && Read().Descendants("ImplicitUsings").Single().Value == "disable",
            "adding Unity script disables ambiguous global imports");
        File.WriteAllText(unity,"using UnityEngine; public class UnityActor : MonoBehaviour { }");
        Refresh();
        Require(!Read().Descendants("Using").Any(),"normal UnityEngine import");
        File.WriteAllText(unity,"public class UnityActor { }");
        Refresh();
        Require(Read().Descendants("Using").Any(),"switch back to legacy script imports");
        Console.WriteLine("PASS IDE project location, recursive assets, implicit imports, Unity syntax and no-op updates");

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
        string old = $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="Assets/**/*.cs" />
                <Using Include="CuiGuang" /><Using Include="CuiGuang.Core" />
                <Using Include="System.Numerics" /><Using Include="System.Collections" />
                <Reference Include="CuiGuang.Core"><HintPath>{System.Security.SecurityElement.Escape(moved)}</HintPath></Reference>
              </ItemGroup>
            </Project>
            """;
        old = old.ReplaceLineEndings("\n");
        var alternate = old.Replace("\n    <Using Include=\"System.Numerics\"", "\n<Using Include=\"System.Numerics\"");
        foreach (var legacy in new[] {old, alternate.ReplaceLineEndings("\r\n")})
        {
            File.WriteAllText(path,legacy);
            Refresh();
            Require(Hint() == installed,"untouched older template migration");
        }
        string edited = File.ReadAllText(path).Replace("net8.0","net8.0-windows");
        foreach (string custom in new[] { edited, old.Replace("</Project>","  <!-- custom -->\n</Project>"),
            "<Project><Target Name=\"Build\"><Error Text=\"must never execute\" /></Target></Project>" })
        {
            File.WriteAllText(path,custom);
            Require(Refresh() == path && File.ReadAllText(path) == custom,"preserve customized project");
        }
        Console.WriteLine("PASS IDE project relocation, special paths, missing Core, legacy migration and custom file preservation");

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
    }
}
