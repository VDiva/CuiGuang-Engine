using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Editor;

static class ObfuscationChecks
{
    const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Run(string root)
    {
        string assets = Directory.CreateDirectory(Path.Combine(root,"Assets")).FullName;
        string first = Path.Combine(assets,"Rules.cs"), second = Path.Combine(assets,"Save.cs");
        const string rules = """
            using System.Reflection;
            using System.Runtime.CompilerServices;
            namespace Trial;
            public interface IScore { int Award(int value); }
            public sealed partial class Rewards : IScore
            {
                private int hiddenMultiplier = 3;
                private int ApplyBonus(int amount) => amount * hiddenMultiplier;
                private T Forward<T>(T value) => value;
            }
            public sealed class Bindings
            {
                private int NamedCallback() => 4;
                private int ReflectedCallback() => 5;
                private int ConstantCallback() => 8;
                [Obfuscation(Exclude=true)] private int ManualCallback() => 6;
                public string Name() => nameof(NamedCallback);
                public int Invoke()
                {
                    const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
                    return (int)GetType().GetMethod("ReflectedCallback",flags).Invoke(this,null) +
                        (int)GetType().GetMethod("Constant" + "Callback",flags).Invoke(this,null);
                }
                private int savedCoins = 7;
                public object Snapshot() => new { savedCoins };
                private int savedLevel = 9;
                public int ReadLevel()
                {
                    var snapshot = (this.savedLevel, score: 2);
                    return snapshot.savedLevel;
                }
                private static string Caller([CallerMemberName] string name = "") => name;
                private string fieldCaller = Caller();
                public string FieldTrace() => fieldCaller;
                private string TraceOrigin() => Caller();
                public string Trace() => TraceOrigin();
                private static string Source(int value, [CallerArgumentExpression("value")] string text = "") => text;
                private int trackedScore = 11;
                public string Expression() => Source(this.trackedScore);
            }
            [Obfuscation(Exclude=true)]
            public sealed class DynamicBindings
            {
                private int rewardCap = 10;
                private int ComputeReward() => rewardCap;
                public int Invoke(string suffix) => (int)GetType().GetMethod("Compute" + suffix,
                    BindingFlags.NonPublic | BindingFlags.Instance).Invoke(this,null);
            }
            public class Stage : Behaviour
            {
                [Serialize, FormerlySerializedAs("startingPoints")] private int points;
                private void Awake() => points++;
                private void Start() => gameObject.Position = new Vector3(new Rewards().Award(points),0,0);
            }
            public class Authority : CuiGuang.Networking.NetworkBehaviour
            {
                public int Score;
                [CuiGuang.Networking.Command] private void Grant(int amount) => Score = new Rewards().Award(amount);
            }
            """;
        const string save = """
            using System.Text.Json.Serialization;
            namespace Trial;
            public sealed partial class Rewards
            {
                public int Award(int value)
                {
                    Func<int,int> apply = ApplyBonus;
                    return Forward<int>(apply(value)) + this.hiddenMultiplier;
                }
            }
            [JsonConverter(typeof(JsonStringEnumConverter<Rank>))]
            public enum Rank { Bronze, Gold }
            public sealed class Profile
            {
                [JsonPropertyName("player_name")] public string PlayerName { get; }
                [JsonConstructor] public Profile(string playerName) => PlayerName = playerName;
                public Rank Level { get; set; }
                [JsonInclude] private int gems;
                [JsonInclude] public int Health;
                private int transientPoints = 2;
                private void Reward(int bonus) => gems += bonus + transientPoints;
                public static void Resume(string directory)
                {
                    var slots = new CuiGuang.Gameplay.SaveSlots<Profile>(directory);
                    if (!slots.TryLoad(1, out var profile, out bool backup) || backup)
                        throw new InvalidOperationException("Legacy slot did not load");
                    profile.Reward(1);
                    slots.Save(1,profile);
                }
            }
            [Serializable] public class Inventory
            {
                [Serialize] private int count;
                public string Item;
            }
            """;
        File.WriteAllText(first,rules);
        File.WriteAllText(second,save);
        GameCompiler.Result Compile(bool export = true, bool reverse = false, bool? debug = null)
        {
            var result = GameCompiler.Compile(reverse ? [second, first] : [first, second], forExport:export, debug:debug, projectRoot:root);
            if (result.Assembly==null) throw new Exception(string.Join("\n",result.Issues.Select(i=>i.Message)));
            return result;
        }

        static Assembly Inspect(GameCompiler.Result result, bool renamed)
        {
            var assembly = Assembly.Load(result.Assembly!);
            var rules = assembly.GetType("Trial.Rewards",true)!;
            Check((rules.GetField("hiddenMultiplier",Private)==null)==renamed,
                $"Unexpected private field name, expected renamed = {renamed}");
            foreach (var name in new[] { "ApplyBonus", "Forward" })
                Check((rules.GetMethod(name,Private)==null)==renamed,
                    $"Unexpected private method name for {name}, expected renamed = {renamed}");
            if (renamed)
            {
                var method = rules.GetMethods(Private).Single(m => m.IsGenericMethod);
                Check(result.SymbolMap?.TryGetValue(method.Name,out var original)==true && original.Contains("Rewards.Forward"),
                    "Local symbol map missing renamed generic method");
            }
            else Check(result.SymbolMap==null,"Unexpected symbol map for non-obfuscated builds");
            var contract = assembly.GetType("Trial.IScore",true)!;
            Check(contract.GetMethod("Award")!.Invoke(Activator.CreateInstance(rules),[5]) is 18,
                "Cross-file private field, method group and interface calls");
            return assembly;
        }

        var release = Compile();
        var game = Inspect(release,true);
        Check(Compile(reverse:true).Assembly!.SequenceEqual(release.Assembly!),"Unchanged scripts must yield identical bytes for delta builds");
        var authority = game.GetType("Trial.Authority",true)!;
        var peer = Activator.CreateInstance(authority);
        authority.GetMethod("__cgnet_Grant",Private)!.Invoke(peer,[5]);
        Check(authority.GetMethod("Grant",Private)!=null && authority.GetField("Score")!.GetValue(peer) is 18,
            "Command proxy, attributed receiver and calls to private code");
        var binding = game.GetType("Trial.Bindings",true)!;
        var instance = Activator.CreateInstance(binding);
        Check(binding.GetMethod("Name")!.Invoke(instance,null) is "NamedCallback" &&
            binding.GetMethod("Invoke")!.Invoke(instance,null) is 13 &&
            binding.GetMethod("ManualCallback",Private)?.Invoke(instance,null) is 6,
            "nameof, reflection with literal and constant names, and explicit exclusion");
        var snapshot = binding.GetMethod("Snapshot")!.Invoke(instance,null);
        Check(JsonSerializer.Serialize(snapshot)=="""{"savedCoins":7}""","Inferred anonymous JSON property changed");
        Check(binding.GetMethod("ReadLevel")!.Invoke(instance,null) is 9,"Inferred tuple name changed");
        Check(binding.GetMethod("Trace")!.Invoke(instance,null) is "TraceOrigin" &&
            binding.GetMethod("FieldTrace")!.Invoke(instance,null) is "fieldCaller" &&
            binding.GetMethod("Expression")!.Invoke(instance,null) is "this.trackedScore",
            "CallerMemberName or CallerArgumentExpression changed");
        var dynamicBindings = game.GetType("Trial.DynamicBindings",true)!;
        Check(dynamicBindings.GetField("rewardCap",Private)!=null &&
            dynamicBindings.GetMethod("Invoke")!.Invoke(Activator.CreateInstance(dynamicBindings),["Reward"]) is 10,
            "Class exclusion must preserve dynamically constructed reflection names");

        const string legacy = """{"player_name":"小雨","Level":"Gold","gems":12,"Health":80}""";
        var profile = JsonSerializer.Deserialize(legacy,game.GetType("Trial.Profile",true)!)!;
        Check(JsonNode.DeepEquals(JsonNode.Parse(legacy),JsonSerializer.SerializeToNode(profile)),
            "System.Text.Json constructor, enum, property aliases and included fields must round-trip");
        var slot = Path.Combine(root,"slot-1.json");
        File.WriteAllText(slot,"""{"Version":1,"Data":""" + legacy + "}");
        var profileType = profile.GetType();
        Check(profileType.GetMethod("Reward",Private)==null && profileType.GetField("transientPoints",Private)==null,
            "Private implementation of a save model should still be obfuscated");
        profileType.GetMethod("Resume")!.Invoke(null,[root]);
        var expected = JsonNode.Parse(legacy)!;
        expected["gems"]=15;
        Check(JsonNode.DeepEquals(expected,JsonNode.Parse(File.ReadAllText(slot))!["Data"]),
            "SaveSlots must load and update pre-obfuscation JSON without changing keys");
        const string inventory = """{"count":4,"Item":"Potion"}""";
        var bag = JsonUtility.FromJson(inventory,game.GetType("Trial.Inventory",true)!)!;
        Check(JsonNode.DeepEquals(JsonNode.Parse(inventory),JsonNode.Parse(JsonUtility.ToJson(bag))),
            "JsonUtility must retain private serialized fields");

        using (var library = new ScriptLibrary(release.Assembly!))
        using (var session = new PlaySession(World.Create(false)))
        {
            var actor = new GameObject("Rewards");
            actor.Add(new ScriptComponent {ClassName="Trial.Stage",Fields=new() {["startingPoints"]="4"}});
            session.Scene.Objects.Add(actor);
            session.Start(library,root);
            Check(actor.Position.X==18,"Old scene binding and private Awake/Start callbacks");
        }
        Inspect(Compile(export:false),false);
        Inspect(Compile(debug:true),false);
        new ProjectSettings { DevelopmentBuild=true }.Save(root);
        Inspect(Compile(),false);
        new ProjectSettings { ObfuscateScripts=false }.Save(root);
        Inspect(Compile(),false);
        Check(File.ReadAllText(first)==rules && File.ReadAllText(second)==save,"Build changed script sources");
        Console.WriteLine("PASS  release obfuscation, stable JSON and scene bindings, deterministic output and opt-out");
    }
}
