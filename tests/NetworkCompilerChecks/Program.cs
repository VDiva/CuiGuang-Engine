using System.Reflection;
using System.Reflection.Metadata;
using System.Security.Cryptography;
using CuiGuang.Core;
using CuiGuang.Editor;

static void Check(bool ok, string reason)
{
    if (!ok) throw new InvalidOperationException(reason);
}

var dir = Directory.CreateTempSubdirectory("cg-net-compiler-");
try
{
    string source = Path.Combine(dir.FullName, "NetPlayer.cs");
    GameCompiler.Result Compile(string text)
    {
        File.WriteAllText(source, text);
        return GameCompiler.Compile([source]);
    }

    var output = Compile("""
        using CuiGuang.Networking;
        using Send = CuiGuang.Networking.CommandAttribute;
        public enum Team { Blue, Red }
        public class Actor : NetworkBehaviour
        {
            public int Hit;
            [Send]
            protected void Attack(
                int @value, Team team = Team.Red)
            {
                Hit += @value;
            }
            public class Nested : NetworkBehaviour
            {
                [Command] void Jump() { }
            }
        }
        public partial class Player : Actor
        {
            [global::CuiGuang.Networking.ClientRpc]
            private void Show() => Hit++;
            public void SendAttack() => Attack(@value: 7);
            public void SendShow() => Show();
        }
        public partial class Player
        {
            [Command] void Move(Vector2 a, Vector3 b, Vector4 c, Quaternion q, bool d, double e, ulong f, string g) { }
        }
        namespace Unrelated
        {
            public class CommandAttribute : Attribute { }
            public class Local { [Command] public int Run() => 123; }
        }
        """);
    Check(output.Assembly != null, string.Join("\n", output.Issues.Select(i => i.Message)));
    var assembly = Assembly.Load(output.Assembly!);
    var player = assembly.GetType("Player", true)!;
    var actor = player.BaseType!;
    const BindingFlags methods = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    var instance = Activator.CreateInstance(player)!;
    foreach (string call in new[] { "SendAttack", "SendShow" })
    {
        try
        {
            player.GetMethod(call)!.Invoke(instance, null);
            throw new Exception("Unbound direct call ran locally: " + call);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { }
    }
    Check((int)actor.GetField("Hit")!.GetValue(instance)! == 0, "Unbound command/RPC executed its body");
    foreach (var (owner, name, attr) in new[]
    {
        (actor, "Attack", "CommandAttribute"), (player, "Show", "ClientRpcAttribute"),
        (player, "Move", "CommandAttribute"), (actor.GetNestedType("Nested")!, "Jump", "CommandAttribute")
    })
    {
        var proxy = owner.GetMethod(name, methods)!;
        var receiver = owner.GetMethod("__cgnet_" + name, methods)!;
        Check(!proxy.CustomAttributes.Any(a => a.AttributeType.Name == attr) &&
            receiver.CustomAttributes.Single(a => a.AttributeType.Name == attr).AttributeType.Namespace == "CuiGuang.Networking",
            "Expected exactly one attributed receiver for " + name);
    }
    actor.GetMethod("__cgnet_Attack", methods)!.Invoke(instance, [7, Type.Missing]);
    player.GetMethod("__cgnet_Show", methods)!.Invoke(instance, null);
    Check((int)actor.GetField("Hit")!.GetValue(instance)! == 8, "Receiver did not execute original body");
    var local = assembly.GetType("Unrelated.Local")!;
    Check((int)local.GetMethod("Run")!.Invoke(Activator.CreateInstance(local), null)! == 123, "Unrelated attribute changed");
    Console.WriteLine("PASS  semantic command/RPC binding, aliases, inherited and nested scripts, direct calls and receivers");

    foreach (string invalid in new[]
    {
        "[Command] static void Run() { }", "[Command] virtual public void Run() { }",
        "[ClientRpc] int Run() => 2;", "[Command] void Run(ref int x) { }",
        "[Command] void Run<T>() { }", "[Command] void Run(object x) { }",
        "[Command] void Run(int a,int b,int c,int d,int e,int f,int g,int h,int i) { }",
        "[ClientRpc,Command] void Run() { }", "[Command] void Run() { } void Run(int x) { }",
        "[Command] void Run() { } void __cgnet_Run() { }", "[ClientRpc] void __cgnet_Show() { }"
    })
    {
        var rejected = Compile("using CuiGuang.Networking;\npublic class Probe : NetworkBehaviour\n{\n" + invalid + "\n}");
        Check(rejected.Assembly == null && rejected.Issues.Any(i => i.Message.StartsWith("CGNET001") &&
            i.File == source && i.Line == 4), "Invalid RPC not diagnosed at its declaration: " + invalid);
    }
    Check(Compile("class Bad { [CuiGuang.Networking.Command] void Run() { } }")
        .Issues.Any(i => i.Message.StartsWith("CGNET001")), "RPC outside a NetworkBehaviour");
    var broken = Compile("""
        using CuiGuang.Networking;
        public class Probe : NetworkBehaviour
        {
            [Command]
            void Do(
                int value) { }
            [ClientRpc] void Done() => BadSymbol();
        }
        """);
    Check(broken.Issues.Any(i => i.Line == 7 && i.Message.Contains("BadSymbol")), "Roslyn source line changed");
    Console.WriteLine("PASS  invalid network signatures, duplicate names, compiler source locations");
    ObfuscationChecks.Run(Path.Combine(dir.FullName,"Obfuscation"));

    // These sources are distributed as scripts. Compiling them via MSBuild alone
    // can hide missing references and imports provided only by the .NET SDK.
    foreach (string name in new[] { "Entities", "Multiplayer", "Backpack", "Orbit", "Tweening" })
    {
        string example = Path.Combine(AppContext.BaseDirectory, "examples", name);
        var sources = Directory.GetFiles(example, "*.cs", SearchOption.AllDirectories);
        var exampleBuild = GameCompiler.Compile(sources, forExport: true);
        Check(exampleBuild.Assembly != null,
            string.Join("\n", exampleBuild.Issues.Select(i => $"{i.File}:{i.Line}  {i.Message}")));
        using var exampleLibrary = new ScriptLibrary(exampleBuild.Assembly!);
        if (name == "Tweening")
        {
            var pickup = new GameObject("Pickup") { Position = new(0, 2, 0) };
            pickup.Add(new ScriptComponent { ClassName = "FloatingPickup" });
            using var session = new PlaySession(new Scene { Objects = { pickup } });
            session.Start(exampleLibrary);
            for (int i = 0; i < 8; i++) session.Step(.1f);
            Check(Math.Abs(pickup.Position.Y - 2.35f) < .0001f && Math.Abs(pickup.Rotation.Y - 180) < .001f,
                "Concurrent floating and turning in exported script");
            pickup.Enabled = false;
            session.Step(.1f);
            Check(pickup.Position.Y == 2 && pickup.Rotation.Y == 0 && CuiGuang.DOTween.TotalActiveTweens() == 0,
                "Disabling the pickup rewinds its animation");
        }
        if (name == "Backpack")
        {
            using var session = new PlaySession(World.Create(false));
            session.Start(exampleLibrary, example);
            GameObject WaitFor(string window)
            {
                long deadline = Environment.TickCount64 + 5000;
                while (session.Find(window) == null)
                {
                    if (Environment.TickCount64 >= deadline) throw new TimeoutException(window);
                    session.Step(.01f);
                    Thread.Sleep(1);
                }
                return session.Find(window)!;
            }
            var bag = WaitFor("BackpackWindow");
            var button = bag.Get<HudComponent>()!;
            Check(button.Text.Contains("回春丹") && session.ClickHud(bag, button), "Open backpack item details");
            var details = WaitFor("ItemDetails");
            var back = session.Find("Back")!;
            Check(session.Find("Item")!.Get<HudComponent>()!.Text.Contains("回春丹") && !session.ClickHud(bag, button)
                && session.ClickHud(back, back.Get<HudComponent>()!), "Backpack modal and CloseUi");
            session.Step(.16f);
            Check(!details.ActiveInHierarchy && bag.ActiveInHierarchy, "CloseUi returns to the backpack");
            void Toggle()
            {
                CuiGuang.Input.Sample(["B"], default, []);
                session.Step(.01f);
                CuiGuang.Input.Sample([], default, []);
                session.Step(.01f);
            }
            Toggle();
            Check(!bag.ActiveInHierarchy, "Hide backpack");
            Toggle();
            Check(bag.ActiveInHierarchy && session.Find("BackpackWindow") == bag, "Reopen cached backpack");
        }
        Console.WriteLine($"PASS  {name} sample compiled and loaded from {sources.Length} script(s)");
    }

    // Export a fixture without loading a native library or starting Steam.
    const string dll = "steam_api64.dll";
    const string devId = "steam_appid.txt";
    var project = dir.CreateSubdirectory("Project");
    var template = dir.CreateSubdirectory("Player");
    var sdk = project.CreateSubdirectory(Path.Combine("Steamworks", "redistributable_bin", "win64"));
    var playerFile = Path.Combine(template.FullName, "CuiGuang.Player.exe");
    File.WriteAllText(playerFile, "fixture");
    foreach (var folder in new[] { project, template, sdk })
        File.WriteAllText(Path.Combine(folder.FullName, devId), "dev");
    File.WriteAllText(Path.Combine(project.FullName, dll), "unrelated");
    File.WriteAllText(Path.Combine(project.CreateSubdirectory("Assets").FullName, dll), "unrelated");
    File.WriteAllText(Path.Combine(sdk.FullName, "steam_api.dll"), "32-bit");
    void Export(string? expected, string root)
    {
        var output = GameBuilder.WriteGame(Path.Combine(dir.FullName, "Build"), World.Create(false), playerFile, null, root);
        Check(!File.Exists(Path.Combine(output, devId)) && !File.Exists(Path.Combine(output, "steam_api.dll")),
            "Development App ID or wrong architecture shipped");
        string path = Path.Combine(output, dll);
        Check((File.Exists(path) ? File.ReadAllText(path) : null) == expected, "Incorrect redistributable: " + expected);
    }
    Export(null, project.FullName);
    File.WriteAllText(Path.Combine(template.FullName, dll), "template");
    Export("template", project.FullName);
    File.WriteAllText(Path.Combine(sdk.FullName, dll), "project");
    Export("project", project.FullName);
    Console.WriteLine("PASS  Steam export optional, template fallback, SDK preference, development App ID exclusion");

    var plugins = dir.CreateSubdirectory("PluginProject/Assets/Plugins/Modules");
    var plugin = Compile("""
        public abstract class ProjectBase : Behaviour
        {
            protected static int ReadValue() => 41;
        }
        """);
    Check(plugin.Assembly != null, "Plugin fixture failed to compile");
    string pluginPath = Path.Combine(plugins.FullName, "renamed.dll");
    File.WriteAllBytes(pluginPath, plugin.Assembly!);
    File.WriteAllText(Path.Combine(plugins.FullName, "native.dll"), "not a managed assembly");
    var scripts = dir.CreateSubdirectory("PluginProject/Assets/Scripts");
    string gameScript = Path.Combine(scripts.FullName, "Probe.cs");
    File.WriteAllText(gameScript, """
        public sealed class Probe : ProjectBase
        {
            public int Answer = ReadValue() + 1;
            public void Start() => System.IO.File.WriteAllText("probe.txt", Answer.ToString());
        }
        """);
    var preview = GameCompiler.Compile([gameScript]);
    var release = GameCompiler.Compile([gameScript], forExport: true);
    Check(preview.Assembly != null && preview.Symbols is { Length: > 0 } && release.Assembly != null,
        string.Join("\n", preview.Issues.Concat(release.Issues).Select(i => i.Message)));
    using (var provider = MetadataReaderProvider.FromPortablePdbStream(new MemoryStream(preview.Symbols!)))
    {
        var reader = provider.GetMetadataReader();
        var document = reader.Documents.Select(reader.GetDocument).Single(d => reader.GetString(d.Name) == gameScript);
        Check(reader.GetBlobBytes(document.Hash).SequenceEqual(SHA256.HashData(File.ReadAllBytes(gameScript))),
            "Debug symbols must match the script bytes on disk");
    }
    var repeat = GameCompiler.Compile([gameScript], forExport: true);
    Check(repeat.Assembly != null && repeat.Assembly.SequenceEqual(release.Assembly!), "Plugin export must be deterministic");
    File.Delete(pluginPath); // No assembly resolution can use the source tree after this point.
    var probe = new ScriptComponent { ClassName = "Probe" };
    foreach (var build in new[] { preview, release })
    {
        using var scriptsDll = new ScriptLibrary(build.Assembly!, build.Symbols);
        Check(scriptsDll.Inspect(probe).Single(f => f.Name == "Answer").Value is 42,
            "A script must resolve its embedded plugin base class by assembly identity");
    }
    Console.WriteLine("PASS  managed plugin embedded in preview, deterministic release and independent script load");

    if (args is ["--player", var playerTemplate])
    {
        var scene = World.Create(false);
        scene.Objects.Add(new GameObject("Plugin probe") { Components = { probe } });
        var folder = GameBuilder.WriteGame(Path.Combine(dir.FullName, "PlayerCheck"), scene,
            Path.GetFullPath(playerTemplate), release.Assembly, Path.Combine(dir.FullName, "PluginProject"));
        using var check = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            Path.Combine(folder, "Game.exe"), "--check --warp")
            { WorkingDirectory = folder, CreateNoWindow = true, UseShellExecute = false })!;
        if (!check.WaitForExit(90_000))
        {
            check.Kill();
            check.WaitForExit();
            throw new TimeoutException("Exported Player did not complete its check.");
        }
        var report = Path.Combine(folder, "player-check.txt");
        var error = Path.Combine(folder, "player-error.log");
        Check(check.ExitCode == 0 && File.Exists(report),
            File.Exists(error) ? File.ReadAllText(error) : $"Player exit {check.ExitCode}");
        Check(File.ReadAllText(Path.Combine(folder, "probe.txt")) == "42" &&
            File.ReadAllText(report).Contains("DXGI") && new FileInfo(Path.Combine(folder, "player.png")).Length > 500,
            "Published Player must execute the embedded dependency and capture the swap chain");
        Console.WriteLine("PASS  " + File.ReadAllText(report));
    }

    var linked = dir.CreateSubdirectory("Linked");
    string link = Path.Combine(linked.FullName, "Steamworks");
    try { Directory.CreateSymbolicLink(link, Path.Combine(project.FullName, "Steamworks")); }
    catch (UnauthorizedAccessException) { Console.WriteLine("SKIP  creating symlinks requires permission"); }
    catch (IOException e) when ((e.HResult & 0xFFFF) == 1314) { Console.WriteLine("SKIP  symlink privilege unavailable"); }
    if (Directory.Exists(link))
    {
        try { Export("template", linked.FullName); }
        finally { Directory.Delete(link); }
        Console.WriteLine("PASS  linked SDK directory excluded");
    }
}
finally { dir.Delete(true); }
