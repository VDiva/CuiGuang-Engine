using System.Numerics;
using CuiGuang.Core;

static class UiLayoutChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception("UI layout — " + reason);
    }

    static RectTransformComponent Rect(GameObject node) => node.Get<RectTransformComponent>()!;

    static UiControllerComponent Add(GameObject owner, UiControllerKind kind)
    {
        var component = (UiControllerComponent)SceneObjectFactory.CreateUIComponent(kind.ToString());
        SceneObjectFactory.AddUIComponent(owner, component);
        return component;
    }

    static GameObject Item(Scene scene, GameObject parent, float width, float height)
    {
        var item = SceneObjectFactory.Create(scene, "image", parent);
        var element = Add(item, UiControllerKind.LayoutElement);
        element.PreferredWidth = width;
        element.PreferredHeight = height;
        return item;
    }

    static void Layout(Scene scene) => UiLayout.Rebuild(scene, 800, 600);

    static UiBox Box(GameObject node)
    {
        Check(UiLayout.TryResolve(node, 800, 600, out var box) && box.Visible, "missing box for " + node.Name);
        return box;
    }

    static void Near(Vector2 actual, Vector2 expected, string reason) =>
        Check(Vector2.Distance(actual, expected) < .01f, $"{reason} expected {expected}, got {actual}");

    static Vector2 Size(GameObject node)
    {
        var box = Box(node);
        return new Vector2(box.Width, box.Height) / box.Scale;
    }

    static void At(GameObject node, float x, float y)
    {
        var parent = Box(node.Parent!);
        var box = Box(node);
        Near(new Vector2(box.X - parent.X, box.Y - parent.Y) / box.Scale, new(x, y), node.Name + " origin");
    }

    static void Horizontal()
    {
        var scene = new Scene();
        var row = SceneObjectFactory.Create(scene, "horizontalLayoutGroup");
        var group = row.Get<UiControllerComponent>()!;
        Check(group.Kind == UiControllerKind.HorizontalLayoutGroup, "horizontal preset");
        Rect(row).SizeDelta = new(300, 100);
        group.Padding = new(10, 20, 5, 15);
        group.Spacing = new(10, 99);
        group.ChildForceExpandWidth = group.ChildForceExpandHeight = false;
        var first = Item(scene, row, 40, 20);
        Rect(first).Pivot = new(.25f, .75f);
        Rect(first).SizeDelta = new(27, 13);
        var original = (Rect(first).AnchorMin, Rect(first).AnchorMax, Rect(first).AnchoredPosition, Rect(first).SizeDelta);
        Item(scene, row, 210, 55).Enabled = false;
        var ignored = Item(scene, row, 200, 50);
        ignored.Get<UiControllerComponent>()!.IgnoreLayout = true;
        Rect(ignored).AnchorMin = Rect(ignored).AnchorMax = Rect(ignored).Pivot = new(0, 1);
        Rect(ignored).AnchoredPosition = new(8, -9);
        var last = Item(scene, row, 80, 30);
        Layout(scene);
        At(first, 10, 5);
        At(ignored, 8, 9);
        At(last, 60, 5);
        Near(Size(first), new(40, 20), "preferred size overrides authored dimensions");
        Check(!UiLayout.CanEditAnchors(first) && UiLayout.CanEditAnchors(ignored), "only managed anchors are locked");
        group.ChildAlignment = UiTextAlignment.BottomRight;
        group.ReverseArrangement = true;
        Layout(scene);
        At(last, 150, 55);
        At(first, 240, 65);
        group.ChildControlWidth = group.ChildControlHeight = false;
        Layout(scene);
        Near(Size(first), new(27, 13), "uncontrolled axes keep their authored sizes");
        Check(original == (Rect(first).AnchorMin, Rect(first).AnchorMax, Rect(first).AnchoredPosition, Rect(first).SizeDelta),
            "preview must not rewrite authored transforms");
        try
        {
            Add(row, UiControllerKind.GridLayoutGroup);
            throw new Exception("Two layout groups were accepted on a single node");
        }
        catch (InvalidOperationException) { }
    }

    static void Vertical()
    {
        var scene = new Scene();
        var column = SceneObjectFactory.Create(scene, "verticalLayoutGroup");
        var group = column.Get<UiControllerComponent>()!;
        Check(group.Kind == UiControllerKind.VerticalLayoutGroup, "vertical preset");
        Rect(column).SizeDelta = new(190, 190);
        group.Padding = new(10);
        group.Spacing = new(90, 10);
        group.ChildForceExpandHeight = false;
        var first = Item(scene, column, 40, 20);
        var last = Item(scene, column, 70, 40);
        var a = first.Get<UiControllerComponent>()!;
        var b = last.Get<UiControllerComponent>()!;
        (a.MinWidth, a.MinHeight, a.FlexibleHeight) = (30, 10, 1);
        (b.MinWidth, b.MinHeight, b.FlexibleHeight) = (40, 20, 3);
        Layout(scene);
        Near(Size(first), new(170, 45), "one share of spare height");
        Near(Size(last), new(170, 115), "three shares of spare height");
        At(last, 10, 65);
        var fit = Add(column, UiControllerKind.ContentSizeFitter);
        fit.HorizontalFit = fit.VerticalFit = UiFitMode.MinSize;
        Layout(scene);
        Near(Size(column), new(60, 60), "minimum size includes padding and a single gap");
        fit.HorizontalFit = fit.VerticalFit = UiFitMode.PreferredSize;
        Layout(scene);
        Near(Size(column), new(90, 90), "preferred size excludes flexible expansion");
        first.Enabled = last.Enabled = false;
        Layout(scene);
        Near(Size(column), new(20, 20), "empty group keeps padding and has no gaps");
    }

    static void Nested()
    {
        var scene = new Scene();
        var outer = SceneObjectFactory.Create(scene, "verticalLayoutGroup");
        var inner = SceneObjectFactory.Create(scene, "horizontalLayoutGroup", outer);
        var column = outer.Get<UiControllerComponent>()!;
        var row = inner.Get<UiControllerComponent>()!;
        column.ChildForceExpandWidth = column.ChildForceExpandHeight = false;
        row.ChildForceExpandWidth = row.ChildForceExpandHeight = false;
        column.Padding = new(1, 2, 3, 4);
        row.Padding = new(2, 3, 4, 5);
        column.Spacing = new(0, 6);
        row.Spacing = new(4, 0);
        Add(outer, UiControllerKind.ContentSizeFitter);
        Add(inner, UiControllerKind.ContentSizeFitter);
        var last = Item(scene, outer, 40, 12);
        Item(scene, inner, 23, 16);
        var extra = Item(scene, inner, 37, 22);
        outer.Parent!.Get<CanvasComponent>()!.ScaleFactor = 1.5f;
        Layout(scene);
        Near(Size(inner), new(69, 31), "inner row");
        Near(Size(outer), new(72, 56), "nested measurement in the first pass");
        At(last, 1, 40);
        Check(UiView.Game(scene, 800, 600).TryProject(outer, out var quad), "scaled projection");
        Near(quad.C - quad.A, new(108, 84), "canvas scale applied once");
        var stable = (Box(outer), Box(inner), Box(last));
        for (int i = 0; i < 8; i++) Layout(scene);
        Check(stable == (Box(outer), Box(inner), Box(last)), "repeated layout drifted");
        scene.RemoveTree(extra);
        Layout(scene);
        Near(Size(outer), new(43, 50), "removal eliminates the last horizontal gap");
        Item(scene, inner, 37, 22);
        Layout(scene);
        Check(stable == (Box(outer), Box(inner), Box(last)), "re-adding the item restores layout");
    }

    static void Grid()
    {
        var scene = new Scene();
        var grid = SceneObjectFactory.Create(scene, "gridLayoutGroup");
        var group = grid.Get<UiControllerComponent>()!;
        Check(group.Kind == UiControllerKind.GridLayoutGroup, "grid preset");
        var fit = Add(grid, UiControllerKind.ContentSizeFitter);
        group.CellSize = new(40, 20);
        group.Spacing = new(5, 6);
        group.Padding = new(2, 3, 4, 5);
        group.Columns = group.Rows = 2;
        var cells = Enumerable.Range(0, 5).Select(_ => Item(scene, grid, 91, 55)).ToArray();
        Layout(scene);
        Near(Size(grid), new(90, 81), "column constraint takes precedence, including an incomplete row");
        Near(Size(cells[0]), group.CellSize, "grid cell dimensions");
        At(cells[4], 2, 56);
        group.Columns = 0;
        group.StartAxis = UiGridAxis.Vertical;
        group.StartCorner = UiGridCorner.LowerRight;
        Layout(scene);
        Near(Size(grid), new(135, 55), "fixed row count");
        At(cells[0], 92, 30);
        At(cells[1], 92, 4);
        At(cells[2], 47, 30);
        group.Rows = 0;
        group.StartAxis = UiGridAxis.Horizontal;
        group.StartCorner = UiGridCorner.UpperLeft;
        fit.HorizontalFit = UiFitMode.Unconstrained;
        Rect(grid).SizeDelta = new(135, 200);
        Layout(scene);
        At(cells[3], 2, 30);
        Rect(grid).SizeDelta = new(134, 200);
        Layout(scene);
        Near(Size(grid), new(134, 81), "auto columns adjust to a one-unit resize");
    }

    static void ScrollContent()
    {
        var scene = new Scene();
        var frame = SceneObjectFactory.Create(scene, "scrollView");
        Rect(frame).SizeDelta = new(100, 50);
        var scroll = frame.Get<UiControllerComponent>()!;
        var group = Add(frame, UiControllerKind.VerticalLayoutGroup);
        group.ChildForceExpandHeight = false;
        group.Padding = new(0, 0, 2, 6);
        group.Spacing = new(0, 5);
        Add(frame, UiControllerKind.ContentSizeFitter).HorizontalFit = UiFitMode.Unconstrained;
        var first = Item(scene, frame, 80, 24);
        var second = Item(scene, frame, 80, 24);
        var third = Item(scene, frame, 80, 24);
        scroll.ScrollOffset = new(0, 1000);
        Layout(scene);
        Near(Size(frame), new(100, 50), "the fitted scrolling area keeps the viewport size fixed");
        At(first, 0, -38);
        At(third, 0, 20);
        third.Enabled = false;
        Layout(scene);
        At(first, 0, -9);
        At(second, 0, 20);
        second.Enabled = false;
        Layout(scene);
        At(first, 0, 2);
        Near(scroll.ScrollOffset, new(0, 1000), "preview keeps authored scroll position");
        second.Enabled = third.Enabled = true;
        using var game = new PlaySession(scene);
        game.Start();
        game.Step(.016f);
        Near(scroll.ScrollOffset, new(0, 40), "playing clamps the scroll position to fitted content");
        third.Enabled = false;
        game.Step(.016f);
        Near(scroll.ScrollOffset, new(0, 11), "shrinking content clamps the offset");
        third.Enabled = true;
        game.Step(.016f);
        Near(scroll.ScrollOffset, new(0, 11), "growing content keeps the current offset");
    }

    static void ReleaseLayout()
    {
        var scene = new Scene();
        var row = SceneObjectFactory.Create(scene, "horizontalLayoutGroup");
        var child = Item(scene, row, 40, 20);
        Rect(child).SizeDelta = new(33, 12);
        using var game = new PlaySession(scene);
        game.Start();
        game.Step(.016f);
        Near(Rect(child).SizeDelta, Rect(row).SizeDelta, "runtime exposes the driven rectangle");
        row.Get<UiControllerComponent>()!.Enabled = false;
        game.Step(.016f);
        Near(Rect(child).SizeDelta, new(33, 12), "disabling the last controller releases the child");
    }

    static void Text()
    {
        var scene = new Scene();
        var title = SceneObjectFactory.Create(scene, "tmpText");
        var text = title.Get<HudComponent>()!;
        var fit = Add(title, UiControllerKind.ContentSizeFitter);
        text.FontSize = 20;
        text.Text = "AB";
        Layout(scene);
        var single = Size(title);
        text.Text = "<color=#ffb233>AB</color>";
        Layout(scene);
        Near(Size(title), single, "rich text tags do not add glyphs");
        text.Text = "AB\nAB";
        Layout(scene);
        Check(Size(title).Y > single.Y, "explicit line break increases preferred height");
        fit.HorizontalFit = UiFitMode.Unconstrained;
        Rect(title).SizeDelta = new(50, 10);
        text.Text = "AB AB AB AB AB AB";
        Layout(scene);
        var wrapped = Size(title);
        Check(wrapped.X == 50 && wrapped.Y > single.Y, "fixed width wraps and fits height");
        text.Typography = text.TextStyle() with { WordWrap = false };
        Layout(scene);
        Near(Size(title), new(50, single.Y), "disabling wrapping remeasures text");
    }

    public static void Run()
    {
        Horizontal();
        Vertical();
        Nested();
        Grid();
        ScrollContent();
        ReleaseLayout();
        Text();
        Console.WriteLine("PASS  UI layout groups, sizing, nested reflow, scroll extents and text");
    }
}
