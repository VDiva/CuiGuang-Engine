using System.Text.Json;
using System.Text.Json.Serialization;

namespace CuiGuang.Editor;

enum Pane { Scene, Game, Hierarchy, Inspector, Project, Console }
enum DropSide { Tabs, Left, Top, Right, Bottom, Outside }

// A layout is a binary tree. Each leaf is a stack of tabs. It holds only IDs
// and sizes, never WPF controls or project/scene data.
sealed class DockNode
{
    public List<Pane> Tabs { get; set; } = [];
    public Pane Active { get; set; }
    public bool Vertical { get; set; }
    public double Ratio { get; set; } = .5;
    public DockNode? A { get; set; }
    public DockNode? B { get; set; }

    public static DockNode Group(params Pane[] tabs) => new() { Tabs = [.. tabs], Active = tabs[0] };
    public static DockNode Split(bool vertical, double ratio, DockNode a, DockNode b) =>
        new() { Vertical = vertical, Ratio = ratio, A = a, B = b };

    public IEnumerable<DockNode> Leaves() =>
        A == null ? [this] : A.Leaves().Concat(B!.Leaves());
}

sealed record FloatingPane(Pane Id, double X, double Y, double Width, double Height);

sealed class DockLayout
{
    public DockNode Root { get; set; } = DockNode.Group(Pane.Scene);
    public List<FloatingPane> Windows { get; set; } = [];

    public static DockLayout Default(double width = 1580, double height = 960)
    {
        double inspector = Math.Clamp(width * .245, 312, 420);
        double available = height - 110;
        double browser = Math.Clamp(available * .27, 183, 250);
        var left = DockNode.Split(true, 1 - browser / available,
            DockNode.Group(Pane.Scene, Pane.Game), DockNode.Group(Pane.Project, Pane.Console));
        var right = DockNode.Split(true, .39, DockNode.Group(Pane.Hierarchy), DockNode.Group(Pane.Inspector));
        return new() { Root = DockNode.Split(false, 1 - inspector / width, left, right) };
    }

    // A workspace is saved even if the user never touched the splitters. Match
    // the previous factory layout to one device-independent pixel, including tab order.
    public bool IsPreviousDefault(double width, double height)
    {
        double inspector = Math.Clamp(width * .19, 270, 330);
        double side = Math.Clamp(width * .159, 195, 288);
        double project = Math.Clamp((height - 108) * .245, 182, 245);
        return Windows.Count == 0 && Root is { Vertical: false,
                A: { Vertical: true, A: { Vertical: false, A.Tabs: [Pane.Hierarchy],
                    B: { Tabs: [Pane.Scene, Pane.Game], Active: Pane.Scene } } top,
                    B: { Tabs: [Pane.Project, Pane.Console], Active: Pane.Project } } left,
                B.Tabs: [Pane.Inspector] }
            && Math.Abs((1 - Root.Ratio) * width - inspector) < 1
            && Math.Abs((1 - left.Ratio) * (height - 108) - project) < 1
            && Math.Abs(top.Ratio * (width - inspector) - side) < 1;
    }

    public DockNode? Find(Pane pane) => Root.Leaves().FirstOrDefault(n => n.Tabs.Contains(pane));

    // Keep remaining nodes stable so target leaves still identify the correct group
    // when removing a source collapses one of their ancestors.
    private DockNode? Remove(DockNode node, Pane pane)
    {
        if (node.A != null)
        {
            node.A = Remove(node.A, pane);
            node.B = Remove(node.B!, pane);
            return node.A == null ? node.B : node.B == null ? node.A : node;
        }
        int i = node.Tabs.IndexOf(pane);
        if (i >= 0)
        {
            node.Tabs.RemoveAt(i);
            if (node.Tabs.Count == 0) return null;
            if (node.Active == pane) node.Active = node.Tabs[Math.Min(i, node.Tabs.Count - 1)];
        }
        return node;
    }

    private static DockNode Replace(DockNode node, DockNode target, DockNode replacement)
    {
        if (node == target) return replacement;
        if (node.A != null)
        {
            node.A = Replace(node.A, target, replacement);
            node.B = Replace(node.B!, target, replacement);
        }
        return node;
    }

