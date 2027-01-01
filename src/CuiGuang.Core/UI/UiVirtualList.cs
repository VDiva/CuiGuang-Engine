using System.Numerics;

namespace CuiGuang.Core;

/// <summary>
/// Runtime fixed-height text or button list for a dedicated vertical ScrollView.
/// The current game view reads only the visible slice of Items. Mutate the data
/// on the game thread. Dispose to release the rows and restore the viewport.
/// </summary>
public sealed class UiVirtualList : IDisposable
{
    readonly PlaySession game;
    readonly GameObject viewport;
    readonly UiControllerComponent scroll;
    readonly Vector2 originalSize, originalOffset;
    readonly List<Row> rows = [];
    readonly Action<int>? clicked;
    bool disposed;

    sealed class Row
    {
        public readonly GameObject Owner = new("Virtual row");
        public readonly RectTransformComponent Rect;
        public readonly HudComponent Label;
        public int Index = -1;

        public Row(GameObject viewport, float height, Action<int>? clicked)
        {
            Owner.Parent = viewport;
            Rect = Owner.Add(new RectTransformComponent
            {
                AnchorMin = new(0,1), AnchorMax = Vector2.One,
                Pivot = new(.5f,1), SizeDelta = new(0,height)
            });
            Label = Owner.Add(new HudComponent { Kind = clicked == null ? HudKind.Label : HudKind.Button });
            if (clicked != null) Label.Clicked += () => { if (Index >= 0) clicked(Index); };
        }
    }

    public IReadOnlyList<string> Items { get; }
    public float RowHeight { get; }
    public int FirstIndex => rows.Count == 0 ? -1 : rows[0].Index;
    public int RowCount => rows.Count;

    public UiVirtualList(PlaySession game, GameObject viewport, IReadOnlyList<string> items,
        float rowHeight, Action<int>? clicked = null)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(viewport);
        ArgumentNullException.ThrowIfNull(items);
        if (!float.IsFinite(rowHeight) || rowHeight < 1) throw new ArgumentOutOfRangeException(nameof(rowHeight));
        if (game != PlaySession.Current || !game.Scene.Objects.Contains(viewport))
            throw new ArgumentException("The viewport must belong to the running game.", nameof(viewport));
        if (viewport.Get<RectTransformComponent>() == null ||
            UiLayout.ScrollView(viewport) is not { Vertical:true } controller ||
            viewport.Components.Any(c => c is UiControllerComponent { Enabled:true } ui &&
                (UiLayout.IsGroup(ui.Kind) || ui.Kind == UiControllerKind.ContentSizeFitter)))
            throw new ArgumentException("Use a vertical ScrollView without a layout group or fitter.", nameof(viewport));
        if (game.VirtualLists?.Any(list => list.viewport == viewport) == true)
            throw new InvalidOperationException("This viewport already has a virtual list.");
        this.viewport = viewport;
        this.game = game;
        this.clicked = clicked;
        scroll = controller;
        originalSize = scroll.ContentSize;
        originalOffset = scroll.ScrollOffset;
        RowHeight = rowHeight;
        Items = items;
        (game.VirtualLists ??= []).Add(this);
    }

    /// <summary>Align an item with the top of the viewport, clamped at the list end.</summary>
    public void ScrollTo(int index)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if ((uint)index >= (uint)Items.Count) throw new ArgumentOutOfRangeException(nameof(index));
        scroll.ScrollOffset = new(scroll.ScrollOffset.X, index * RowHeight);
    }

    internal void Refresh(Vector2 size)
    {
        if (!game.Scene.Objects.Contains(viewport) || !viewport.Components.Contains(scroll))
        {
            Dispose();
            return;
        }
        if (!viewport.ActiveInHierarchy || UiLayout.ScrollView(viewport) != scroll || !scroll.Vertical ||
            !UiLayout.TryResolve(viewport,size.X,size.Y,out var box) || !box.Visible)
        {
            ReleaseRows(0);
            return;
        }
        int count = Items.Count;
        float height = box.Height / box.Scale;
        float extent = RowHeight * count;
        if (!float.IsFinite(extent) || !float.IsFinite(height)) throw new InvalidOperationException("Invalid list extent.");
        scroll.ContentSize = new(originalSize.X,extent);
        var offset = UiLayout.ClampedOffset(scroll,box);
        scroll.ScrollOffset = offset;

        // Reserve one extra slot for a partial row. Scrolling through a row
        // boundary and jumping to the last page never resize the scene.
        int needed = (int)Math.Min(count, Math.Ceiling((double)height / RowHeight) + 1);
        int first = (int)Math.Min(Math.Floor((double)offset.Y / RowHeight), count - needed);
        ReleaseRows(needed);
        while (rows.Count < needed)
        {
            var row = new Row(viewport,RowHeight,clicked);
            game.Scene.AddObject(row.Owner);
            rows.Add(row);
        }
        for (int slot = 0; slot < needed; slot++)
        {
            int index = first + slot;
            var row = rows[slot];
            float top = index * RowHeight;
            string text = Items[index] ?? "";
            bool visible = top < offset.Y + height && top + RowHeight > offset.Y;
            if (row.Index != index || row.Label.Text != text || !visible && row.Label.Interactable)
                UiInput.ForgetRow(game,row.Owner);
            if (row.Index != index)
            {
                row.Index = index;
                row.Rect.AnchoredPosition = new(0,-top);
            }
            row.Label.Text = text;
            row.Label.Interactable = visible && clicked != null;
        }
    }

    void ReleaseRows(int keep)
    {
        while (rows.Count > keep)
        {
            var row = rows[^1];
            rows.RemoveAt(rows.Count - 1);
            row.Index = -1;
            UiInput.ForgetRow(game,row.Owner);
            if (!game.Scene.RemoveObject(row.Owner)) row.Owner.Parent = null;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        game.VirtualLists!.Remove(this);
        ReleaseRows(0);
        scroll.ContentSize = originalSize;
        scroll.ScrollOffset = originalOffset;
    }
}

public sealed partial class PlaySession
{
    internal List<UiVirtualList>? VirtualLists;
    internal void ReleaseVirtualLists()
    {
        while (VirtualLists is { Count: > 0 }) VirtualLists[^1].Dispose();
    }
}

public static partial class UiInput
{
    internal static void ForgetRow(PlaySession game, GameObject owner)
    {
        if (!focus.TryGetValue(game,out var state)) return;
        if (state.Selected == owner) state.Selected = null;
        // A press must not turn into a click on different data after recycling.
        // Preserve the scroll gesture itself so dragging stays continuous.
        if (state.Scroll?.ClickOwner == owner) state.Scroll.ClickOwner = null;
    }
}
