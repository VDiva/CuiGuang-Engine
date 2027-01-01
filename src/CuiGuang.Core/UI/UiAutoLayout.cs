using System.Numerics;
using System.Runtime.CompilerServices;

namespace CuiGuang.Core;

public partial class Scene
{
    bool uiLayoutRequested;
    internal bool HasDrivenRects;

    // Batch component updates so a nested tree is arranged once, independent
    // of the order in which its controllers appear in the scene.
    internal void RequestUiLayout()
    {
        uiLayoutRequested = iterationDepth != 0;
        if (uiLayoutRequested) return;
        var viewport = PlaySession.Current?.InputView?.LayoutSize ?? new Vector2(800,600);
        UiLayout.Ensure(this, viewport.X, viewport.Y);
    }
}

public static partial class UiLayout
{
    /// <summary>Text size in canvas units. Positive infinity requests the unwrapped width.</summary>
    public static Func<HudComponent,float,Vector2>? MeasureText { get; set; }

    internal static bool IsGroup(UiControllerKind kind) => kind is UiControllerKind.HorizontalLayoutGroup
        or UiControllerKind.VerticalLayoutGroup or UiControllerKind.GridLayoutGroup;

    /// <summary>Measure from the leaves and distribute space from the root.
    /// Complete the width pass first so wrapping and grid rows use the final width.</summary>
    public static void Rebuild(Scene scene, float width, float height) => Ensure(scene, width, height, force:true);

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static void Ensure(Scene scene, float width, float height, bool force = false)
    {
        if (!(width > 0 && height > 0) || !float.IsFinite(width + height)) return;
        bool playing = PlaySession.Current?.Scene == scene;
        scene.HasDrivenRects = false;
        foreach (var owner in scene.Objects)
        {
            if (owner.Components.Count == 0 || RectOf(owner) is not {} rect ||
                owner.Parent is {} parent && RectOf(parent) != null || !owner.ActiveInHierarchy) continue;
            var tree = rect.Layout ??= new Node(rect);
            var size = new Vector2(width, height);
            var canvas = owner.Get<CanvasComponent>();
            if (canvas != null)
            {
                canvas.Viewport = size;
                size = canvas.RenderMode == RenderMode.WorldSpace
                    ? rect.Authored.SizeDelta : size / CanvasScale(canvas, width, height);
            }
            if (!force && tree.Matches(owner, playing, size, canvas))
            {
                scene.HasDrivenRects = true;
                continue;
            }
            var profile = playing && PlaySession.Current!.ProfileStep ? PlaySession.Current : null;
            long stamp = profile != null ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            if (!tree.Rebuild(owner, playing, size, canvas, force)) continue;
            scene.HasDrivenRects = true;
            profile?.RecordLayout(stamp);
        }
    }

    // The authored rectangle normally precedes the visual. Preserve the
    // first-enabled rule for unordered lists and disabled duplicates.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static RectTransformComponent? RectOf(GameObject owner) =>
        owner.Components is [RectTransformComponent { Enabled: true } first, ..] ? first :
        owner.Get<RectTransformComponent>();

    readonly record struct Demand(float Min, float Preferred, float Flexible);

    // Reused by the next pass. A clone never inherits references into this tree.
    internal sealed class Node(RectTransformComponent rect)
    {
        readonly List<Node> children = [];
        readonly List<Node> items = [];
        UiControllerComponent? group, fitter, element, scroll;
        HudComponent? text;
        Vector2 size, content;
        Demand demand, lineDemand;
        bool managed;
        public bool Applied, Playing;
        public RectTransformComponent.Rect Placement;

        // Controllers and children are mutable public lists. Validate exact
        // references and input versions instead of trusting a scene change stamp.
        Vector2 arrangedSize, pivot;
        CanvasComponent? arrangedCanvas;
        bool arranged, invalid, textLeaf;
        long generation;
        static long nextGeneration;
        int groupVersion, fitterVersion, elementVersion, scrollVersion;

