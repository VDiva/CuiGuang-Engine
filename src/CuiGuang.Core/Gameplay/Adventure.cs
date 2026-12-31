using System.Numerics;
using CuiGuang.Core;
using static CuiGuang.Gameplay.AdventureDemo;

namespace CuiGuang.Gameplay;

/// <summary>Scene configuration is serialized. A session owns all live state, including its object pool.</summary>
public sealed partial class AdventureComponent
{
    AdventureRun? run;
    string? saveDirectory;

    /// <summary>Optional host override for the next Start. Untrusted scenes cannot set a filesystem path.</summary>
    public void UseSaveDirectory(string directory) => saveDirectory = Path.GetFullPath(directory);

    public override void Start(GameObject owner)
    {
        run = null;
        if (PlaySession.Current is not { } game) return;
        try
        {
            run = new AdventureRun(game, owner, saveDirectory ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CuiGuang", "Keeper", "Saves"));
        }
        catch (InvalidDataException e) { Debug.Log(e.Message); }
    }

    public override void Update(GameObject owner, float dt) => run?.Update(dt);
}

sealed record AdventureState(Vector3 HeroPosition, Vector3 GuardPosition, int Waypoint, string Language,
    CombatState Player, CombatState Enemy, InventoryState Inventory, QuestState Quest, int Collected);

/// <summary>Rebuild and validate a whole checkpoint before applying anything to the visible scene.</summary>
sealed class AdventureProgress
{
    static readonly ItemDefinition[] Items =
    [
        new("tea", StackLimit: 5, Heal: 35), new("sword", EquipmentSlot: "hand", Attack: 8),
        new("shard", StackLimit: 3), new("crown", EquipmentSlot: "head", Defense: 5)
    ];
    public readonly Inventory Bag;
    public readonly Combatant Player, Enemy;
    public readonly GuardBrain Brain;
    public readonly Quest Mission;
    public int Collected;

    public AdventureProgress(AdventureState? state = null)
    {
        if (state != null && (state.Inventory == null || state.Player == null || state.Enemy == null ||
            state.Quest == null || state.Waypoint is < 0 or > 1 || state.Language is not ("zh" or "en") ||
            !Inside(state.HeroPosition) || !Inside(state.GuardPosition) || state.Collected is < 0 or > 7))
            throw new InvalidDataException("Invalid checkpoint.");
        Bag = new(6, Items, state?.Inventory);
        Player = new(new(100, 11, 2), Bag, state?.Player);
        Enemy = new(new(92, 13, 3), state: state?.Enemy);
        Brain = new(Patrol, 1.55f, 3.8f, 1.1f, state?.Waypoint ?? 0);
        Mission = new("flame", [new("shard", 3), new("guard", 1)], [new("crown"), new("tea", 2)], state?.Quest);
        if (state == null)
        {
            Bag.TryAdd("sword");
            Bag.TryAdd("tea", 2);
            return;
        }
        Collected = state.Collected;
        int shards = BitOperations.PopCount((uint)Collected);
        if (shards != Bag.Count("shard") || shards != Mission.Progress("shard") ||
            Mission.Progress("guard") != (Enemy.Alive ? 0 : 1) || !Player.Alive ||
            (Bag.Equipped("head") == "crown") != (Mission.Stage == QuestStage.Rewarded) ||
            Bag.Count("sword") + (Bag.Equipped("hand") == "sword" ? 1 : 0) != 1)
            throw new InvalidDataException("Checkpoint progress is inconsistent.");
    }

    static bool Inside(Vector3 p) => Math.Abs(p.X) <= 5.5f && Math.Abs(p.Z) <= 3.6f && p.Y == 0;
    public static bool Valid(AdventureState state)
    {
        try { _ = new AdventureProgress(state); return true; }
        catch (InvalidDataException) { return false; }
    }
}

sealed partial class AdventureRun
{
    static readonly Skill Slash = new("slash", .48f, 3);
    static readonly Skill Claw = new("claw", 1.18f, 3);
    readonly PlaySession game;
    readonly GameObject hero, keeper, guard, blade, crown;
    readonly GameObject[] shards;
    readonly HudComponent[] hud;
    readonly ObjectPool<GameObject> flashes;
    readonly List<(GameObject Flash, float Life)> active = [];
    readonly SaveSlots<AdventureState> saves;
    readonly SaveSlots<AdventureState> automatic;
    readonly Dialogue dialogue;
    readonly TextCatalog text = BuildText();
    readonly Vector3 spawn, guardSpawn;
    AdventureProgress progress = new();
    string notice = "";
    float displayTime;
    int slot = 1;

