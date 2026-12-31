using System.Numerics;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Gameplay;

static void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
}

static void TestBehavior()
{
    var brain = new GuardBrain([new(2, 0, 0), new(2, 0, -2)], 2, 4, 1);
    var p = brain.Tick(Vector3.Zero, null, .5f);
    Check(brain.Mode == GuardMode.Patrol && p == Vector3.UnitX, "Patrol");
    p = brain.Tick(p, new(1, 12, 3), .5f);
    Check(brain.Mode == GuardMode.Chase && p == new Vector3(1, 0, 1), "Chase on XZ");
    p = brain.Tick(p, new(1, 2, 2), .5f);
    Check(brain.Mode == GuardMode.Attack && p.Z == 1, "Reach and condition priority");
    p = brain.Tick(p, Vector3.One * 7, 2);
    Check(brain.Mode == GuardMode.Patrol && brain.Waypoint == 1 && p.X == 2, "Return to patrol");
    Console.WriteLine("PASS  behavior tree");
}

static void TestCombat()
{
    ItemDefinition[] items =
    [
        new("herb", 3, Heal: 8), new("axe", EquipmentSlot: "hand", Attack: 7),
        new("staff", EquipmentSlot: "hand", Defense: 3)
    ];
    var bag = new Inventory(4, items);
    Check(bag.TryAdd("herb", 4) && bag.UsedSlots == 2 && bag.TryAdd("axe") && bag.TryAdd("staff"), "Stack split");
    Check(!bag.TryAdd("herb", 3) && bag.Count("herb") == 4 && bag.TryAdd("herb", 2), "Fill existing stacks");
    var hero = new Combatant(new(20, 4, 1), bag);
    Check(bag.TryEquip("axe") && hero.Attack == 11 && bag.TryAdd("herb"), "Equip");
    Check(!bag.TryUnequip("hand") && bag.TryEquip("staff") && hero.Defense == 4 && bag.Count("axe") == 1, "Swap in full bag");
    Check(!bag.TryUse("herb", hero) && bag.Count("herb") == 7, "No waste at full health");
    Check(hero.TakeDamage(14) == 10 && bag.TryUse("herb", hero) && hero.Health == 18, "Mitigation and heal");
    var enemy = new Combatant(new(20, 2, 3));
    var skill = new Skill("cut", 1, 2, new("rage", 2, 5));
    Check(hero.TryCast(skill, enemy, out int damage) && damage == 3 && hero.Attack == 9, "Skill / buff");
    Check(!hero.TryCast(skill, enemy, out _) && enemy.Health == 17, "Cooldown");
    hero.Apply(new("rage", 1, 3));
    Check(hero.Attack == 7 && hero.BuffTime("rage") == 1, "Refresh without stacking");
    var restored = new Combatant(hero.Base, new(4, items, bag.Capture()), hero.Capture());
    restored.Tick(1);
    Check(restored.Attack == 4 && restored.Defense == 4 && restored.TryCast(skill, enemy, out _), "Timers after restore");
    enemy.TakeDamage(999);
    Check(!enemy.Alive && !enemy.TryCast(skill, hero, out _) && !bag.TryUse("herb", enemy), "Dead actors");
    Console.WriteLine("PASS  skills / buffs / inventory / equipment");
}

static void TestStory()
{
    var quest = new Quest("q", [new("gem", 2), new("wolf", 1)], [new("gem"), new("coin")]);
    var dialogue = new Dialogue([
        new("start", "ask", new DialogueChoice("take", "next", () => quest.Stage == QuestStage.Offered, () => quest.Accept()), new("leave")),
        new("next", "thanks", new DialogueChoice("ok"))]);
    dialogue.Start("start");
    Check(dialogue.Choose("leave") && dialogue.Current == null && !quest.Report("wolf"), "Decline");
    dialogue.Start("start");
    Check(dialogue.Choose("take") && dialogue.Current?.Id == "next" && dialogue.Choose("ok"), "Accept");
    dialogue.Start("start");
    Check(!dialogue.Choose("take") && dialogue.Choices.Count() == 1, "Choice condition");
    Check(quest.Report("gem", 9) && quest.Progress("gem") == 2 && !quest.Report("gem") &&
        quest.Stage == QuestStage.Active && quest.Report("wolf") && quest.Stage == QuestStage.Ready, "All objectives");
    var bag = new Inventory(2, [new("gem"), new("coin")]);
    Check(bag.TryAdd("gem") && !quest.TryClaim(bag) && bag.Count("gem") == 1 && quest.Stage == QuestStage.Ready, "Atomic reward");
    Check(bag.TryRemove("gem") && quest.TryClaim(bag) && !quest.TryClaim(bag) && bag.Count("coin") == 1, "Reward once");
    Console.WriteLine("PASS  quests / dialogue branches");
}

