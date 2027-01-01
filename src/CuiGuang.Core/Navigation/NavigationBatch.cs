namespace CuiGuang.Core;

public partial class Scene
{
    // Public object/component lists can be edited without a notification. Only
    // share lookups across uninterrupted runs of agents and inert components.
    // Positions, bounds, activity and body flags are always read live.
    sealed class NavigationBatch
    {
        readonly Dictionary<string, GameObject?> targets = new(StringComparer.Ordinal);
        readonly List<GameObject> colliders = [];
        bool collected;

        public GameObject? Target(PlaySession game, string name)
        {
            if (name == null) return game.Find(name!);
            if (!targets.TryGetValue(name, out var target))
                targets.Add(name, target = game.Find(name));
            return target;
        }

        public List<GameObject> Colliders(Scene scene)
        {
            if (collected) return colliders;
            foreach (var obj in scene.Objects)
                if (obj.Get<ColliderComponent>() != null) colliders.Add(obj);
            collected = true;
            return colliders;
        }

        public void Clear()
        {
            targets.Clear();
            colliders.Clear();
            collected = false;
        }
    }

    NavigationBatch? navigation;
    bool shareNavigation;
    internal GameObject? AgentTarget(PlaySession game, string name) =>
        shareNavigation ? (navigation ??= new()).Target(game, name) : game.Find(name);
    internal List<GameObject> NavigationCandidates() =>
        shareNavigation ? (navigation ??= new()).Colliders(this) : Objects;
    internal NavAgentComponent.GridSearch? NavigationSearch;

    void EndNavigationBatch()
    {
        if (!shareNavigation) return;
        shareNavigation = false;
        navigation?.Clear();
    }
}