        sealed class TextMetrics
        {
            public Func<HudComponent,float,Vector2>? Measure;
            public string? Display;
            public UiTextStyle? Style;
            public HudKind Kind;
            public float FontSize, Width = -1;
            public Vector2 Natural, Wrapped;
            public string? Literal;
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool Matches(HudComponent hud) => Measure == MeasureText && Style == hud.TextStyle() &&
                Kind == hud.Kind && FontSize == hud.FontSize &&
                (Literal != null && ReferenceEquals(Literal,hud.Text) || Display == hud.DisplayText(PlaySession.Current));
        }
        TextMetrics? metrics;

        public void Invalidate() { Applied = false; invalid = true; }

        public bool Rebuild(GameObject owner, bool playing, Vector2 viewport, CanvasComponent? canvas, bool force)
        {
            arranged = false;
            if (!Collect(owner, playing, 0, System.Threading.Interlocked.Increment(ref nextGeneration), force)) return false;
            for (int axis = 0; axis < 2; axis++)
            {
                Measure(axis);
                Arrange(axis, viewport[axis], canvas != null);
            }
            arrangedSize = viewport;
            arrangedCanvas = canvas;
            arranged = true;
            return true;
        }

        public bool Matches(GameObject owner, bool playing, Vector2 viewport, CanvasComponent? canvas) =>
            arranged && Playing == playing && arrangedSize == viewport && arrangedCanvas == canvas &&
            Unchanged(owner, generation, 0);

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        bool Unchanged(GameObject owner, long pass, int depth)
        {
            if (invalid || generation != pass || pivot != rect.Pivot ||
                groupVersion != (group?.LayoutVersion ?? 0) || fitterVersion != (fitter?.LayoutVersion ?? 0) ||
                elementVersion != (element?.LayoutVersion ?? 0) || scrollVersion != (scroll?.LayoutVersion ?? 0))
                return false;
            var controls = ControlsFor(owner);
            if (group != controls.Group || fitter != controls.Fitter || element != controls.Element ||
                scroll != controls.Scroll || text != controls.Text || metrics != null && !metrics.Matches(text!))
                return false;
            if (depth < 256)
            {
                int index = 0;
                for (int i = 0; i < owner.Children.Count; i++)
                {
                    var child = owner.Children[i];
                    if (!child.Enabled || RectOf(child) is not {} r) continue;
                    if (index >= children.Count) return false;
                    var node = children[index++];
                    if (r.Layout != node) return false;
                    // For plain text rows check the exact two live records
                    // instead of rediscovering four absent controllers and
                    // recursively walking a known-empty subtree.
                    if (node.textLeaf && child.Children.Count == 0 && child.Components.Count == 2)
                    {
                        var label = node.text!;
                        if (node.invalid || node.generation != pass || node.pivot != r.Pivot ||
                            child.Components[0] != r || child.Components[1] != label ||
                            !label.Enabled || !label.HasCanvasText() ||
                            node.metrics != null && !node.metrics.Matches(label)) return false;
                    }
                    else if (!node.Unchanged(child, pass, depth+1)) return false;
                }
                if (index != children.Count) return false;
            }
            // Offset is a projection input, independent of item sizes.
            if (scroll != null && fitter != null && (scroll.FittedContent != content ||
                Playing && scroll.ScrollOffset != ClampedOffset(scroll.ScrollOffset, content - size))) return false;
            return true;
        }

        static (UiControllerComponent? Group, UiControllerComponent? Fitter, UiControllerComponent? Element,
            UiControllerComponent? Scroll, HudComponent? Text) ControlsFor(GameObject owner)
        {
            UiControllerComponent? group = null, fitter = null, element = null, scroll = null;
            HudComponent? text = null;
            foreach (var component in owner.Components)
            {
                if (!component.Enabled) continue;
                if (component is UiControllerComponent ui)
                {
                    if (IsGroup(ui.Kind)) group ??= ui;
                    else if (ui.Kind == UiControllerKind.ContentSizeFitter) fitter = ui;
                    else if (ui.Kind == UiControllerKind.LayoutElement) element = ui;
                    else if (ui.Kind == UiControllerKind.ScrollView) scroll = ui;
                }
                else if (component is HudComponent h && h.HasCanvasText()) text ??= h;
            }
            return (group, fitter, element, scroll, text);
        }

