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
    ExtendedLogicChecks.Run(dir.FullName);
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
    {
        string typedPath = Path.Combine(dir.FullName, "KeyDoor.cgbp");
        var typed = BlueprintAsset.KeyDoor();
        typed.Nodes[4] = typed.Nodes[4] with { Collapsed=true };
        typed.Nodes[8].Data.Target = "fallback";
        typed.Nodes.Add(new(false,0,510,new()) { Flow=new(FlowOp.Object,"门") });
        typed.Edges.Add(new(10,8,true) { Output=FlowPin.Value,Input=FlowPin.Target });
        typed.Save(typedPath);
        var decoded = (BlueprintAsset)LogicAsset.Load(typedPath);
        Check(decoded.Edges.SequenceEqual(typed.Edges) && decoded.Nodes[4].Collapsed, "typed ports and folded node survive reload");
        var flowScene = World.Create(false);
        var controller = World.Primitive("球体"); controller.Name="controller";
        var door = World.Primitive("立方体"); door.Name="门";
        flowScene.Objects.AddRange([controller,door]);
        foreach(var rule in decoded.Compile()) controller.Add(rule);
        string scenePath = Path.Combine(dir.FullName,"flow.cgs");
        SceneFile.Save(flowScene,scenePath);
        using var liveFlow = new PlaySession(SceneFile.Load(scenePath));
        liveFlow.Start();
        CuiGuang.Input.Sample(["F"]); liveFlow.Step(.01f);
        Check(!liveFlow.Find("门")!.Enabled && liveFlow.BlueprintVariables(liveFlow.Find("controller")!)["Keys"]==0,
            "object pin overrides fallback target after scene reload");
        CuiGuang.Input.Sample([]); liveFlow.Step(.01f);
        CuiGuang.Input.Sample(["F"]); liveFlow.Step(.01f); CuiGuang.Input.Sample([]);
        Check(!liveFlow.Find("门")!.Enabled && door.Enabled, "second keypress follows false path and source scene stays intact");
        decoded.Edges.Add(new(2,6,true) { Output=FlowPin.Value,Input=FlowPin.A });
        Invalid(() => decoded.Save(typedPath));
    }
    {
        var controls = new GameObject("Pause controls");
        controls.Add(new VisualLogicComponent { Key = "P", Action = GameAction.Pause });
        controls.Add(new VisualLogicComponent { Key = "P", Action = GameAction.AddScore });
        controls.Add(new VisualLogicComponent { Key = "P", Action = GameAction.Restart, Enabled = false });
        using var game = new PlaySession(new Scene { Objects = { controls } });
        game.Start();
        game.Paused = true;
        game.Step(.02f);
        Check(game.Paused && game.Elapsed == 0, "idle pause freezes the game clock");
        controls.Enabled = false;
        CuiGuang.Input.Sample(["P"]); game.Step(.02f);
        Check(game.Paused, "inactive owner cannot resume play");
        controls.Enabled = true;
        CuiGuang.Input.Sample(["P"]); game.Step(.02f);
        Check(game.Paused, "held key cannot resume play");
        CuiGuang.Input.Sample([]);
        CuiGuang.Input.Sample(["P"]); game.Step(.02f);
        Check(!game.Paused && !game.RestartRequested && game.Score == 0 && game.Elapsed == 0,
            "only enabled pause controls respond while paused");
        CuiGuang.Input.Sample([]);
    }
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

    string graphFile = Path.Combine(dir.FullName, "Conditional.cgstate");
    var conditional = new StateMachineAsset
    {
        Nodes = [new(0, 100, 125), new(1, 390, 125), new(3, 100, 250)],
        Transitions = [new(0, 1, "Speed", AnimationCondition.Greater, .5f, .22f),
            new(-1, 0, "Stop", AnimationCondition.Trigger)],
        Markers = [new(1, .1f, "OnStep")]
    };
    conditional.Save(graphFile);
    var reloaded = (StateMachineAsset)LogicAsset.Load(graphFile);
    Check(reloaded.Nodes.SequenceEqual(conditional.Nodes) && reloaded.Transitions.SequenceEqual(conditional.Transitions)
        && reloaded.Markers.SequenceEqual(conditional.Markers), "state layout, conditions and events round trip");
    reloaded.Apply(animator);
    Check(animator.Transitions is [{ Threshold: .5f, Fade: .22f }, { From: -1 }] &&
        animator.Markers is [{ Function: "OnStep" }], "controller assignment");
    reloaded.Transitions[0] = reloaded.Transitions[0] with { Threshold = float.NaN };
    Invalid(() => reloaded.Apply(animator));
    Check(animator.Transitions![0].Threshold == .5f, "invalid edits preserve target");
    reloaded.Transitions.Clear();
    reloaded.Markers.Add(new(-1, 0, ""));
    Invalid(() => reloaded.Save(graphFile));
    Check(((StateMachineAsset)LogicAsset.Load(graphFile)).Transitions.Count == 2, "bad marker preserves previous file");
    Console.WriteLine("PASS conditional states, disconnected node, trigger, marker and invalid graph rejection");

    conditional.StateBlends[0] = new BlendTree1D { Parameter = "Speed", Nodes = [new(0, 0), new(1, 1), new(2, 3)] };
    conditional.Transitions[0] = conditional.Transitions[0] with
        { AdditionalConditions = [new("Grounded", AnimationCondition.If)] };
    conditional.Save(graphFile);
    var mixed = (StateMachineAsset)LogicAsset.Load(graphFile);
    mixed.Apply(animator);
    var copied = new StateMachineAsset();
    copied.CopyControllerFrom(animator);
    Check(copied.StateBlends[0].Nodes.Length == 3 && copied.Transitions[0].Rule(1).Parameter == "Grounded",
        "state blend and compound condition round trip");
    mixed.StateBlends[0].Nodes[1] = new(1, 0);
    Invalid(() => mixed.Apply(animator));
    mixed.StateBlends[0].Nodes[1] = new(1, 1);
    mixed.Transitions[0].AdditionalConditions![0] = new("", AnimationCondition.Trigger);
    Invalid(() => mixed.Save(graphFile));
    copied.StateBlends[0].Nodes[1] = new(1, 9);
    Check(animator.StateBlends![0].Nodes[1].Threshold == 1 && animator.Transitions![0].Rule(1).Parameter == "Grounded",
        "state blend deep copy and invalid condition isolation");
    File.WriteAllText(graphFile, """{"$logic":".cgstate","Clip":0,"Transitions":[{"From":0,"To":1,"Parameter":"Run","Condition":0}]}""");
    var legacy = (StateMachineAsset)LogicAsset.Load(graphFile);
    legacy.Apply(animator);
    Check(animator.StateBlends == null && animator.Transitions![0].RuleCount == 1, "legacy state overwrites previous blend");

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
