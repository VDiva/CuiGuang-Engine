using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

// The docked library and quick-add menu use the same filter and keyboard navigation.
sealed class NodePicker : DockPanel
{
    public sealed record Item(string Group, string Title, string Key, Func<FrameworkElement> Symbol, Action Add);
    readonly TextBox filter = new();
    readonly StackPanel results = new();
    readonly List<Button> rows = [];
    readonly Item[] items;
    int index;

    public NodePicker(IEnumerable<Item> choices, Action exit, Action? beforeAdd = null)
    {
        items = choices.ToArray();
        var search = Search(filter, "搜索节点", true).Margin(8, 7);
        SetDock(search, Dock.Top);
        Children.Add(search);
        Children.Add(Scroll(results));
        filter.TextChanged += (_, _) => Refresh();
        filter.PreviewKeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Escape: exit(); break;
                case Key.Up: Select(index - 1); break;
                case Key.Down: Select(index + 1); break;
                case Key.Enter when rows.Count != 0:
                    rows[index].RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); break;
                default: return;
            }
            e.Handled = true;
        };
        filter.IsKeyboardFocusedChanged += (_, _) => Select(index);
        Refresh();

        void Refresh()
        {
            rows.Clear();
            results.Children.Clear();
            foreach (var group in items.Where(i => Matches(i, filter.Text)).GroupBy(i => i.Group))
            {
                results.Children.Add(Box(Text(group.Key, Soft, 11.5, true).Margin(10), Header, 24));
                foreach (var item in group)
                {
                    var row = Btn(Docked(Row(item.Symbol(), Text(item.Title, Fg, 12).Margin(7)),
                        Icon("plus", Muted, 14), Text(item.Key, Muted, 10.5)), $"{item.Title}    {item.Key}", () =>
                        {
                            beforeAdd?.Invoke();
                            item.Add();
                        });
                    row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    row.Cursor = Cursors.Hand;
                    row.Height = 29;
                    rows.Add(row);
                    results.Children.Add(row.Margin(3));
                }
            }
            if (rows.Count == 0) results.Children.Add(Text("没有匹配的节点", Muted).Margin(10, 8));
            Select(0);
        }
    }

    public static bool Matches(Item item, string query)
    {
        string label = $"{item.Group} {item.Title} {item.Key}";
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(word => label.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    void Select(int next)
    {
        if (rows.Count == 0) return;
        if (index < rows.Count) Highlight(rows[index], false);
        index = (next + rows.Count) % rows.Count;
        Highlight(rows[index], filter.IsKeyboardFocused);
        if (filter.IsKeyboardFocused) rows[index].BringIntoView();
    }

    public void FocusSearch() { filter.Focus(); filter.SelectAll(); }

    public static void Open(FrameworkElement target, IEnumerable<Item> choices, string title,
        PlacementMode placement = PlacementMode.MousePoint)
    {
        var popup = new Popup { PlacementTarget = target, Placement = placement, StaysOpen = false,
            AllowsTransparency = true };
        var picker = new NodePicker(choices, () => { popup.IsOpen = false; target.Focus(); },
            () => popup.IsOpen = false) { Width = 285, MaxHeight = 355 };
        var frame = Box(Below(Box(Caption("plus", title, Accent).Margin(10), Dark, 31), picker), Bg, corner: 5);
        frame.BorderThickness = new(1);
        frame.BorderBrush = B("#505050");
        popup.Child = frame;
        popup.Opened += (_, _) => picker.FocusSearch();
        popup.IsOpen = true;
    }
}
