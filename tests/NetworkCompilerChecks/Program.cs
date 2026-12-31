using System.Reflection;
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
