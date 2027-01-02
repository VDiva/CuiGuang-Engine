using System.Numerics;
using System.Runtime.CompilerServices;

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
    // A compact crowd probes several neighboring cells per agent. Keep
    // those heads in a small rectangle and use the sparse map for wide
    // scenes or members moving outside the rectangle within this step.
    Member?[] heads = [];
    int left, back, width, depth;
    // Single movers are common. Chain pending entries by slot to avoid a
    // reference-list append and clear on every query. -1 ends the chain.
    const int Clean = -2;
    int moved = -1;
    readonly List<int> candidates = [];
    readonly List<Vector3> neighbors = [];
    int count, version, sceneCount;
    long hierarchy;
    bool indexed;
    int builds;
    public bool Ready { get; private set; }

    internal sealed class Member(int index, CrowdGrid grid)
    {
        public readonly int Index = index;
        public GameObject Owner = null!;
        public (int X, int Z) Cell;
        public Vector3 Position;
        public Member? Next, Previous;
        public int NextMoved = Clean;

        public void Moved()
        {
            if (NextMoved != Clean) return;
            NextMoved = grid.moved;
            grid.moved = Index;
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
            member.NextMoved = Clean;
        }
        moved = -1;
        cells.Clear();
        if (width != 0) Array.Clear(heads, 0, width * depth);
        width = depth = 0;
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
        bool mayHaveColliders = false;
        foreach (var obj in scene.Objects)
        {
            var components = obj.Components;
            if (components.Count == 1)
            {
                var component = components[0];
                mayHaveColliders |= component is ColliderComponent;
                if (component is not NavAgentComponent { Enabled: true }) continue;
            }
            else
            {
                mayHaveColliders |= components.Count != 0;
                if (obj.Get<NavAgentComponent>() == null) continue;
            }
            if (!obj.ActiveInHierarchy) continue;
            if (slots.Count == count) slots.Add(new Member(count, this));
            slots[count++].Owner = obj;
        }
        if (!mayHaveColliders) scene.NoCrowdObstacles();
        Ready = true;
        builds++;
        indexed = count >= GridThreshold;
        if (!indexed) return;
        int minX = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxZ = int.MinValue;
        for (int i = 0; i < count; i++)
        {
            var member = slots[i];
            var obj = member.Owner;
            if (obj.CrowdMember != null || !TryCell(member.Position = obj.WorldPosition, out var cell))
            {
                // Duplicate objects and non-finite transforms keep the linear path.
                indexed = false;
                return;
            }
            obj.CrowdMember = member;
            member.Cell = cell;
            minX = Math.Min(minX, cell.X);
            minZ = Math.Min(minZ, cell.Z);
            maxX = Math.Max(maxX, cell.X);
            maxZ = Math.Max(maxZ, cell.Z);
        }
        // Leave one cell on each side for ordinary movement. Bound both
        // clearing work and retained memory (at most 512 KiB on x64).
        long area = (long)(maxX - minX + 3) * (maxZ - minZ + 3);
        if (area <= 65536 && area <= 12L * count)
        {
            left = minX - 1;
            back = minZ - 1;
            width = maxX - minX + 3;
            depth = maxZ - minZ + 3;
            if (heads.Length < area) heads = new Member?[System.Numerics.BitOperations.RoundUpToPowerOf2((uint)area)];
            // Bounds were determined from these exact cells.
            for (int i = 0; i < count; i++)
            {
                var member = slots[i];
                ref var head = ref heads[(member.Cell.Z - back) * width + member.Cell.X - left];
                if (head != null) head.Previous = member;
                member.Next = head;
                head = member;
            }
            return;
        }
        for (int i = 0; i < count; i++)
        {
            var member = slots[i];
            Insert(member, member.Cell);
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

    Member? Head(int x, int z) =>
        (uint)(x - left) < width && (uint)(z - back) < depth
            ? heads[(z - back) * width + x - left] : cells.GetValueOrDefault((x, z));

    void SetHead((int X, int Z) cell, Member? head)
    {
        int x = cell.X - left, z = cell.Z - back;
        if ((uint)x < width && (uint)z < depth) heads[z * width + x] = head;
        else if (head != null) cells[cell] = head;
        else cells.Remove(cell);
    }

    void Insert(Member member, (int X, int Z) cell)
    {
        member.Cell = cell;
        member.Previous = null;
        member.Next = Head(cell.X, cell.Z);
        if (member.Next != null) member.Next.Previous = member;
        SetHead(cell, member);
    }

    void Refresh()
    {
        while (moved >= 0)
        {
            var member = slots[moved];
            moved = member.NextMoved;
            member.NextMoved = Clean;
            // Update even on motion inside one cell. Earlier agents and
            // moving parents must be visible to later queries in this tick.
            member.Position = member.Owner.WorldPosition;
            if (!TryCell(member.Position, out var cell)) { indexed = false; break; }
            if (member.Cell == cell) continue;
            if (member.Previous != null) member.Previous.Next = member.Next;
            else SetHead(member.Cell, member.Next);
            if (member.Next != null) member.Next.Previous = member.Previous;
            Insert(member, cell);
        }
        moved = -1;
    }

    // A newly spawned group makes hundreds of calls before the runtime
    // normally upgrades this loop. Compile it once at full optimization.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
        if (indexed && moved >= 0) Refresh();
        // Keep one snapshot for all waypoints consumed by AdvanceTo. Bound the
        // search by this agent's actual step budget, not an assumed crowd speed.
        double reach = 2.0 * Math.Max(0, radius) + travel;
        var origin = owner.WorldPosition;
        if (indexed && reach <= 8 && TryCell(origin, out _))
        {
            int x0 = (int)Math.Floor((double)origin.X - reach), x1 = (int)Math.Floor((double)origin.X + reach);
            int z0 = (int)Math.Floor((double)origin.Z - reach), z1 = (int)Math.Floor((double)origin.Z + reach);
            candidates.Clear();
            // Most compact groups never touch the sparse map. Resolve a
            // complete rectangular query once instead of checking each cell.
            bool dense = x0 >= left && x1 < left + width && z0 >= back && z1 < back + depth;
            for (int z = z0; z <= z1; z++)
            {
                int row = dense ? (z - back) * width - left : 0;
                for (int x = x0; x <= x1; x++)
                    for (var member = dense ? heads[row + x] : Head(x, z); member != null; member = member.Next)
                        if (member.Owner != owner) candidates.Add(member.Index);
            }

            // Match the original floating-point accumulation order. In a dense
            // cell it is cheaper to just traverse the original ordered members.
            if (candidates.Count < count / 2)
            {
                if (candidates.Count == 0) return neighbors;
                if (candidates.Count == 1)
                {
                    neighbors.Add(slots[candidates[0]].Position);
                    return neighbors;
                }
                if (candidates.Count == 2)
                {
                    int a = candidates[0], b = candidates[1];
                    neighbors.Add(slots[Math.Min(a, b)].Position);
                    neighbors.Add(slots[Math.Max(a, b)].Position);
                    return neighbors;
                }
                candidates.Sort();
                foreach (int index in candidates) neighbors.Add(slots[index].Position);
                return neighbors;
            }
        }
        for (int i = 0; i < count; i++)
            if (slots[i].Owner != owner) neighbors.Add(slots[i].Owner.WorldPosition);
        return neighbors.Count == 0 ? null : neighbors;
    }
}
