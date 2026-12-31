namespace CuiGuang.Gameplay;

public sealed record Attributes(int MaxHealth, int Attack, int Defense);
public sealed record Buff(string Id, float Duration, int Attack = 0, int Defense = 0);
public sealed record Skill(string Id, float Cooldown, int Power, Buff? SelfBuff = null, Buff? TargetBuff = null);
public sealed record CombatState(int Health, Buff[] Buffs, Dictionary<string, float> Cooldowns);

/// <summary>One actor's mutable combat state. Advance time with the simulation, including off-screen actors.</summary>
public sealed class Combatant
{
    readonly List<Buff> buffs = [];
    readonly Dictionary<string, float> cooldowns = [];
    readonly List<string> ticking = [];
    readonly Inventory? gear;
    public Attributes Base { get; }
    public int Health { get; private set; }
    public bool Alive => Health > 0;
    public int Attack => Stat(Base.Attack, gear?.AttackBonus ?? 0, b => b.Attack);
    public int Defense => Stat(Base.Defense, gear?.DefenseBonus ?? 0, b => b.Defense);

    int Stat(int basic, int bonus, Func<Buff, int> modifier)
    {
        long value = (long)basic + bonus;
        foreach (var buff in buffs) value += modifier(buff);
        return (int)Math.Clamp(value, 0, int.MaxValue);
    }

    public Combatant(Attributes attributes, Inventory? equipment = null, CombatState? state = null)
    {
        if (attributes.MaxHealth <= 0 || attributes.Attack < 0 || attributes.Defense < 0)
            throw new ArgumentOutOfRangeException(nameof(attributes));
        Base = attributes;
        gear = equipment;
        Health = state?.Health ?? Base.MaxHealth;
        if (state == null) return;
        if (Health < 0 || Health > Base.MaxHealth || state.Buffs == null || state.Cooldowns == null)
            throw new InvalidDataException("Invalid combat state.");
        foreach (var buff in state.Buffs)
        {
            if (!Valid(buff) || BuffTime(buff.Id) > 0) throw new InvalidDataException("Invalid buff.");
            buffs.Add(buff);
        }
        foreach (var (id, seconds) in state.Cooldowns)
        {
            if (string.IsNullOrWhiteSpace(id) || !float.IsFinite(seconds) || seconds <= 0)
                throw new InvalidDataException("Invalid cooldown.");
            cooldowns.Add(id, seconds);
        }
    }

    public CombatState Capture() => new(Health, buffs.ToArray(), new(cooldowns));
    public float Cooldown(string id) => cooldowns.GetValueOrDefault(id);
    public float BuffTime(string id)
    {
        foreach (var buff in buffs) if (buff.Id == id) return buff.Duration;
        return 0;
    }

    internal static bool Valid(Buff? buff) => buff != null && !string.IsNullOrWhiteSpace(buff.Id)
        && float.IsFinite(buff.Duration) && buff.Duration > 0;

    /// <summary>Applying the same effect again replaces its magnitude and refreshes its timer.</summary>
    public void Apply(Buff buff)
    {
        if (!Valid(buff)) throw new ArgumentException("Invalid buff.", nameof(buff));
        int index = buffs.FindIndex(b => b.Id == buff.Id);
        if (index < 0) buffs.Add(buff);
        else buffs[index] = buff;
    }

    public void Tick(float dt)
    {
        if (!float.IsFinite(dt) || dt < 0) throw new ArgumentOutOfRangeException(nameof(dt));
        for (int i = buffs.Count - 1; i >= 0; i--)
        {
            var buff = buffs[i];
            if (buff.Duration <= dt) buffs.RemoveAt(i);
            else buffs[i] = buff with { Duration = buff.Duration - dt };
        }
        ticking.Clear();
        ticking.AddRange(cooldowns.Keys);
        foreach (var key in ticking)
        {
            if (cooldowns[key] <= dt) cooldowns.Remove(key);
            else cooldowns[key] -= dt;
        }
    }

    public int Heal(int points)
    {
        if (points < 0) throw new ArgumentOutOfRangeException(nameof(points));
        int healed = Alive ? Math.Min(Base.MaxHealth - Health, points) : 0;
        Health += healed;
        return healed;
    }

    public int TakeDamage(int rawDamage)
    {
        if (rawDamage < 0) throw new ArgumentOutOfRangeException(nameof(rawDamage));
        int damage = Math.Clamp(rawDamage - Defense, 0, Health);
        Health -= damage;
        return damage;
    }

    public bool TryCast(Skill skill, Combatant target, out int damage)
    {
        if (string.IsNullOrWhiteSpace(skill.Id) || !float.IsFinite(skill.Cooldown) || skill.Cooldown < 0 ||
            skill.Power < 0 || (skill.SelfBuff != null && !Valid(skill.SelfBuff)) ||
            (skill.TargetBuff != null && !Valid(skill.TargetBuff))) throw new ArgumentException("Invalid skill.", nameof(skill));
        damage = 0;
        if (!Alive || !target.Alive || Cooldown(skill.Id) > 0) return false;
        damage = target.TakeDamage((int)Math.Min(int.MaxValue, (long)Attack + skill.Power));
        if (skill.Cooldown > 0) cooldowns[skill.Id] = skill.Cooldown;
        if (skill.SelfBuff != null) Apply(skill.SelfBuff);
        if (skill.TargetBuff != null && target.Alive) target.Apply(skill.TargetBuff);
        return true;
    }
}
