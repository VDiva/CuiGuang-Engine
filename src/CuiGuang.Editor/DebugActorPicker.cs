using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

// Both live graph tools may see many copies of the same character.
static class DebugActorPicker
{
    internal sealed record Item(string Name, string Detail, int Priority, Action Pick);

    internal static void Open(Button anchor, IEnumerable<Item> choices)
    {
        var ordered = choices.GroupBy(i => (i.Name, i.Detail))
            .SelectMany(group => group.Count() == 1 ? group.AsEnumerable() :
                group.Select((item, index) => item with { Name = $"{item.Name}  #{index + 1}" }))
            .OrderByDescending(i => i.Priority).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var popup = new Popup { PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false,
            AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade };
        var field = new TextBox { Height = 29 };
        var rows = new StackPanel();
        var count = Text("", Soft, 11);
        var scroll = Scroll(rows);
        scroll.MaxHeight = 320;
        Item? first = null;
        void Choose(Item item)
        {
            popup.IsOpen = false;
            item.Pick();
        }
        void Filter()
        {
            rows.Children.Clear();
            string query = field.Text.Trim();
            var matches = ordered.Where(i => i.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.Detail.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            first = matches.FirstOrDefault();
            count.Text = matches.Length == 0 ? "没有符合条件的对象" : matches.Length > 100 ?
                $"显示前 100 项，共 {matches.Length} 项，请输入关键词缩小范围" : $"{matches.Length} 个对象    ·    Enter 选择首项";
            foreach (var item in matches.Take(100))
            {
                var title = Text(item.Name, item.Priority > 0 ? Accent : Fg, 12.5, true);
                title.TextTrimming = TextTrimming.CharacterEllipsis;
                var detail = Text(item.Detail, Soft, 11);
                detail.TextTrimming = TextTrimming.CharacterEllipsis;
                var row = Btn(Below(title, detail), item.Name + "\n" + item.Detail, () => Choose(item));
                row.Height = 44;
                row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                Highlight(row, item == first);
                rows.Children.Add(row.Margin(3, 1));
            }
            scroll.ScrollToTop();
        }
        field.TextChanged += (_, _) => Filter();
        field.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && first != null) { Choose(first); e.Handled = true; }
            else if (e.Key == Key.Escape) { popup.IsOpen = false; e.Handled = true; }
            else if (e.Key == Key.Down && rows.Children.Count > 0) { rows.Children[0].Focus(); e.Handled = true; }
        };
        var panel = Below(Search(field, "搜索对象或状态", true).Margin(7, 6), Below(count.Margin(10, 4), scroll));
        panel.Width = 310;
        var frame = Box(panel, "#202020", corner: 3);
        frame.BorderBrush = B("#515151");
        frame.BorderThickness = new(1);
        popup.Child = frame;
        popup.Opened += (_, _) => field.Focus();
        Filter();
        popup.IsOpen = true;
    }
}