    public AdventureRun(PlaySession game, GameObject owner, string directory)
    {
        this.game = game;
        GameObject Find(string name) => game.Find(name) ?? throw new InvalidDataException($"守灯人场景缺少对象「{name}」。");
        hero = Find(Hero);
        guard = Find(Guardian);
        keeper = Find(Keeper);
        blade = Find(Blade);
        crown = Find(Crown);
        spawn = hero.Position;
        guardSpawn = guard.Position;
        shards = Enumerable.Range(0, 3).Select(i => Find(Shard(i))).ToArray();
        hud = owner.Components.OfType<HudComponent>().ToArray();
        if (hud.Length < 3) throw new InvalidDataException("守灯人玩法需要状态、任务和操作三个界面元素。");
        int next = 0;
        flashes = new(FlashCount, () => Find(Flash(next++)), o => o.Enabled = false, prewarm: FlashCount);
        saves = new(directory, validate: AdventureProgress.Valid);
        automatic = new(Path.Combine(directory, "Auto"), count: 1, validate: AdventureProgress.Valid);
        dialogue = new([
            new("offer", "offer", new DialogueChoice("yes", Condition: () => progress.Mission.Stage == QuestStage.Offered,
                Action: () => { progress.Mission.Accept(); Tell("accepted"); }), new("no", "later")),
            new("later", "later", new DialogueChoice("ok")),
            new("reward", "reward", new DialogueChoice("yes", Condition: () => progress.Mission.Stage == QuestStage.Ready,
                Action: () =>
                {
                    if (!progress.Mission.TryClaim(progress.Bag)) { Tell("full"); return; }
                    progress.Bag.TryEquip("crown");
                    game.Burst?.Invoke(hero.Position + Vector3.UnitY);
                }), new("no"))
        ]);
        Refresh();
    }

    void Tell(string key)
    {
        notice = key;
        displayTime = 1.65f;
    }

    void Restore(AdventureState? state)
    {
        progress = new(state);
        hero.Position = state?.HeroPosition ?? spawn;
        guard.Position = state?.GuardPosition ?? guardSpawn;
        hero.Rotation = guard.Rotation = Vector3.Zero;
        if (state != null) text.Use(state.Language);
        dialogue.Close();
        displayTime = 0;
        foreach (var effect in active) flashes.Return(effect.Flash);
        active.Clear();
        Refresh();
    }

    void Checkpoint(bool saving, bool auto = false)
    {
        var storage = auto ? automatic : saves;
        int index = auto ? 1 : slot;
        try
        {
            if (saving)
            {
                storage.Save(index, new(hero.Position, guard.Position, progress.Brain.Waypoint, text.Language,
                    progress.Player.Capture(), progress.Enemy.Capture(), progress.Bag.Capture(), progress.Mission.Capture(),
                    progress.Collected));
                if (!auto) Tell("saved");
            }
            else if (storage.TryLoad(index, out var state, out bool backup))
            {
                Restore(state);
                Tell(backup ? "backup" : "loaded");
            }
            else Tell("empty");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Debug.Log(e.Message);
            Tell("error");
        }
    }

    static float Distance(GameObject a, GameObject b) =>
        new Vector2(a.Position.X - b.Position.X, a.Position.Z - b.Position.Z).Length();

    static void Face(GameObject actor, Vector3 direction)
    {
        if (direction.LengthSquared() > .00001f)
            actor.Rotation = new(0, MathF.Atan2(direction.X, direction.Z) / GameObject.Rad, 0);
    }

    void FlashHit(GameObject target, bool ice)
    {
        if (!flashes.TryRent(out var fx)) return;
        fx.Position = target.Position + Vector3.UnitY * .87f + Vector3.UnitZ * .37f;
        fx.Rotation = new(0, 0, ice ? 40 : -40);
        fx.Tint = ice ? new(.16f, 1, .96f, 1) : new(1, .22f, .07f, 1);
        fx.Scale = new(1.7f, .12f, .13f);
        fx.Enabled = true;
        active.Add((fx, .2f));
    }

    void TickFlashes(float dt)
    {
        for (int i = active.Count - 1; i >= 0; i--)
        {
            var (fx, life) = active[i];
            if (life <= dt)
            {
                flashes.Return(fx);
                active.RemoveAt(i);
                continue;
            }
            active[i] = (fx, life - dt);
            fx.Scale = new(1.7f, .6f * (life - dt), .13f);
        }
    }