static void TestServices(string root)
{
    var pool = new ObjectPool<List<int>>(1, () => [], item => item.Clear(), prewarm: 1);
    if (!pool.TryRent(out var obj)) throw new Exception("Rent");
    obj.Add(3);
    Check(!pool.TryRent(out _) && pool.Return(obj) && !pool.Return(obj) && !pool.Return([]), "Pool bounds");
    Check(pool.TryRent(out var copy) && obj == copy && obj.Count == 0 && pool.CreatedCount == 1, "Pool reset");
    var texts = new TextCatalog("zh", new Dictionary<string, string> { ["a"] = "光", ["b"] = "月" });
    int changed = 0;
    texts.Changed += () => changed++;
    texts.Set("en", new Dictionary<string, string> { ["a"] = "Light {0}" });
    Check(texts.Use("en") && !texts.Use("zz") && changed == 1 && texts.Format("a", 2) == "Light 2" &&
        texts["b"] == "月" && texts["c"] == "c", "Locale / fallback");
    var slots = new SaveSlots<ItemStack>(root, validate: stack => stack.Count > 0);
    slots.Save(1, new("light", 1));
    slots.Save(2, new("moon", 2));
    slots.Save(1, new("light", 3));
    Check(slots.TryLoad(1, out var latest, out bool backup) && !backup && latest.Count == 3 &&
        slots.TryLoad(2, out var second, out _) && second.Id == "moon" && !slots.TryLoad(3, out _, out _), "Save slots");
    File.WriteAllText(slots.FileName(1), "{");
    Check(slots.TryLoad(1, out var recovered, out backup) && backup && recovered.Count == 1, "Backup recovery");
    slots.Save(1, new("light", 4));
    File.WriteAllText(slots.FileName(1), """{"Version":1,"Data":{"Id":"bad","Count":-1}}""");
    Check(slots.TryLoad(1, out recovered, out backup) && backup && recovered.Count == 1, "Keep good backup");
    Check(!new SaveSlots<ItemStack>(root, version: 2).TryLoad(2, out _, out _), "Reject unknown schema");
    var upgraded = new SaveSlots<ItemStack>(root, version: 2, migrate: (old, data) => old == 1 ?
        new(data.GetProperty("Id").GetString()!, data.GetProperty("Count").GetInt32() + 1) : null);
    Check(upgraded.TryLoad(2, out var converted, out backup) && !backup && converted.Count == 3 &&
        slots.TryLoad(2,out var legacy,out _) && legacy.Count == 2, "Migrate without modifying the original");
    upgraded.Save(2, new("moon", 4));
    Check(upgraded.TryLoad(2,out converted,out backup) && !backup && converted.Count == 4, "Latest schema skips migration");
    File.WriteAllText(slots.FileName(2), "{");
    Check(upgraded.TryLoad(2,out converted,out backup) && backup && converted.Count == 3, "Migrate legacy backup");
    Console.WriteLine("PASS  slots / corruption / pool / localization");
}