        // A single layout change can already visit thousands of nodes.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        bool Collect(GameObject owner, bool playing, int depth, long pass, bool force)
        {
            generation = pass;
            Playing = playing;
            invalid = arranged = Applied = managed = false;
            size = content = default;
            pivot = rect.Pivot;
            Placement = rect.Authored;
            children.Clear();
            items.Clear();
            var previousText = text;
            if (owner.Children.Count == 0 && owner.Components.Count == 2 && owner.Components[0] == rect &&
                owner.Components[1] is HudComponent { Enabled: true } label && label.HasCanvasText())
            {
                textLeaf = true;
                group = fitter = element = scroll = null;
                text = label;
            }
            else
            {
                textLeaf = false;
                (group, fitter, element, scroll, text) = ControlsFor(owner);
            }
            if (force || previousText != text || metrics != null && !metrics.Matches(text!)) metrics = null;
            if (scroll != null) scroll.FittedContent = null;
            groupVersion = group?.LayoutVersion ?? 0;
            elementVersion = element?.LayoutVersion ?? 0;
            fitterVersion = fitter?.LayoutVersion ?? 0;
            scrollVersion = scroll?.LayoutVersion ?? 0;
            bool active = group != null || fitter != null;
            if (depth >= 256) return active;
            for (int i = 0; i < owner.Children.Count; i++)
            {
                var child = owner.Children[i];
                if (!child.Enabled || RectOf(child) is not {} r) continue;
                var node = r.Layout ??= new Node(r);
                active |= node.Collect(child, playing, depth+1, pass, force);
                children.Add(node);
                if (group == null || node.element?.IgnoreLayout == true) continue;
                node.managed = true;
                items.Add(node);
            }
            if (group?.ReverseArrangement == true) items.Reverse();
            return active;
        }

        UiFitMode Fit(int axis) => fitter == null ? UiFitMode.Unconstrained :
            axis == 0 ? fitter.HorizontalFit : fitter.VerticalFit;
        bool Scrolls(int axis) => scroll != null && (axis == 0 ? scroll.Horizontal : scroll.Vertical);
        bool Controls(int axis) => axis == 0 ? group!.ChildControlWidth : group!.ChildControlHeight;
        bool Expands(int axis) => axis == 0 ? group!.ChildForceExpandWidth : group!.ChildForceExpandHeight;
        bool Main(int axis) => axis == (group!.Kind == UiControllerKind.HorizontalLayoutGroup ? 0 : 1);
        float Align(int axis) => (axis == 0 ? (int)group!.ChildAlignment % 3 : (int)group!.ChildAlignment / 3) * .5f;
        float Padding(int axis) => group!.Padding[2*axis] + group.Padding[2*axis+1];
        float Gaps(int axis) => Math.Max(0,items.Count - 1) * group!.Spacing[axis];
        float Fitted(int axis) => Fit(axis) == UiFitMode.MinSize ? demand.Min : demand.Preferred;

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void Measure(int axis)
        {
            foreach (var child in children) child.Measure(axis);
            if (!managed && fitter == null && group == null) return;
            if (group != null)
            {
                if (group.Kind == UiControllerKind.GridLayoutGroup)
                {
                    var grid = GridShape(axis == 0);
                    int n = axis == 0 ? grid.cols : grid.rows;
                    float preferred = GridSpan(n,axis) + Padding(axis);
                    float minimum = axis == 0 && group.Columns <= 0 && group.Rows <= 0 && n > 0
                        ? GridSpan(1,axis) + Padding(axis) : preferred;
                    demand = new(minimum, preferred, 0);
                }
                // Arrangement consumes the same children's demands this axis.
                // Keep the raw total before applying the group's own overrides.
                else demand = lineDemand = LinearDemand(axis);
            }
            else if (text != null)
            {
                var inset = text.Kind == HudKind.Button ? new Vector2(24,10) : Vector2.Zero;
                float width = axis == 0 ? float.PositiveInfinity : Math.Max(1,size.X-inset.X);
                metrics ??= new TextMetrics
                {
                    Display = text.DisplayText(PlaySession.Current), Measure = MeasureText, Style = text.TextStyle(),
                    Literal = text.Text is {} raw && !raw.Contains('{') ? raw : null,
                    Kind = text.Kind, FontSize = text.FontSize,
                    Natural = MeasureText?.Invoke(text,float.PositiveInfinity) ?? EstimateText(text,float.PositiveInfinity)
                };
                if (axis == 1 && metrics.Width != width)
                {
                    metrics.Wrapped = MeasureText?.Invoke(text,width) ?? EstimateText(text,width);
                    metrics.Width = width;
                }
                var measured = axis == 0 ? metrics.Natural : metrics.Wrapped;
                demand = new(inset[axis], measured[axis]+inset[axis], 0);
            }
            else demand = new(0, Math.Max(0,rect.Authored.SizeDelta[axis]), 0);
            float min = demand.Min, pref = demand.Preferred, flex = demand.Flexible;
            if (element != null)
            {
                float m = axis == 0 ? element.MinWidth : element.MinHeight;
                float p = axis == 0 ? element.PreferredWidth : element.PreferredHeight;
                float f = axis == 0 ? element.FlexibleWidth : element.FlexibleHeight;
                if (m >= 0) min = m;
                if (p >= 0) pref = p;
                if (f >= 0) flex = f;
            }
            min = Math.Max(0,min);
            demand = new(min, Math.Max(min,pref), flex);
        }

