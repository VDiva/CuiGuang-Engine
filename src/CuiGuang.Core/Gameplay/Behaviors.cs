using System.Numerics;

namespace CuiGuang.Gameplay;

public enum NodeResult { Failure, Running, Success }
public delegate NodeResult BehaviorNode<in T>(T context);

/// <summary>Reactive tree. Higher priority conditions are re-evaluated on every tick.</summary>
public static class BehaviorTree<T>
{
    public static BehaviorNode<T> Condition(Func<T, bool> test) =>
        context => test(context) ? NodeResult.Success : NodeResult.Failure;

    public static BehaviorNode<T> Selector(params BehaviorNode<T>[] children) => context =>
    {
        foreach (var node in children)
        {
            var result = node(context);
            if (result != NodeResult.Failure) return result;
        }
        return NodeResult.Failure;
    };

    public static BehaviorNode<T> Sequence(params BehaviorNode<T>[] children) => context =>
    {
        foreach (var node in children)
        {
            var result = node(context);
            if (result != NodeResult.Success) return result;
        }
        return NodeResult.Success;
    };
}

public enum GuardMode { Patrol, Chase, Attack }

/// <summary>XZ-plane guard for unobstructed arenas. The caller handles weapons and collision.</summary>
public sealed class GuardBrain
{
    readonly Vector3[] route;
    readonly float sight, reach, speed;
    readonly BehaviorNode<GuardBrain> tree;
    Vector3 position;
    Vector3? target;
    float step;

    public GuardMode Mode { get; private set; }
    public int Waypoint { get; private set; }

    public GuardBrain(IEnumerable<Vector3> route, float speed, float sight, float reach, int waypoint = 0)
    {
        this.route = route.ToArray();
        if ((uint)waypoint >= this.route.Length || this.route.Any(p => !float.IsFinite(p.LengthSquared())))
            throw new ArgumentException("A finite patrol route and a valid waypoint are required.", nameof(route));
        if (!float.IsFinite(speed) || speed <= 0 || !float.IsFinite(sight) || !float.IsFinite(reach) || reach < 0 || sight < reach)
            throw new ArgumentException("Invalid guard speed or detection ranges.");
        (this.speed, this.sight, this.reach, Waypoint) = (speed, sight, reach, waypoint);
        tree = BehaviorTree<GuardBrain>.Selector(
            BehaviorTree<GuardBrain>.Sequence(
                BehaviorTree<GuardBrain>.Condition(b => b.Near(b.reach)),
                b => { b.Mode = GuardMode.Attack; return NodeResult.Success; }),
            BehaviorTree<GuardBrain>.Sequence(
                BehaviorTree<GuardBrain>.Condition(b => b.Near(b.sight)),
                b => { b.Mode = GuardMode.Chase; b.Move(b.target!.Value, b.reach); return NodeResult.Running; }),
            b =>
            {
                b.Mode = GuardMode.Patrol;
                if (b.Move(b.route[b.Waypoint], 0)) b.Waypoint = (b.Waypoint + 1) % b.route.Length;
                return NodeResult.Running;
            });
    }

    // The final chase step can land a fraction outside reach after the vector is normalized.
    bool Near(float range) => target is { } p && Vector3.Distance(position, p) <= range + .0002f;
    bool Move(Vector3 point, float stop)
    {
        var delta = point - position;
        delta.Y = 0;
        float distance = delta.Length();
        if (distance <= stop + .0001f) return true;
        position += delta * (Math.Min(step, distance - stop) / distance);
        return distance <= step + stop;
    }

    public Vector3 Tick(Vector3 current, Vector3? focus, float dt)
    {
        if (!float.IsFinite(dt) || dt < 0) throw new ArgumentOutOfRangeException(nameof(dt));
        position = current;
        target = focus is { } p ? new(p.X, current.Y, p.Z) : null;
        step = dt * speed;
        tree(this);
        return position;
    }
}