static void TestAdventure(string root)
{
    string scenePath = Path.Combine(root, "keeper.cgs");
    string saves = Path.Combine(root, "saves");
    var source = AdventureDemo.Create();
    string fingerprint = CuiGuang.Runtime.InputTape.Fingerprint(source);
    SceneFile.Save(source, scenePath);
    var original = SceneFile.Load(scenePath);
    Check(CuiGuang.Runtime.InputTape.Fingerprint(original)==fingerprint, "Shared CGS2 mesh replay identity");
    var scene = original.Clone();
    using var game = new PlaySession(scene);
    GameObject Find(string name) => game.Find(name) ?? throw new Exception("Missing " + name);
    var rules = Find("守灯人 · 玩法");
    var hud = rules.Components.OfType<HudComponent>().ToArray();
    var logic = rules.Get<AdventureComponent>()!;
    Check(logic != null && original.Objects.Single(o => o.Name == rules.Name).Get<AdventureComponent>() != logic,
        "Scene roundtrip and independent scripts");
    logic!.UseSaveDirectory(saves);
    game.Start();
    void Step(params string[] keys)
    {
        Input.Sample(keys);
        game.Step(.05f);
    }
    void Tap(string key) { Step(key); Step(); }
    void Move(int count, params string[] keys)
    {
        for (int i = 0; i < count; i++) Step(keys);
        Step();
    }
    bool Says(string text) => hud.Any(x => x.Text.Contains(text));
    Tap("E");
    Check(Says("Y 好") && Says("N 稍后"), "Open dialogue");
    Tap("L");
    Check(Says("Y Yes") && Says("N Later"), "Live dialogue localization");
    Tap("N");
    Check(Says("Come back"), "Decline branch");
    Tap("E"); Tap("E"); Tap("Y"); Tap("K");
    Check(Find("青霜剑").Enabled && Says("ATK 19"), "Accept quest and equip sword");
    Check(File.Exists(Path.Combine(saves,"Auto","slot-1.json")) && !File.Exists(Path.Combine(saves,"slot-1.json")),
        "Automatic checkpoint leaves manual slots untouched");
    Tap("U");
    Check(Says("Progress saved") && File.Exists(Path.Combine(saves, "slot-1.json")), "Save accepted quest");
    Move(17, "W");
    Check(!Find("灯芯 · 2").Enabled && Says("ATK 25"), "Collect and apply timed attack");
    bool hit = false;
    for (int i = 0; i < 120 && Find("赤面兽").Enabled; i++)
    {
        Step("J");
        hit |= scene.Objects.Any(o => o.Name.StartsWith("剑影 ·") && o.Enabled);
    }
    Check(hit && !Find("赤面兽").Enabled, "Attack, pooled hit effects and defeat");
    Move(8);
    Check(!scene.Objects.Any(o => o.Name.StartsWith("剑影 ·") && o.Enabled), "Return all hit effects");
    Check(!Says("HP 100 "), "Enemy reaches and attacks hero");
    Tap("H");
    Check(Says("Tea ×1"), "Drink healing tea");
    Move(20, "A");
    Move(40, "D");
    Move(27, "A");
    Move(17, "S");
    Check(!Find("灯芯 · 1").Enabled && !Find("灯芯 · 3").Enabled && Says("Return to the keeper"), "All objectives");
    Tap("U");
    Tap("E"); Tap("Y");
    Check(Find("长明冠").Enabled && Says("Tea ×3") && Says("Flame restored"), "Claim and equip quest reward");
    Tap("O"); Tap("U");
    Check(File.Exists(Path.Combine(saves, "slot-2.json")), "Save victory in another slot");
    Tap("R"); Tap("L");
    Check(!Find("长明冠").Enabled && Find("赤面兽").Enabled && Says("走到金袍"), "Restart after victory");
    Tap("B");
    Check(Find("长明冠").Enabled && !Find("赤面兽").Enabled,"Restore automatic checkpoint");
    Tap("R");
    Tap("I");
    Check(Find("长明冠").Enabled && !Find("赤面兽").Enabled && Says("Progress loaded"), "Restore victory and language");
    Tap("O"); Tap("O"); Tap("I");
    Check(!Find("长明冠").Enabled && !Find("赤面兽").Enabled && !Find("灯芯 · 3").Enabled, "Restore ready stage");
    File.WriteAllText(Path.Combine(saves, "slot-1.json"), "{");
    Tap("I");
    Check(Find("赤面兽").Enabled && Find("灯芯 · 2").Enabled && Says("Restored backup"), "Recover accepted quest");
    Move(17, "W");
    Move(260);
    Check(Says("Flame lost"), "Death without fighting");
    Tap("R");
    Check(Says("Stand by") && Find("灯芯 · 2").Enabled, "Respawn");
    Check(original.Objects.Single(o => o.Name == "灯芯 · 2").Enabled &&
        !original.Objects.Single(o => o.Name == "青霜剑").Enabled, "Play mode leaves original intact");
    Console.WriteLine("PASS  keeper CGS2 / PlaySession / dialogue / victory / save recovery / defeat / restart");
}

TestBehavior();
TestCombat();
TestStory();
var temp = Directory.CreateTempSubdirectory("CuiGuang-Gameplay-");
try { TestServices(temp.FullName); TestAdventure(temp.FullName); }
finally { temp.Delete(recursive: true); }