        Demand ChildDemand(Node child, int axis)
        {
            var d = child.demand;
            if (!Controls(axis) || child.Scrolls(axis))
            {
                float length = !child.Scrolls(axis) && child.Fit(axis) != UiFitMode.Unconstrained
                    ? child.Fitted(axis) : Math.Max(0,child.AuthoredLength(axis));
                d = new(length,length,0);
            }
            return Expands(axis) ? d with { Flexible = Math.Max(1,d.Flexible) } : d;
        }

        float AuthoredLength(int axis) => rect.Authored.SizeDelta[axis];

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        Demand LinearDemand(int axis)
        {
            bool main = Main(axis);
            float min = 0, pref = 0, flex = 0;
            foreach (var child in items)
            {
                var d = ChildDemand(child,axis);
                min = main ? min + d.Min : Math.Max(min,d.Min);
                pref = main ? pref + d.Preferred : Math.Max(pref,d.Preferred);
                flex = main ? flex + d.Flexible : Math.Max(flex,d.Flexible);
            }
            float extra = Padding(axis) + (main ? Gaps(axis) : 0);
            return new(min + extra, pref + extra, flex);
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void Arrange(int axis, float parentSize, bool canvas = false)
        {
            var authored = rect.Authored;
            float stretch = parentSize * (authored.AnchorMax[axis] - authored.AnchorMin[axis]);
            if (canvas) size[axis] = parentSize;
            else if (!managed)
            {
                size[axis] = Math.Max(0,stretch + authored.SizeDelta[axis]);
                if (!Scrolls(axis) && Fit(axis) != UiFitMode.Unconstrained)
                {
                    size[axis] = Fitted(axis);
                    Placement.SizeDelta[axis] = size[axis] - stretch;
                    Applied = true;
                }
            }
            content[axis] = size[axis];
            if (scroll != null && Scrolls(axis))
            {
                float extent = Fit(axis) == UiFitMode.Unconstrained ? scroll.ContentSize[axis] : Fitted(axis);
                content[axis] = Math.Max(size[axis], extent);
            }
            if (axis == 1 && scroll != null && fitter != null)
            {
                scroll.FittedContent = content;
                if (Playing) scroll.ScrollOffset = ClampedOffset(scroll.ScrollOffset, content - size);
            }
            if (items.Count != 0)
            {
                if (group!.Kind == UiControllerKind.GridLayoutGroup) ArrangeGrid(axis);
                else ArrangeLine(axis);
            }
            foreach (var child in children) child.Arrange(axis,content[axis]);
        }

        void Place(int axis, float offset, float length)
        {
            Applied = true;
            size[axis] = Placement.SizeDelta[axis] = Math.Max(0,length);
            Placement.AnchorMin = Placement.AnchorMax = new(0,1);
            Placement.AnchoredPosition[axis] = axis == 0
                ? offset + length * rect.Pivot.X : -offset - length * (1-rect.Pivot.Y);
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void ArrangeLine(int axis)
        {
            var total = lineDemand;
            bool main = Main(axis);
            float available = Math.Max(0,content[axis] - Padding(axis));
            float fraction = total.Preferred > total.Min
                ? Math.Clamp((content[axis]-total.Min)/(total.Preferred-total.Min),0,1) : 1;
            float spare = Math.Max(0,content[axis]-total.Preferred);
            float start = group!.Padding[axis*2], align = Align(axis);
            if (main && total.Flexible <= 0) start += spare * align;
            foreach (var child in items)
            {
                var d = ChildDemand(child,axis);
                float slot = main
                    ? d.Min + (d.Preferred-d.Min)*fraction + (total.Flexible > 0 ? spare*d.Flexible/total.Flexible : 0)
                    : Math.Max(d.Min,d.Flexible > 0 ? available : Math.Min(d.Preferred,available));
                float length = Controls(axis) ? slot : d.Preferred;
                child.Place(axis, start + ((main ? slot : available) - length)*align, length);
                if (main) start += slot + group.Spacing[axis];
            }
        }

        (int cols, int rows) GridShape(bool measuringWidth)
        {
            int count = items.Count;
            if (count == 0) return (0,0);
            int columns = group!.Columns;
            if (columns <= 0 && group.Rows > 0)
            {
                int rows = Math.Min(count,group.Rows);
                return ((count+rows-1)/rows,rows);
            }
            if (columns <= 0)
            {
                float step = Math.Max(.001f,group.CellSize.X + group.Spacing.X);
                columns = measuringWidth ? (int)Math.Ceiling(Math.Sqrt(count)) :
                    (int)MathF.Floor((content.X - Padding(0) + group.Spacing.X + .0001f) / step);
            }
            columns = Math.Clamp(columns,1,count);
            return (columns, (count+columns-1)/columns);
        }

        float GridSpan(int count, int axis) => count * group!.CellSize[axis] + Math.Max(0,count-1) * group.Spacing[axis];

        void ArrangeGrid(int axis)
        {
            var (cols,rows) = GridShape(false);
            int count = axis == 0 ? cols : rows;
            float start = group!.Padding[axis*2] + (content[axis] - Padding(axis) - GridSpan(count,axis))*Align(axis);
            bool flip = ((int)group.StartCorner & (1 << axis)) != 0;
            for (int i=0; i<items.Count; i++)
            {
                int slot = group.StartAxis == UiGridAxis.Horizontal
                    ? (axis == 0 ? i%cols : i/cols) : (axis == 0 ? i/rows : i%rows);
                if (flip) slot = count - 1 - slot;
                items[i].Place(axis,start + slot*(group.CellSize[axis]+group.Spacing[axis]),group.CellSize[axis]);
            }
        }
    }

    // Headless and web hosts have no native glyph cache. Use the same markup
    // parser and explicit line breaks, approximating advances in em units.
    static Vector2 EstimateText(HudComponent text, float width)
    {
        var style = text.TextStyle();
        float em = Math.Max(1,text.FontSize);
        float x = 0, height = 0, widest = 0, line = em;
        foreach (var span in UiRichText.Parse(text.DisplayText(PlaySession.Current),style))
        {
            float size = Math.Max(1,em * span.Style.SizeFactor + span.Style.SizeOffset);
            foreach (var ch in span.Text.EnumerateRunes())
            {
                if (ch.Value == '\r') continue;
                float advance = (ch.IsAscii ? .55f : 1) * size + style.CharacterSpacing + span.Style.Spacing;
                if (ch.Value == '\n' || style.WordWrap && !span.Style.NoBreak && x > 0 && x+advance > width)
                {
                    height += line * 1.2f + style.LineSpacing;
                    line = em;
                    x = 0;
                    if (ch.Value == '\n') { height += style.ParagraphSpacing; continue; }
                }
                line = Math.Max(line,size);
                widest = Math.Max(widest,x += advance);
            }
        }
        return new(widest,height + line * 1.2f);
    }
}
