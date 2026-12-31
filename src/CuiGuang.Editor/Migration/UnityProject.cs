using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CuiGuang.Core;
using CuiGuang.Tables;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CuiGuang.Editor;

/// <summary>Convert data into a new project. Only allowlisted business syntax is translated.
/// The source tree, DLLs, SDKs, plugins and Unity build products are never compiled in place.</summary>
internal static class UnityProject
{
    internal sealed record Entry(string Source, string Target, string Guid, int Count, string[] Notes);
    internal sealed record Report(string Project, Entry[] Converted, string[] Errors);

    internal static int RunConversion(string source,string destination)
    {
        try
        {
            var result = ConvertProject(source,destination);
            return result.Errors.Length == 0 ? 0 : 2;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.GetBaseException().Message);
            return 1;
        }
    }

    internal static Report ConvertProject(string source, string destination)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        var assets = Path.Combine(source, "Assets");
        if (!Directory.Exists(assets) || !File.Exists(Path.Combine(source,"ProjectSettings","ProjectVersion.txt")))
            throw new InvalidDataException("请选中含 Assets 和 ProjectSettings 的 Unity 项目根目录。");
        if (destination.Equals(source,StringComparison.OrdinalIgnoreCase) ||
            destination.StartsWith(source+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new IOException("输出工程请放在 Unity 项目目录外。");
        for (var dir = new DirectoryInfo(destination); dir != null; dir = dir.Parent)
            if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("输出目录不能经过链接。");
        if (Path.Exists(destination)) throw new IOException("请选择新的输出目录，不会覆盖已有项目。");
        if ((File.GetAttributes(assets) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Assets 目录不支持链接。");

        var index = UnityImport.Index(assets);
        var db = ProjectDatabase.Create(destination);
        List<Entry> converted = [];
        List<string> errors = [];
        Dictionary<string,string> business = new(StringComparer.OrdinalIgnoreCase);
        var scan = new EnumerationOptions { RecurseSubdirectories=true, IgnoreInaccessible=false,
            AttributesToSkip=FileAttributes.Hidden|FileAttributes.System|FileAttributes.ReparsePoint };
        foreach (var path in Directory.EnumerateFiles(assets, "*", scan).Order(StringComparer.OrdinalIgnoreCase))
        {
            string relative = Path.GetRelativePath(source,path).Replace('\\','/');
            string[] pieces = relative.Split('/');
            var ext = Path.GetExtension(path).ToLowerInvariant();
            bool video = ext is ".mp4" or ".m4v" or ".wmv" or ".avi";
            if (pieces.Any(p => p is "Editor" or "Plugins" or "Generated" or "Editor Default Resources" ||
                (!video && p == "StreamingAssets") || p.StartsWith('.'))) continue;
            if (ext == ".cs" && relative.StartsWith("Assets/FrameWork/Scripts/", StringComparison.OrdinalIgnoreCase))
                business[relative["Assets/FrameWork/Scripts/".Length..]] = path;
            if (ext is ".meta" or ".cs" or ".dll" or ".bytes") continue;
            string guid = UnityImport.ReadGuid(path+".meta");
            try
            {
                string Target(string relativeName)
                {
                    string target = Path.GetFullPath(relativeName, db.Root);
                    if (!target.StartsWith(db.AssetRoot+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("资源路径无效。");
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    if (Path.Exists(target)) throw new IOException("多个资源会写到同一文件。");
                    return target;
                }
                void Record(string target, int n, string[] notes)
                {
                    if (guid.Length == 32 && index.GetValueOrDefault(guid) == path)
                        File.WriteAllText(target+".meta",JsonSerializer.Serialize(new { Guid=guid }));
                    converted.Add(new(relative,Path.GetRelativePath(db.Root,target).Replace('\\','/'),guid,n,notes));
                }

                if (ext is ".unity" or ".prefab")
                {
                    var imported = UnityImport.Read(path, index);
                    var target = Target(Path.ChangeExtension(relative,ext == ".unity" ? ".cgs" : ".prefab"));
                    if (ext == ".unity") SceneFile.Save(imported.Scene,target);
                    else
                    {
                        var root = imported.Scene.ChildrenOf(null).Single(n=>n.Source is not (World.Camera or World.Light));
                        PrefabAsset.Save(imported.Scene,root,target);
                    }
                    var roundtrip = SceneFile.Load(target);
                    if (roundtrip.Objects.Count < imported.SourceObjects) throw new InvalidDataException("对象数量校验失败。");
                    Record(target,imported.SourceObjects,imported.Notes.ToArray());
                }
                else if (relative.Equals("Assets/FrameWork/Asset/Base/ConfigData.asset",StringComparison.OrdinalIgnoreCase))
                {
                    // Project-local whitelist only. No connections, tokens or launcher settings are transferred.
                    var fields = File.ReadLines(path).Where(line => line.StartsWith("  ") && line.Contains(':'))
                        .Select(line => line.Trim().Split(':',2)).Where(pair => pair[0] is "versions" or "serverVersion" or "serverIp" or "debugServerIp")
                        .ToDictionary(pair => pair[0], pair => pair[1].Trim().Trim('"','\''));
                    var config = Target(FrameWork.Config.AssetPath);
                    File.WriteAllText(config,JsonSerializer.Serialize(fields,new JsonSerializerOptions{WriteIndented=true}));
                    Record(config,fields.Count,[]);
                }
                else if (ext == ".xlsx" && relative.StartsWith("Assets/FrameWork/Xlsx/",StringComparison.OrdinalIgnoreCase)
                    && !Path.GetFileName(path).StartsWith("~$"))
                {
                    var sheets = FrameworkSheet.Read(path);
                    foreach (var sheet in sheets)
                    {
                        string name = Path.GetFileNameWithoutExtension(path)+(sheets.Length>1?"_"+sheet.Name:"");
                        if (!Regex.IsMatch(name,@"\A[\p{L}_0-9]{1,80}\z")) throw new InvalidDataException("表名需要为字母、数字或下划线。");
                        var table = new TableAsset
                        {
                            Columns = sheet.Names.Select((n,i)=> new TableColumn{Name=n,Kind=sheet.Types[i] switch
                            { "int" or "float" => CellKind.Number, "bool" => CellKind.Flag, _=>CellKind.Text }}).ToList(),
                            Rows = sheet.Rows.Select(r=>new TableRow{Id=r[0], Cells=r.ToList()}).ToList()
                        };
                        string target = Target($"Assets/FrameWork/Asset/Xlsx/XlsxAsset_{name}.cgtable");
                        string query = Target($"Assets/FrameWork/Scripts/Xlsx/Xlsx_{name}_Query.cs");
                        table.Save(target,false);
                        File.WriteAllText(query, GenerateQuery(name,sheet));
                        if (sheets.Length == 1) Record(target,table.Rows.Count,[]);
                        else converted.Add(new(relative,Path.GetRelativePath(db.Root,target),"",table.Rows.Count,[]));
                    }
                }
                else if (video || ext is ".obj" or ".glb" or ".gltf" or ".bin" or ".wav" or ".mp3" or ".m4a" or ".wma"
                    or ".png" or ".jpg" or ".jpeg" or ".bmp" or ".ogg" or ".webp" or ".csv" or ".tsv")
                {
                    var target=Target(relative);
                    File.Copy(path,target,false);
                    Record(target,1,[]);
                }
            }
            catch (Exception ex) { errors.Add(relative+"   "+ex.GetBaseException().Message); }
        }
        // Unknown source syntax falls back to the generated data adapters.
        var boot = converted.FirstOrDefault(x => x.Source.Equals("Assets/FrameWork/Scenes/Boot.unity", StringComparison.OrdinalIgnoreCase));
        if (boot != null && File.Exists(Path.Combine(db.Root, FrameWork.Config.AssetPath)) &&
            File.Exists(Path.Combine(db.AssetRoot,"FrameWork","Asset","Ui","UiRoot.prefab")))
        {
            var main = SceneFile.Load(Path.Combine(db.Root,boot.Target));
            if (main.Objects.SelectMany(o=>o.Components.OfType<ScriptComponent>()).Any(c=>c.ClassName=="FrameworkLauncher"))
            {
                string scripts = Path.Combine(db.AssetRoot,"FrameWork","Scripts");
                Directory.CreateDirectory(scripts);
                var port = new BusinessPort(business,scripts,converted);
                bool hasEntry = port.Entry();
                File.WriteAllText(Path.Combine(scripts,"FrameworkLauncher.cs"),hasEntry ? PortLauncher : Bootstrap);
                bool hasMarker = SceneFile.Load(Path.Combine(db.AssetRoot,"FrameWork","Asset","Ui","UiRoot.prefab"))
                    .Objects.Any(o=>o.Components.OfType<ScriptComponent>().Any(c=>c.ClassName=="AddScripts"));
                if (!hasMarker || !port.UiRoot())
                    File.WriteAllText(Path.Combine(scripts,"UiRoot.cs"),UiRootAdapter.Replace("// CameraMarker",
                        hasMarker ? "public AddScripts AddScriptsCamera => transform.Find(\"Camera/\")?.GetComponent<AddScripts>();" : ""));
                if (hasMarker)
                    File.WriteAllText(Path.Combine(scripts,"AddScripts.cs"),
                        "namespace FrameWork; public sealed class AddScripts : UnityEngine.MonoBehaviour { }\n");
                var tablePath=Path.Combine(db.AssetRoot,"FrameWork","Asset","Xlsx","XlsxAsset_Test.cgtable");
                var testScene=Path.Combine(db.AssetRoot,"FrameWork","Scenes","Test.cgs");
                if (File.Exists(testScene) && File.Exists(tablePath) && LogicAsset.Load(tablePath) is TableAsset table &&
                    table.Columns[0] is {Name:"Key",Kind:CellKind.Text} && table.Rows.Any(x=>x.Id=="Test") &&
                    SceneFile.Load(testScene).Objects.Any(o=>o.Components.OfType<ScriptComponent>().Any(c=>c.ClassName=="Test")))
                    if (!port.Test()) File.WriteAllText(Path.Combine(scripts,"Test.cs"),TestAdapter);
            }
        }
        db.Refresh();
        if (boot != null) db.RememberScene(Path.Combine(db.Root,boot.Target));
        var report = new Report(Path.GetFileName(db.ProjectFile), converted.ToArray(), errors.ToArray());
        var options=new JsonSerializerOptions { WriteIndented=true, Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        File.WriteAllText(Path.Combine(db.Root,"UnityImport.json"), JsonSerializer.Serialize(report,options));
        return report;
    }

    const string PortLauncher = """
        namespace CuiGuang.Generated;
        public sealed class FrameworkLauncher : CuiGuang.Behaviour
        {
            void Start() => FrameWork.FrameworkLauncher.RunOnGameThread(Launch);
            static async System.Threading.Tasks.Task Launch()
            {
                await FrameWork.Tool.LoadAllXlsx();
                await HotUpdate.GameEntry.Start();
                FrameWork.FrameworkLauncher.ReportStartupProgress(1f, "初始化完成");
            }
        }
        """;

    // Only these complete syntax shapes may cross the source boundary. Trivia
    // and comments are discarded. Unknown statements, imports and directives
    // cannot introduce code into the generated project.
    sealed class BusinessPort(Dictionary<string,string> files,string output,List<Entry> converted)
    {
        CompilationUnitSyntax? Match(string key,string shape,bool allowLiterals = false)
        {
            if (!files.TryGetValue(key,out var file) || new FileInfo(file).Length > 128 * 1024) return null;
            var input = SyntaxFactory.ParseCompilationUnit(File.ReadAllText(file));
            var expected = SyntaxFactory.ParseCompilationUnit(shape);
            if (input.ContainsDiagnostics || input.ContainsDirectives || expected.ContainsDiagnostics) return null;
            var tokens = input.DescendantTokens().ToArray();
            var mask = expected.DescendantTokens().ToArray();
            if (tokens.Length != mask.Length) return null;
            for (int i=0; i<tokens.Length; ++i)
            {
                var token = tokens[i];
                if (token.RawKind != mask[i].RawKind) return null;
                if (allowLiterals && (token.IsKind(SyntaxKind.StringLiteralToken) ||
                    token.IsKind(SyntaxKind.NumericLiteralToken) && token.Value is float)) continue;
                if (token.Text != mask[i].Text) return null;
            }
            return input.ReplaceTrivia(input.DescendantTrivia(),(_,_)=>default);
        }

        void Write(string key,CompilationUnitSyntax tree,string note)
        {
            var target = Path.Combine(output,key.Replace('/',Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target,tree.NormalizeWhitespace().ToFullString() + Environment.NewLine);
            var relative = "Assets/FrameWork/Scripts/"+key;
            converted.Add(new(relative,relative,"",1,[note]));
        }

        public bool UiRoot()
        {
            var parts = new Dictionary<string,string> {
                [""] = "",
                [".Attr"] = "",
                [".Extend"] = "public UiRoot(Transform trans):base(trans){} public UiRoot():base(){}",
                [".H"] = "public RectTransform RectTransformCamera; public Camera CameraCamera; public AddScripts AddScriptsCamera;",
                [".Fun"] = "protected override void HideUi(int index){} protected override void RemoveUi(int index){}",
                [".Awake"] = """
                    public override void Awake() {
                        base.Awake();
                        RectTransformCamera = GetGameObject().transform.Find("Camera/").GetComponent<RectTransform>();
                        CameraCamera = GetGameObject().transform.Find("Camera/").GetComponent<Camera>();
                        AddScriptsCamera = GetGameObject().transform.Find("Camera/").GetComponent<AddScripts>();
                    }
                    """
            };
            List<(string Key,CompilationUnitSyntax Tree)> accepted = [];
            foreach (var (suffix,body) in parts)
            {
                var key = "PrefabScript/UiRoot/UiRoot"+suffix+".cs";
                var attributes = suffix == ".Attr" ? "[UiMode(Mode.Normal)][ActorInfo(\"\",\"UiRoot\")]" : "";
                var shape = "using System.Collections.Generic; using UnityEngine; using UnityEngine.UI; namespace FrameWork { " +
                    attributes + "public partial class UiRoot : UiActor {" + body + "}}";
                if (Match(key,shape) is not {} syntax) return false;
                accepted.Add((key,syntax));
            }
            foreach (var (key,syntax) in accepted) Write(key,syntax,"已验证 UiRoot 分部类型及窗口回调。");
            return true;
        }

        public bool Entry()
        {
            const string key = "GameEntry.cs";
            var tree = Match(key,"""
                using Cysharp.Threading.Tasks;
                using FrameWork;
                using UnityEngine;
                namespace HotUpdate {
                    [Obfuz.ObfuzIgnore] [UnityEngine.Scripting.Preserve]
                    public static class GameEntry {
                        [UnityEngine.Scripting.Preserve]
                        public static async UniTask Start() {
                            FrameworkLauncher.ReportStartupProgress(0.36f, "配置");
                            await Config.InitializeAsync();
                            FrameworkLauncher.ReportStartupProgress(0.68f, "界面");
                            await UiManager.InitAsync(new UiRoot());
                            if (UiManager.GetCamera() == null) throw new System.InvalidOperationException("缺少相机");
                            Debug.Log("完成");
                            FrameworkLauncher.MarkHotUpdateStarted();
                        }
                    }
                }
                """,true);
            if (tree == null) return false;
            Write(key,(CompilationUnitSyntax)new TaskPort().Visit(tree)!,"迁移 UniTask 入口，游戏线程上初始化配置与界面。");
            return true;
        }

        public bool Test()
        {
            const string key = "Test/Test.cs";
            var tree = Match(key,"""
                using System; using Cysharp.Threading.Tasks; using FrameWork; using UnityEngine; using Xlsx;
                namespace HotUpdate.Test {
                    public class Test : MonoBehaviour {
                        private void Start() { ExTest().Forget(); }
                        private async UniTask ExTest() {
                            await Tool.LoadAllXlsx();
                            Debug.Log(Xlsx_Test_Query.XlsxDataAsOneKey.ByKeyGetValue(nameof(Xlsx_Test_Key.Test)).Key);
                        }
                    }
                }
                """);
            if (tree == null) return false;
            Write(key,(CompilationUnitSyntax)new TaskPort().Visit(tree)!,"异步表加载与类型化键查询。");
            return true;
        }

        sealed class TaskPort : CSharpSyntaxRewriter
        {
            public override SyntaxNode? VisitUsingDirective(UsingDirectiveSyntax node) =>
                node.Name?.ToString() == "Cysharp.Threading.Tasks"
                    ? node.WithName(SyntaxFactory.ParseName("System.Threading.Tasks")) : node;
            public override SyntaxNode? VisitAttributeList(AttributeListSyntax node) => null;
            public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node) =>
                node.Identifier.ValueText == "UniTask" ? SyntaxFactory.IdentifierName("Task") : node;
            public override SyntaxNode? VisitExpressionStatement(ExpressionStatementSyntax node)
            {
                if (node.Expression.ToString()=="ExTest().Forget()")
                    return SyntaxFactory.ParseStatement("FrameworkLauncher.RunOnGameThread(ExTest);");
                if (node.Expression is InvocationExpressionSyntax call && call.Expression.ToString()=="Debug.Log" &&
                    call.ArgumentList.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax text &&
                    text.Token.ValueText.Contains("HybridCLR",StringComparison.OrdinalIgnoreCase))
                    return SyntaxFactory.ParseStatement("Debug.Log(\"HotUpdate.GameEntry.Start：配置与界面初始化完成。\");");
                return base.VisitExpressionStatement(node);
            }
        }
    }

    const string UiRootAdapter = """
        namespace FrameWork;
        [UiMode(Mode.Normal), ActorInfo("", "UiRoot")]
        public partial class UiRoot : UiActor
        {
            public UiRoot() { }
            public UiRoot(UnityEngine.Transform parent) : base(parent) { }
            // CameraMarker
            public UnityEngine.RectTransform RectTransformCamera => transform.Find("Camera/")?.GetComponent<UnityEngine.RectTransform>();
            public UnityEngine.Camera CameraCamera => transform.Find("Camera/")?.GetComponent<UnityEngine.Camera>() ?? UiManager.GetCamera();
        }
        """;

    const string TestAdapter = """
        using Xlsx;
        namespace HotUpdate.Test;
        public sealed class Test : UnityEngine.MonoBehaviour
        {
            System.Threading.Tasks.Task loading;
            void Start() => loading = FrameWork.Tool.LoadAllXlsx();
            void Update()
            {
                if (loading == null || !loading.IsCompleted) return;
                var task = loading;
                loading = null;
                task.GetAwaiter().GetResult();
                var row = Xlsx_Test_Query.XlsxDataAsOneKey.ByKeyGetValue(nameof(Xlsx_Test_Key.Test));
                UnityEngine.Debug.Log(row.Key);
            }
        }
        """;

    const string Bootstrap = """
        using System.Threading.Tasks;
        using FrameWork;
        using Launcher = FrameWork.FrameworkLauncher;

        namespace HotUpdate;

        // All object creation stays on the game thread. Only data loading is asynchronous.
        public sealed class FrameworkLauncher : CuiGuang.Behaviour
        {
            Task loading;
            bool ui;
            void Start()
            {
                Launcher.ReportStartupProgress(.36f, "加载配置表");
                loading = Task.WhenAll(Config.InitializeAsync(), Tool.LoadAllXlsx());
            }

            void Update()
            {
                if (loading == null || !loading.IsCompleted) return;
                var completed = loading;
                loading = null;
                completed.GetAwaiter().GetResult();
                if (!ui)
                {
                    ui = true;
                    Launcher.ReportStartupProgress(.68f, "初始化界面");
                    loading = UiManager.InitAsync(new UiRoot());
                    return;
                }
                if (UiManager.GetCamera() == null) throw new System.InvalidOperationException("UI 根节点缺少 Camera。");
                Launcher.ReportStartupProgress(1f, "初始化完成");
                Launcher.MarkHotUpdateStarted();
                CuiGuang.Debug.Log("FrameWork 配置、数据表、UiRoot 和 Camera 已就绪。");
            }
        }
        """;

    static string GenerateQuery(string name, FrameworkSheet sheet)
    {
        // Names and scalar types were validated by FrameworkSheet. Never emit data values into source.
        var result = new StringBuilder("using System.Collections.Generic;\nusing System.Globalization;\nusing FrameWork;\nnamespace Xlsx;\n");
        string row = "Xlsx_"+name;
        string keyType = sheet.Types[0], keyName = sheet.Names[0];
        var symbols = sheet.Rows.Select(r=>r[0]).Where(k=>Regex.IsMatch(k,@"\A[\p{L}_][\p{L}_0-9]{0,79}\z"))
            .Where(k=>k!=row+"_Key" && k!="value__").Distinct(StringComparer.Ordinal);
        result.AppendLine($"public enum {row}_Key {{ {string.Join(", ", symbols.Select(k=>"@"+k))} }}");
        result.AppendLine($"public enum {row}_Type {{ {string.Join(", ",sheet.Names.Where(n=>n!="value__" && n!=row+"_Type").Select(n=>"@"+n))} }}");
        result.AppendLine($"public sealed class {row} : UnityEngine.ScriptableObject {{");
        for(int i=0;i<sheet.Names.Length;i++) result.AppendLine($"    public {sheet.Types[i]} @{sheet.Names[i]};");
        result.AppendLine("}");
        result.AppendLine($"public sealed class XlsxAsset_{name} : UnityEngine.ScriptableObject, IXlsxAsset {{");
        result.AppendLine($"    public List<{row}> Rows = new();");
        result.AppendLine("    public void Read(CuiGuang.Core.TableAsset table) {");
        result.AppendLine($"        var next = new List<{row}>(table.Rows.Count);");
        result.AppendLine($"        foreach (var r in table.Rows) next.Add(new {row} {{");
        for(int i=0;i<sheet.Names.Length;i++)
        {
            var value=sheet.Types[i] switch {
                "string"=>$"r.Cells[{i}]", "bool"=>$"bool.Parse(r.Cells[{i}])",
                var kind=>$"{kind}.Parse(r.Cells[{i}], CultureInfo.InvariantCulture)" };
            result.AppendLine($"            @{sheet.Names[i]} = {value},");
        }
        result.AppendLine("        });");
        result.AppendLine("        Rows = next;\n    }\n}");
        result.AppendLine($"public static class {row}_Query {{");
        result.AppendLine($"    public static List<{row}> data {{ get; private set; }}");
        result.AppendLine($"    public static XlsxData<{keyType},{row}> XlsxDataAsOneKey {{ get; private set; }}");
        result.AppendLine($"    static {row}_Query() => Update();");
        result.AppendLine("    public static void Update() {");
        result.AppendLine($"        var next = Tool.LoadXlsxAsset<XlsxAsset_{name}>(\"XlsxAsset_{name}\").Rows;");
        result.AppendLine($"        XlsxDataAsOneKey = new XlsxData<{keyType},{row}>(r => r.@{keyName}, next);");
        result.AppendLine("        data = next;\n    }\n}");
        return result.ToString();
    }
}