    void Walk(float dt)
    {
        var move = new Vector3(Input.GetAxis("Horizontal"), 0, -Input.GetAxis("Vertical"));
        if (move.LengthSquared() > 1) move = Vector3.Normalize(move);
        Face(hero, move);
        hero.Position = Vector3.Clamp(hero.Position + move * (4 * dt), new(-5.3f, 0, -3.3f), new(5.3f, 0, 3.3f));
        if (Input.GetKeyDown("K"))
        {
            if (progress.Bag.Equipped("hand") == null) progress.Bag.TryEquip("sword");
            else progress.Bag.TryUnequip("hand");
        }
        if (Input.GetKeyDown("H")) Tell(progress.Bag.TryUse("tea", progress.Player) ? "healed" : "noHeal");
        if (Input.GetKeyDown("E") && Distance(hero, keeper) <= 2.05f)
        {
            displayTime = 0;
            if (progress.Mission.Stage == QuestStage.Offered) dialogue.Start("offer");
            else if (progress.Mission.Stage == QuestStage.Ready) dialogue.Start("reward");
            else if (progress.Mission.Stage == QuestStage.Active) Tell("hint");
        }
    }

    void Encounter(float dt)
    {
        bool fighting = progress.Mission.Stage == QuestStage.Active;
        if (fighting)
        {
            for (int i = 0; i < shards.Length; i++)
            {
                if ((progress.Collected & (1 << i)) != 0 || Distance(hero, shards[i]) > .85f) continue;
                if (!progress.Bag.TryAdd("shard")) continue;
                progress.Collected |= 1 << i;
                progress.Mission.Report("shard");
                progress.Player.Apply(new("spark", 7, Attack: 6));
                game.Burst?.Invoke(shards[i].Position);
            }
        }
        if (!progress.Enemy.Alive) return;
        var previous = guard.Position;
        guard.Position = progress.Brain.Tick(previous, fighting ? hero.Position : null, dt);
        Face(guard, progress.Brain.Mode == GuardMode.Patrol ? guard.Position - previous : hero.Position - guard.Position);
        if (!fighting) return;
        if (Input.GetKey("J") && Distance(hero, guard) < 2.25f && progress.Player.TryCast(Slash, progress.Enemy, out _))
        {
            Face(hero, guard.Position - hero.Position);
            FlashHit(guard, true);
            if (!progress.Enemy.Alive)
            {
                progress.Mission.Report("guard");
                game.Burst?.Invoke(guard.Position + Vector3.UnitY);
                return;
            }
        }
        if (progress.Brain.Mode == GuardMode.Attack && progress.Enemy.TryCast(Claw, progress.Player, out _))
            FlashHit(hero, false);
    }

    public void Update(float dt)
    {
        TickFlashes(dt);
        displayTime -= dt;
        if (Input.GetKeyDown("L")) text.Use(text.Language == "zh" ? "en" : "zh");
        if (Input.GetKeyDown("O")) slot = slot % saves.Count + 1;
        var previous = (progress.Mission.Stage,progress.Collected,progress.Enemy.Alive);
        bool loading = Input.GetKeyDown("I") || Input.GetKeyDown("B");
        if (loading) Checkpoint(false, Input.GetKeyDown("B"));
        else if (Input.GetKeyDown("R") && (!progress.Player.Alive || progress.Mission.Stage == QuestStage.Rewarded)) Restore(null);
        else if (dialogue.Current != null)
        {
            if (Input.GetKeyDown("Y")) dialogue.Choose("yes");
            else if (Input.GetKeyDown("N")) dialogue.Choose("no");
            else if (Input.GetKeyDown("E")) dialogue.Choose("ok");
        }
        else if (progress.Player.Alive)
        {
            progress.Player.Tick(dt);
            progress.Enemy.Tick(dt);
            Walk(dt);
            if (dialogue.Current == null) Encounter(dt);
            if (Input.GetKeyDown("U") && progress.Player.Alive && dialogue.Current == null) Checkpoint(true);
        }
        if (!loading && !Input.GetKeyDown("R") && progress.Player.Alive && dialogue.Current == null &&
            previous != (progress.Mission.Stage,progress.Collected,progress.Enemy.Alive))
            Checkpoint(true,auto:true);
        Refresh();
    }

    void Refresh()
    {
        guard.Enabled = progress.Enemy.Alive;
        blade.Enabled = progress.Bag.Equipped("hand") != null;
        crown.Enabled = progress.Bag.Equipped("head") != null;
        for (int i = 0; i < shards.Length; i++) shards[i].Enabled = (progress.Collected & (1 << i)) == 0;
        UpdateText();
    }
}