    public bool Move(Pane pane, DockNode? target, DropSide side, int index = -1, FloatingPane? floating = null)
    {
        var source = Find(pane);
        if (source == null && !Windows.Any(w => w.Id == pane)) return false;
        if (side == DropSide.Outside)
        {
            if (floating?.Id != pane || (source == Root && Root.Tabs.Count == 1)) return false;
        }
        else if (target != null)
        {
            if (!Root.Leaves().Contains(target)) return false;
            if (target == source && source.Tabs.Count == 1) return false;
        }
        else if (side == DropSide.Tabs || (source == Root && Root.Tabs.Count == 1)) return false;

        if (target == source && source != null && side == DropSide.Tabs)
        {
            int from = source.Tabs.IndexOf(pane);
            if (index < 0) { source.Active = pane; return true; }
            if (index > from) index--;
        }
        Windows.RemoveAll(w => w.Id == pane);
        Root = Remove(Root, pane)!;
        if (side == DropSide.Outside)
        {
            Windows.Add(floating!);
        }
        else if (side == DropSide.Tabs)
        {
            var tabs = target!.Tabs;
            tabs.Insert(index < 0 ? tabs.Count : Math.Min(index, tabs.Count), pane);
            target.Active = pane;
        }
        else
        {
            var dest = target ?? Root;
            bool before = side is DropSide.Top or DropSide.Left;
            bool column = side is DropSide.Top or DropSide.Bottom;
            var incoming = DockNode.Group(pane);
            double share = target == null ? .25 : .42;
            var split = DockNode.Split(column, before ? share : 1 - share, before ? incoming : dest, before ? dest : incoming);
            Root = Replace(Root, dest, split);
        }
        return true;
    }

    public void Redock(Pane pane)
    {
        if (!Windows.Any(w => w.Id == pane)) return;
        var companion = pane switch
        {
            Pane.Scene => Pane.Game, Pane.Game => Pane.Scene,
            Pane.Console => Pane.Project, Pane.Project => Pane.Console, _ => pane
        };
        var group = Find(companion);
        if (group == null && pane == Pane.Hierarchy && Find(Pane.Inspector) is { } inspector)
        {
            Move(pane, inspector, DropSide.Top);
            return;
        }
        if (group == null && pane == Pane.Inspector && Find(Pane.Hierarchy) is { } hierarchy)
        {
            Move(pane, hierarchy, DropSide.Bottom);
            return;
        }
        var side = pane switch
        {
            Pane.Hierarchy => DropSide.Left,
            Pane.Project or Pane.Console => DropSide.Bottom,
            _ => DropSide.Right
        };
        Move(pane, group, group == null ? side : DropSide.Tabs);
    }

    static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() }, MaxDepth = 18, WriteIndented = true
    };

    public string Encode() => JsonSerializer.Serialize(this, Options);

    public static DockLayout? Parse(string text)
    {
        try
        {
            var layout = JsonSerializer.Deserialize<DockLayout>(text, Options);
            if (layout?.Root == null || layout.Windows == null) return null;
            var seen = new HashSet<Pane>();
            bool Add(Pane id) => Enum.IsDefined(id) && seen.Add(id);
            bool Valid(DockNode n)
            {
                if (n.Tabs == null || !double.IsFinite(n.Ratio) || n.Ratio <= 0 || n.Ratio >= 1) return false;
                if (n.A == null && n.B == null) return n.Tabs.Contains(n.Active) && n.Tabs.All(Add);
                return n.Tabs.Count == 0 && n.A != null && n.B != null && Valid(n.A) && Valid(n.B);
            }
            if (!Valid(layout.Root)) return null;
            foreach (var win in layout.Windows)
                if (win == null || !Add(win.Id) || !double.IsFinite(win.X + win.Y + win.Width + win.Height)
                    || win.Width < 100 || win.Height < 80) return null;
            return seen.Count == Enum.GetValues<Pane>().Length ? layout : null;
        }
        catch (JsonException) { return null; }
    }
}
