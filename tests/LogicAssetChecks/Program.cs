using CuiGuang.Core;
using CuiGuang.Gameplay;

static void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException("FAILED: " + label);
}

static void Invalid(Action action)
{
    try { action(); }
    catch (InvalidDataException) { return; }
    throw new InvalidOperationException("invalid edit was accepted");
}

var dir = Directory.CreateTempSubdirectory("CGLogic-");
try
{
    var loaded = new Dictionary<string, LogicAsset>();
    foreach (var ext in new[] { ".cgbp", ".cgclip", ".cgstate", ".cgbt", ".cgbb", ".cgdialogue", ".cgquest", ".cgskill", ".cgtable" })
    {
        string path = Path.Combine(dir.FullName, "示例" + ext);
        var asset = LogicAsset.Create(ext);
        asset.Save(path, false);
        loaded.Add(ext, LogicAsset.Load(path));
        Check(loaded[ext].GetType() == asset.GetType(), "typed round trip " + ext);
    }

    string bp = Path.Combine(dir.FullName, "示例.cgbp");
    var graph = (BlueprintAsset)loaded[".cgbp"];
    graph.Nodes.Add(new(false, 450, 203.5, new() { Action = GameAction.PlaySound }));
    graph.Nodes.Add(new(true, 123, 246, new() { Event = EventKind.Timer, Interval = .35f }));
    graph.Edges.Add(new(0, 2, false));
    graph.Save(bp);
    var copy = (BlueprintAsset)LogicAsset.Load(bp);
    var rules = copy.Compile();
    Check(copy.Nodes.Count == 4 && rules.Count == 2 && !rules[1].Enabled && rules[1].Action == GameAction.PlaySound &&
        rules[0].GraphLayout.Length > 0, "blueprint disconnected nodes, shared input, disabled edge, layout");
    graph.Edges.Add(new(0, 9, true));
    Invalid(() => graph.Save(bp));
    Invalid(() => loaded[".cgquest"].Save(bp));
    Check(((BlueprintAsset)LogicAsset.Load(bp)).Edges.Count == 2, "invalid save preserves source");
    var malformed = Path.Combine(dir.FullName, "broken.cgbp");
    File.WriteAllText(malformed, """{"$logic":".cgbp","Nodes":null}""");
    Invalid(() => LogicAsset.Load(malformed));

    var animator = new AnimatorComponent();
    var state = (StateMachineAsset)loaded[".cgstate"];
    state.MovingClip = 2;
    state.JumpClip = 3;
    state.Apply(animator);
    var clip = (ClipAsset)loaded[".cgclip"];
    clip.Speed = -1;
    clip.Clip = 1;
    clip.Apply(animator);
    Check(animator.Clip == 1 && animator.Speed == -1 && animator.MovingClip == 2 && animator.JumpClip == 3,
        "clip preserves locomotion");
    state.JumpClip = -2;
    Invalid(() => state.Apply(animator));
    Check(animator.JumpClip == 3, "invalid state does not change target");

    var behavior = (BehaviorAsset)loaded[".cgbt"];
    var bb = (BlackboardAsset)loaded[".cgbb"];
    var story = (DialogueAsset)loaded[".cgdialogue"];
    var mission = (QuestAsset)loaded[".cgquest"];
    var ability = (SkillAsset)loaded[".cgskill"];
    var table = (TableAsset)loaded[".cgtable"];
    behavior.Root.Children.Add(new() { Op = BehaviorOp.Act, Action = GameAction.AddScore });
    behavior.Interval = .1f;
    ability.Self = new() { Attack = 5 };
    ability.Target = new() { Defense = -2 };
    var scene = World.Create(false);
    var owner = new GameObject("actor");
    scene.Objects.Add(owner);
    owner.Components.AddRange(rules);
    owner.Add(animator);
    var attached = owner.Add(new LogicAssetsComponent
    {
        Behavior = behavior, Blackboard = bb, Dialogue = story, Quest = mission, Skill = ability, Table = table
    });
    var clone = (LogicAssetsComponent)attached.Clone();
    clone.Blackboard!.Entries[0].Value = 0;
    clone.Behavior!.Root.Children.Clear();
    Check(bb.Entries[0].Value == 1 && behavior.Root.Children.Count == 3, "deep component clone");
    using var buffer = new MemoryStream();
    SceneFile.Write(scene, buffer);
    buffer.Position = 0;
    var restored = SceneFile.Read(buffer);
    var actor = restored.Objects.Single(o => o.Name == "actor");
    var runtime = actor.Get<LogicAssetsComponent>()!;
    using var play = new PlaySession(restored);
    play.Start();
    CuiGuang.Input.Sample(["F"]);
    play.Step(.1f);
    Check(play.Score == 2 && runtime.Values["Count"] == 1, "blueprint and AI action both run");
    runtime.Values["Alert"] = 0;
    CuiGuang.Input.Sample([]);
    play.Step(.1f);
    Check(play.Score == 2 && runtime.Values["Count"] == 1, "condition prevents action");
    var conversation = runtime.Conversation!;
    Check(conversation.Choose("这里是哪？") && conversation.Current?.Id == "town" &&
        conversation.Choose("再见") && conversation.Current == null, "dialogue links and exit");
    var quest = runtime.Mission!;
    var bag = new Inventory(2, [new("coin", 20)]);
    Check(quest.Accept() && quest.Report("collect", 3) && quest.TryClaim(bag) &&
        !quest.TryClaim(bag) && bag.Count("coin") == 10, "quest reward once");
    var caster = new Combatant(new(100, 8, 1));
    var target = new Combatant(new(100, 0, 3));
    Check(caster.TryCast(runtime.Ability!, target, out int damage) && damage == 15 && caster.Attack == 13 &&
        target.Defense == 1 && !caster.TryCast(runtime.Ability!, target, out _), "combat buffs and cooldown");
    Check(runtime.Table?.Lookup("potion", "Price") == "15" && runtime.Table.Lookup("potion", "unknown") == null, "table lookup");

    var fallback = new BehaviorAsset
    {
        Root = new()
        {
            Op = BehaviorOp.Selector,
            Children = [new() { Op = BehaviorOp.AtLeast, Key = "Missing" }, new() { Op = BehaviorOp.Set, Key = "Fallback" }]
        }
    };
    Check(fallback.Compile((_, _) => { })(runtime.Values) == NodeResult.Success && runtime.Values["Fallback"] == 1, "selector fallback");
    behavior.Interval = 0; Invalid(behavior.Validate);
    bb.Entries.Add(new()); Invalid(bb.Validate);
    story.Lines[0].Choices[0].Next = "absent"; Invalid(story.Validate);
    mission.Goals[0].Count = 0; Invalid(mission.Validate);
    ability.Self.Duration = 0; Invalid(ability.Validate);
    table.Rows[0].Cells[1] = "NaN"; Invalid(table.Validate);
    Console.WriteLine("PASS: 9 logic assets, validation, clone, scene round trip, gameplay and runtime.");
}
finally { dir.Delete(true); }
