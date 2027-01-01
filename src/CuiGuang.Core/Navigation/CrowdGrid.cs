using System.Numerics;

namespace CuiGuang.Core;

public partial class Scene
{
    CrowdGrid? crowd;

    internal List<Vector3>? CrowdNeighbors(GameObject owner, float radius, float travel)
    {
        crowd ??= new CrowdGrid();
        return crowd.Query(this, owner, radius, travel, updatingCrowd && iterationDepth == 1);
    }

    bool updatingCrowd;

    internal void InvalidateCrowd() => crowd?.Clear();
}

// The live index is scoped to one Scene.Update. Each agent sees the positions
// written by previous agents, including children moved by a parent transform.
internal sealed class CrowdGrid
{
    const int GridThreshold = 32;
    readonly List<Member> slots = [];
    readonly Dictionary<(int X, int Z), Member> cells = [];
    readonly List<Member> moved = [];
    readonly List<int> candidates = [];
    readonly List<Vector3> neighbors = [];
    int count, version, sceneCount;
    long hierarchy;
    bool indexed;
    int builds;
    public bool Ready { get; private set; }

    internal sealed class Member(int index, List<Member> changes)
    {
        public readonly int Index = index;
        public GameObject Owner = null!;
        public (int X, int Z) Cell;
        public Member? Next, Previous;
        public bool Dirty;

        public void Moved()
        {
            if (Dirty) return;
            Dirty = true;
            changes.Add(this);
        }
    }

    public void Clear()
    {
        for (int i = 0; i < count; i++)
        {
            var member = slots[i];
            if (member.Owner.CrowdMember == member) member.Owner.CrowdMember = null;
            member.Owner = null!;
            member.Next = member.Previous = null;
            member.Dirty = false;
        }
        moved.Clear();
        cells.Clear();
        count = 0;
        Ready = false;
    }

    public void EndUpdate()
    {
        Clear();
        builds = 0;
    }

    void Build(Scene scene)
    {
        Clear();
        version = scene.StructureVersion;
        sceneCount = scene.Objects.Count;
        hierarchy = GameObject.HierarchyStateVersion;
        foreach (var obj in scene.Objects)
        {
            if (!obj.ActiveInHierarchy || obj.Get<NavAgentComponent>() == null) continue;
            if (slots.Count == count) slots.Add(new Member(count, moved));
            slots[count++].Owner = obj;
        }
        Ready = true;
        builds++;
        indexed = count >= GridThreshold;
        if (!indexed) return;
        for (int i = 0; i < count; i++)
        {
            var member = slots[i];
            var obj = member.Owner;
            if (obj.CrowdMember != null || !TryCell(obj.WorldPosition, out var cell))
            {
                // Duplicate objects and non-finite transforms keep the linear path.
                indexed = false;
                break;
            }
            obj.CrowdMember = member;
            Insert(member, cell);
        }
    }

    static bool TryCell(Vector3 p, out (int X, int Z) cell)
    {
        // At very large coordinates float spacing approaches the cell width.
        if (!(MathF.Abs(p.X) < 8_000_000 && MathF.Abs(p.Z) < 8_000_000))
        {
            cell = default;
            return false;
        }
        cell = ((int)MathF.Floor(p.X), (int)MathF.Floor(p.Z));
        return true;
    }

    void Insert(Member member, (int X, int Z) cell)
    {
        member.Cell = cell;
        member.Previous = null;
        member.Next = cells.GetValueOrDefault(cell);
        if (member.Next != null) member.Next.Previous = member;
        cells[cell] = member;
    }

    void Refresh()
    {
        foreach (var member in moved)
        {
            member.Dirty = false;
            if (!TryCell(member.Owner.WorldPosition, out var cell)) { indexed = false; break; }
            if (member.Cell == cell) continue;
            if (member.Previous != null) member.Previous.Next = member.Next;
            else if (member.Next != null) cells[member.Cell] = member.Next;
            else cells.Remove(member.Cell);
            if (member.Next != null) member.Next.Previous = member.Previous;
            Insert(member, cell);
        }
        moved.Clear();
    }

    public List<Vector3>? Query(Scene scene, GameObject owner, float radius, float travel, bool cache)
    {
        neighbors.Clear();
        if (Ready && (version != scene.StructureVersion || sceneCount != scene.Objects.Count ||
            hierarchy != GameObject.HierarchyStateVersion)) Clear();
        // Rebuilding a hash table for every agent would cost more than a full
        // scan if callbacks change membership between successive queries.
        if (!cache || (!Ready && builds >= 3))
        {
            Clear();
            foreach (var other in scene.Objects)
                if (other != owner && other.ActiveInHierarchy && other.Get<NavAgentComponent>() != null)
                    neighbors.Add(other.WorldPosition);
            return neighbors.Count == 0 ? null : neighbors;
        }

        if (!Ready) Build(scene);
        if (indexed && moved.Count != 0) Refresh();
        // Keep one snapshot for all waypoints consumed by AdvanceTo. Bound the
        // search by this agent's actual step budget, not an assumed crowd speed.
        double reach = 2.0 * Math.Max(0, radius) + travel;
        var origin = owner.WorldPosition;
        if (indexed && reach <= 8 && TryCell(origin, out _))
        {
            int x0 = (int)Math.Floor((double)origin.X - reach), x1 = (int)Math.Floor((double)origin.X + reach);
            int z0 = (int)Math.Floor((double)origin.Z - reach), z1 = (int)Math.Floor((double)origin.Z + reach);
            candidates.Clear();
            for (int x = x0; x <= x1; x++)
            for (int z = z0; z <= z1; z++)
                for (var member = cells.GetValueOrDefault((x, z)); member != null; member = member.Next)
                    if (member.Owner != owner) candidates.Add(member.Index);

            // Match the original floating-point accumulation order. In a dense
            // cell it is cheaper to just traverse the original ordered members.
            if (candidates.Count < count / 2)
            {
                candidates.Sort();
                foreach (int index in candidates) neighbors.Add(slots[index].Owner.WorldPosition);
                return neighbors;
            }
        }
        for (int i = 0; i < count; i++)
            if (slots[i].Owner != owner) neighbors.Add(slots[i].Owner.WorldPosition);
        return neighbors.Count == 0 ? null : neighbors;
    }
}
