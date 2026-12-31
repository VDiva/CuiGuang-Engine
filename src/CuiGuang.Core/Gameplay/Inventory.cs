namespace CuiGuang.Gameplay;

public sealed record ItemDefinition(string Id, int StackLimit = 1, string? EquipmentSlot = null,
    int Attack = 0, int Defense = 0, int Heal = 0, Buff? Effect = null);
public sealed record ItemStack(string Id, int Count = 1);
public sealed record InventoryState(ItemStack[] Stacks, Dictionary<string, string> Equipment);

/// <summary>Capacity is measured in stacks. Equipped items are held outside the bag.</summary>
public sealed class Inventory
{
    readonly Dictionary<string, ItemDefinition> catalog;
    readonly List<ItemStack> stacks = [];
    readonly Dictionary<string, string> equipment = [];
    public int Capacity { get; }
    public int UsedSlots => stacks.Count;
    public int AttackBonus => Bonus(item => item.Attack);
    public int DefenseBonus => Bonus(item => item.Defense);
    public string? Equipped(string slot) => equipment.GetValueOrDefault(slot);
    public int Count(string id) => stacks.Where(s => s.Id == id).Sum(s => s.Count);
    public InventoryState Capture() => new(stacks.ToArray(), new(equipment));

    int Bonus(Func<ItemDefinition, int> selector) =>
        (int)Math.Clamp(equipment.Values.Sum(id => (long)selector(catalog[id])), int.MinValue, int.MaxValue);

    public Inventory(int capacity, IEnumerable<ItemDefinition> items, InventoryState? state = null)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        Capacity = capacity;
        catalog = items.ToDictionary(i => i.Id);
        foreach (var item in catalog.Values)
        {
            if (string.IsNullOrWhiteSpace(item.Id) || item.StackLimit <= 0 ||
                (long)item.StackLimit * capacity > int.MaxValue || item.Heal < 0 ||
                (item.EquipmentSlot != null && (string.IsNullOrWhiteSpace(item.EquipmentSlot) ||
                    item.StackLimit != 1 || item.Heal > 0 || item.Effect != null)) ||
                (item.Effect != null && !Combatant.Valid(item.Effect)))
                throw new ArgumentException("Invalid item definition.", nameof(items));
        }
        if (state == null) return;
        if (state.Stacks == null || state.Stacks.Length > capacity || state.Equipment == null)
            throw new InvalidDataException("Invalid bag.");
        foreach (var stack in state.Stacks)
        {
            if (stack?.Id == null || !catalog.TryGetValue(stack.Id, out var item) || stack.Count <= 0 || stack.Count > item.StackLimit)
                throw new InvalidDataException("Invalid item stack.");
            stacks.Add(stack);
        }
        foreach (var (slot, id) in state.Equipment)
        {
            if (id == null || !catalog.TryGetValue(id, out var item) || item.EquipmentSlot != slot)
                throw new InvalidDataException("Invalid equipment.");
            equipment.Add(slot, id);
        }
    }

    public bool TryAdd(string id, int count = 1) => AddTo(stacks, id, count);

    /// <summary>For rewards and trades. Commit only when every stack fits.</summary>
    public bool TryAddAll(IEnumerable<ItemStack> items)
    {
        var next = new List<ItemStack>(stacks);
        foreach (var item in items) if (!AddTo(next, item.Id, item.Count)) return false;
        stacks.Clear();
        stacks.AddRange(next);
        return true;
    }

    bool AddTo(List<ItemStack> bag, string id, int count)
    {
        if (count <= 0 || !catalog.TryGetValue(id, out var item)) return false;
        int space = (Capacity - bag.Count) * item.StackLimit;
        foreach (var stack in bag) if (stack.Id == id) space += item.StackLimit - stack.Count;
        if (count > space) return false;
        for (int i = 0; i < bag.Count && count > 0; i++)
        {
            var stack = bag[i];
            if (stack.Id != id) continue;
            int amount = Math.Min(count, item.StackLimit - stack.Count);
            bag[i] = stack with { Count = stack.Count + amount };
            count -= amount;
        }
        while (count > 0)
        {
            int amount = Math.Min(count, item.StackLimit);
            bag.Add(new(id, amount));
            count -= amount;
        }
        return true;
    }

    public bool TryRemove(string id, int count = 1)
    {
        if (count <= 0 || count > Count(id)) return false;
        for (int i = stacks.Count - 1; i >= 0 && count > 0; i--)
        {
            var stack = stacks[i];
            if (stack.Id != id) continue;
            if (stack.Count <= count) stacks.RemoveAt(i);
            else stacks[i] = stack with { Count = stack.Count - count };
            count -= Math.Min(count, stack.Count);
        }
        return true;
    }

    public bool TryEquip(string id)
    {
        if (!catalog.TryGetValue(id, out var item) || item.EquipmentSlot is not { } slot) return false;
        int index = stacks.FindIndex(s => s.Id == id);
        if (index < 0) return false;
        // Equipment never stacks. Reuse the incoming item's slot for the old item, even in a full bag.
        if (equipment.TryGetValue(slot, out var old)) stacks[index] = new(old);
        else stacks.RemoveAt(index);
        equipment[slot] = id;
        return true;
    }

    public bool TryUnequip(string slot)
    {
        if (!equipment.TryGetValue(slot, out var id) || !TryAdd(id)) return false;
        return equipment.Remove(slot);
    }

    public bool TryUse(string id, Combatant target)
    {
        if (!target.Alive || !catalog.TryGetValue(id, out var item) || Count(id) == 0) return false;
        if (target.Heal(item.Heal) == 0 && item.Effect == null) return false;
        if (item.Effect != null) target.Apply(item.Effect);
        return TryRemove(id);
    }
}
