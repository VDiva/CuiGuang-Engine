namespace CuiGuang.Gameplay;

public enum QuestStage { Offered, Active, Ready, Rewarded }
public sealed record Objective(string Event, int Required);
public sealed record QuestState(string Id, QuestStage Stage, Dictionary<string, int> Progress);

/// <summary>Each objective listens for its own event key. All conditions must be met before hand-in.</summary>
public sealed class Quest
{
    readonly Dictionary<string, int> goals;
    readonly ItemStack[] rewards;
    readonly Dictionary<string, int> progress = [];
    public string Id { get; }
    public QuestStage Stage { get; private set; }
    public int Progress(string key) => progress.GetValueOrDefault(key);
    public QuestState Capture() => new(Id, Stage, new(progress));

    public Quest(string id, IEnumerable<Objective> conditions, IEnumerable<ItemStack> rewards, QuestState? state = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id;
        goals = conditions.ToDictionary(o => o.Event, o => o.Required);
        this.rewards = rewards.ToArray();
        if (goals.Count == 0 || goals.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value <= 0)
            || this.rewards.Any(r => string.IsNullOrWhiteSpace(r.Id) || r.Count <= 0))
            throw new ArgumentException("Invalid objective or reward.");
        if (state == null) return;
        if (state.Id != id || state.Progress == null || !Enum.IsDefined(state.Stage))
            throw new InvalidDataException("Invalid quest state.");
        foreach (var (key, count) in state.Progress)
        {
            if (count <= 0 || count > goals.GetValueOrDefault(key)) throw new InvalidDataException("Invalid quest count.");
            progress.Add(key, count);
        }
        if ((state.Stage == QuestStage.Offered && progress.Count != 0) ||
            ((state.Stage is QuestStage.Ready or QuestStage.Rewarded) != Complete))
            throw new InvalidDataException("Quest stage and progress disagree.");
        Stage = state.Stage;
    }

    bool Complete => goals.All(g => Progress(g.Key) >= g.Value);

    public bool Accept()
    {
        if (Stage != QuestStage.Offered) return false;
        Stage = QuestStage.Active;
        return true;
    }

    public bool Report(string key, int amount = 1)
    {
        if (Stage != QuestStage.Active || amount <= 0 || !goals.TryGetValue(key, out int goal)) return false;
        int current = Progress(key);
        if (current == goal) return false;
        progress[key] = current + Math.Min(goal - current, amount);
        if (Complete) Stage = QuestStage.Ready;
        return true;
    }

    public bool TryClaim(Inventory bag)
    {
        if (Stage != QuestStage.Ready || !bag.TryAddAll(rewards)) return false;
        Stage = QuestStage.Rewarded;
        return true;
    }
}

public sealed record DialogueChoice(string TextKey, string? Next = null, Func<bool>? Condition = null, Action? Action = null);
public sealed record DialogueLine(string Id, string TextKey, params DialogueChoice[] Choices);

public sealed class Dialogue
{
    readonly Dictionary<string, DialogueLine> lines;
    public DialogueLine? Current { get; private set; }
    public IEnumerable<DialogueChoice> Choices => Current?.Choices.Where(c => c.Condition?.Invoke() != false)
        ?? Enumerable.Empty<DialogueChoice>();

    public Dialogue(IEnumerable<DialogueLine> lines)
    {
        this.lines = lines.ToDictionary(line => line.Id);
        foreach (var line in this.lines.Values)
            foreach (var option in line.Choices)
                if (option.Next != null && !this.lines.ContainsKey(option.Next))
                    throw new ArgumentException($"Unknown dialogue destination '{option.Next}'.", nameof(lines));
    }

    public void Start(string id) => Current = lines[id];
    public void Close() => Current = null;

    public bool Choose(string textKey)
    {
        var option = Choices.FirstOrDefault(c => c.TextKey == textKey);
        if (option == null) return false;
        option.Action?.Invoke();
        Current = option.Next == null ? null : lines[option.Next];
        return true;
    }
}
