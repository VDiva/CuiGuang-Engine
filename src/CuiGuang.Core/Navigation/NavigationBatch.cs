namespace CuiGuang.Core;

public partial class Scene
{
    // Public object/component lists can be edited without a notification. Only
    // share lookups across uninterrupted runs of agents and inert components.
    // ObstacleIndex tracks transforms which can change inside a run.
    sealed class NavigationBatch
    {
        readonly Dictionary<string, GameObject?> targets = new(StringComparer.Ordinal);
        string? lastName;
        GameObject? lastTarget;
        readonly NavAgentComponent.ObstacleIndex colliders = new();
        bool collected, indexedNames;

        public GameObject? Target(PlaySession game, string name)
        {
            if (name == null) return game.Find(name!);
            if (name == lastName) return lastTarget;
            if (!targets.TryGetValue(name, out var target) && !indexedNames)
            {
                if (targets.Count >= 3 && game.Scene.Objects.Count >= 32)
                {
                    // Many independent destinations would otherwise scan the
                    // scene once per agent. Find returns the first exact name.
                    foreach (var obj in game.Scene.Objects)
                        if (obj.Name is { } key) targets.TryAdd(key, obj);
                    indexedNames = true;
                    targets.TryGetValue(name, out target);
                }
                else targets.Add(name, target = game.Find(name));
            }
            lastName = name;
            return lastTarget = target;
        }

        public NavAgentComponent.ObstacleIndex Colliders(Scene scene, bool share)
        {
            if (share && collected) return colliders;
            colliders.Build(scene, share);
            collected = share;
            return colliders;
        }

        public void NoObstacles()
        {
            if (collected) return;
            colliders.Clear();
            collected = true;
        }

        public void Moved(GameObject owner)
        {
            if (collected && colliders.Count != 0) colliders.Moved(owner);
        }

        public void Clear()
        {
            targets.Clear();
            indexedNames = false;
            lastName = null;
            lastTarget = null;
            colliders.Clear();
            collected = false;
        }
    }

    NavigationBatch? navigation;
    bool shareNavigation;
    internal GameObject? AgentTarget(PlaySession game, string name) =>
        shareNavigation ? (navigation ??= new()).Target(game, name) : game.Find(name);
    internal NavAgentComponent.ObstacleIndex NavigationCandidates() =>
        (navigation ??= new()).Colliders(this, shareNavigation);
    // A complete crowd scan containing only empty objects or single
    // non-collider components also proves the current obstacle batch empty.
    internal void NoCrowdObstacles()
    {
        if (shareNavigation) navigation?.NoObstacles();
    }
    internal void NavigationMoved(GameObject owner) => navigation?.Moved(owner);
    internal NavAgentComponent.GridSearch? NavigationSearch;

    /// <summary>Soft limit on expanded grid nodes per Update for periodic
    /// refreshes and retries. Zero disables deferral. A running search finishes
    /// normally and urgent requests always run synchronously.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int NavigationRefreshBudget { get; set; } = 20480;

    /// <summary>Opt in when spawning crowds that can wait for an initial
    /// detour. Straight routes still start immediately.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool BudgetInitialNavigation { get; set; }
    long expandedThisStep;
    int priorOldest, oldest;

    void BeginNavigationStep()
    {
        expandedThisStep = 0;
        priorOldest = oldest;
        oldest = 0;
    }

    // Age is held on the agent, never a queued reference to a deleted object.
    // Serve the oldest pending wave before newly due agents, even if scene
    // order changes. A vanished wave can delay work by at most one more step.
    internal bool DeferRefresh(int age)
    {
        // Behavior trees move agents too. They can share the budget even
        // though logic callbacks must never share cached obstacle data.
        if (!updatingCrowd || iterationDepth != 1 || NavigationRefreshBudget <= 0 ||
            (age >= priorOldest && expandedThisStep < NavigationRefreshBudget)) return false;
        oldest = Math.Max(oldest, age + 1);
        return true;
    }

    internal void CountSearch(int expanded)
    {
        if (updatingCrowd && iterationDepth == 1) expandedThisStep += expanded;
    }

    void EndNavigationBatch()
    {
        // Non-shared queries can also leave references in the scratch index.
        shareNavigation = false;
        navigation?.Clear();
    }
}
