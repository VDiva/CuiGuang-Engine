using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;
using Pair = CuiGuang.Core.PhysicsLayers.Pair;

namespace CuiGuang.Editor;

internal sealed partial class StudioSettingsWindow
{
    // The draft is indexed by the scene layer ID, including while a layer is hidden or renamed.
    sealed class LayerEditor
    {
        const int Count = PhysicsLayers.Count;
        readonly TextBox[] names = new TextBox[Count];
        readonly HashSet<Pair> disabled;
        readonly HashSet<int> used;
        readonly CheckBox all = Toggle(false,"显示全部层");
        readonly ContentControl table = new();
        readonly TextBlock pairTitle = Text("",Fg,13,true);
        readonly TextBlock pairState = Text("",Soft,12,true);
        readonly Dictionary<Pair,CheckBox> cells = [];
        public DockPanel Names { get; }
        public DockPanel Matrix { get; }

        public LayerEditor(PhysicsLayers layers, int[] sceneLayers, Action openNames, Action openMatrix)
        {
            used = [..sceneLayers];
            disabled = layers.DisabledCollisions.Select(p => new Pair(Math.Min(p.First,p.Second),Math.Max(p.First,p.Second))).ToHashSet();
            var list = new StackPanel();
            var count = Text("",Soft);
            var next = Command("定位空层",FocusEmpty,width:85);
            void UpdateNames()
            {
                int named = Enumerable.Range(0,Count).Count(i => Name(i).Length != 0);
                count.Text = $"已命名  {named} / {Count}";
                next.IsEnabled = named < Count;
                if (Matrix?.IsVisible == true) RefreshMatrix();
            }
            for (int i = 0; i < Count; i++)
            {
                var box = names[i] = Input(layers.GetName(i));
                box.MaxLength = PhysicsLayers.MaxNameLength;
                AutomationProperties.SetName(box,$"层名称 {i}");
                box.TextChanged += (_,_) => UpdateNames();
                box.PreviewKeyDown += (_,e) =>
                {
                    if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(box.Text)) return;
                    e.Handled = true;
                    FocusEmpty();
                };
                var label = Text($"层  {i}",Soft).Margin(12,0,0);
                label.Width = 74;
                var tag = Text(used.Contains(i) ? "场景使用中" : i == 0 ? "默认层" : HasRule(i) ? "有碰撞规则" : "",
                    used.Contains(i) ? Accent : Muted,12).Margin(14,0,0);
                tag.Width = 92;
                list.Children.Add(Box(Docked(label,tag,box),i % 2 == 0 ? "#292C30" : Bg,39));
            }
            var nameButtons = Row(next,Command("查看碰撞矩阵",openMatrix,true,110).Margin(8,0,0,0));
            Names = Below(Docked(null,nameButtons,count).Margin(0,0,0,10),Scroll(list));
            var add = Command("添加层…",() => { openNames(); FocusEmpty(); },true,85);
            var enable = Command("全部允许",() => SetVisible(true),width:76);
            var disable = Command("全部禁用",() => SetVisible(false),width:76);
            enable.ToolTip = "允许当前显示的所有层组合碰撞";
            disable.ToolTip = "禁用当前显示的所有层组合碰撞";
            var buttons = Row(enable,disable.Margin(6,0,12,0),add);
            AutomationProperties.SetName(all,"显示全部层");
            AutomationProperties.SetName(pairTitle,"当前层组合");
            AutomationProperties.SetName(pairState,"层碰撞状态");
            all.Checked += (_,_) => RefreshMatrix();
            all.Unchecked += (_,_) => RefreshMatrix();
            var readout = Box(Docked(null,pairState,pairTitle).Margin(12),"#1D2024",36,4);
            Matrix = Below(Docked(null,buttons,all).Margin(0,0,0,10),Below(readout.Margin(0,0,0,10),table));
            Matrix.IsVisibleChanged += (_,_) => { if (Matrix.IsVisible) RefreshMatrix(); };
            UpdateNames();
        }

        string Name(int i) => string.IsNullOrWhiteSpace(names[i].Text) && i == 0 ? "Default" : names[i].Text.Trim();
        bool HasRule(int i) => disabled.Any(pair => pair.First == i || pair.Second == i);

        public void FocusEmpty()
        {
            var available = Enumerable.Range(1,Count-1).Where(i => Name(i).Length == 0);
            // Prefer a completely unused slot so existing numbered objects keep their meaning.
            int slot = available.OrderBy(i => used.Contains(i) || HasRule(i)).FirstOrDefault(-1);
            if (slot < 0) return;
            var box = names[slot];
            Names.UpdateLayout();
            box.BringIntoView();
            box.Focus();
        }

        public PhysicsLayers Read()
        {
            var layers = new PhysicsLayers { DisabledCollisions = disabled.OrderBy(p => p.First).ThenBy(p => p.Second).ToArray() };
            for (int i = 0; i < Count; i++)
                if (Name(i) is { Length: > 0 } name && !(i == 0 && name == "Default")) layers.Names.Add(i,name);
            return layers;
        }

        void SetVisible(bool value)
        {
            foreach (var cell in cells.Values) cell.IsChecked = value;
            DescribeMatrix();
        }

        void DescribeMatrix()
        {
            pairTitle.Text = cells.Count == 1 ? "点击「添加层…」创建更多层" : "将鼠标移到方格上查看碰撞双方";
            pairTitle.ToolTip = null;
            pairState.Text = $"已禁用  {cells.Keys.Count(disabled.Contains)} / {cells.Count}  对";
            pairState.Foreground = B(Soft);
        }

        void RefreshMatrix()
        {
            cells.Clear();
            int[] ids = Enumerable.Range(0,Count).Where(i => all.IsChecked == true || Name(i).Length != 0 ||
                used.Contains(i) || HasRule(i)).ToArray();
            string Label(int i) => Name(i) is { Length: > 0 } name ? name : $"未命名层 {i}";
            bool compact = ids.Length > 7 || ids.Any(i => Label(i).Length > 7);
            int width = compact ? 32 : 70, height = compact ? 28 : 35, headerHeight = compact ? 103 : 40;
            var labels = new StackPanel();
            var rows = new StackPanel();
            var columns = Row();
            var rowHeaders = new Border[Count];
            var colHeaders = new Border[Count];
            var background = B("#212428");
            var highlight = B("#254361");

            void Identify(Pair? pair)
            {
                if (pair is { } selected)
                {
                    pairTitle.Text = $"{Label(selected.First)}   ↔   {Label(selected.Second)}";
                    pairTitle.ToolTip = pairTitle.Text;
                    bool off = disabled.Contains(selected);
                    pairState.Text = off ? "已禁用碰撞" : "允许碰撞";
                    pairState.Foreground = B(off ? Warning : Success);
                }
                else DescribeMatrix();
                foreach (int id in ids)
                {
                    rowHeaders[id].Background = B(id == pair?.First ? Active : Header);
                    colHeaders[id].Background = B(id == pair?.Second ? Active : Header);
                }
                foreach (var (key,cell) in cells)
                    cell.Background = key == pair ? B("#527AA6") :
                        key.First == pair?.First || key.Second == pair?.Second ? highlight : background;
            }

            CheckBox Cell(Pair pair)
            {
                var cell = new CheckBox { IsChecked = !disabled.Contains(pair), Width = width, Height = height,
                    Background = background, ToolTip = $"{Label(pair.First)}  ↔  {Label(pair.Second)}" };
                AutomationProperties.SetName(cell,$"层碰撞 {pair.First},{pair.Second}");
                AutomationProperties.SetHelpText(cell,(string)cell.ToolTip);
                cell.MouseEnter += (_,_) => Identify(pair);
                cell.GotKeyboardFocus += (_,_) => Identify(pair);
                void Changed(object sender, RoutedEventArgs e)
                {
                    if (cell.IsChecked == true) disabled.Remove(pair); else disabled.Add(pair);
                    if (cell.IsMouseOver || cell.IsKeyboardFocused) Identify(pair);
                }
                cell.Checked += Changed;
                cell.Unchecked += Changed;
                cells.Add(pair,cell);
                return cell;
            }

            // Reverse the columns so the triangle always starts at the left edge.
            foreach (int j in ids.Reverse())
            {
                string label = Label(j);
                var text = Text(label,Fg,12.5,true);
                text.TextAlignment = TextAlignment.Center;
                if (compact)
                {
                    if (Name(j).Length == 0) text.Text = $"层\n{j}";
                    else if (label.All(c => c >= '\u4e00' && c <= '\u9fff') && label.Length <= 5)
                        text.Text = string.Join("\n",label.ToCharArray());
                    else
                    {
                        text.LayoutTransform = new RotateTransform(-90);
                        text.MaxWidth = headerHeight - 10;
                    }
                }
                var col = colHeaders[j] = Box(text,Header,headerHeight);
                col.Width = width;
                col.ToolTip = $"{j} · {label}";
                columns.Children.Add(col);
            }
            foreach (int i in ids)
            {
                var number = Text(i.ToString(),Muted,11).Margin(10,0,0);
                number.Width = 23;
                var label = Text(Label(i),Fg,12.5,true).Margin(0,0,10,0);
                label.TextAlignment = TextAlignment.Right;
                var rowHeader = rowHeaders[i] = Box(Docked(number,null,label),Header,height);
                rowHeader.ToolTip = $"{i} · {Label(i)}";
                labels.Children.Add(rowHeader);
                var row = Row();
                foreach (int j in ids.Reverse())
                    if (j >= i) row.Children.Add(Cell(new(i,j)));
                rows.Children.Add(row);
            }
            DescribeMatrix();
            rows.MouseLeave += (_,_) => Identify(null);
            table.Content = PinnedMatrix(labels,columns,rows,headerHeight);
        }

        static DockPanel PinnedMatrix(StackPanel labels, StackPanel columns, StackPanel rows, int headerHeight)
        {
            var top = new ScrollViewer { Content = columns, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
            var left = new ScrollViewer { Content = labels, Width = 139, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false };
            var grid = new ScrollViewer { Content = rows, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            grid.Resources[SystemColors.ControlBrushKey] = B(Bg);
            grid.ScrollChanged += (_,e) =>
            {
                if (e.OriginalSource != grid) return;
                top.Margin = new Thickness(0,0,grid.ActualWidth - grid.ViewportWidth,0);
                left.Margin = new Thickness(0,0,0,grid.ActualHeight - grid.ViewportHeight);
                top.ScrollToHorizontalOffset(e.HorizontalOffset);
                left.ScrollToVerticalOffset(e.VerticalOffset);
            };
            left.ScrollChanged += (_,e) =>
            {
                if (e.OriginalSource == left && e.VerticalChange != 0) grid.ScrollToVerticalOffset(e.VerticalOffset);
            };
            var corner = Box(Text("物体层",Soft,12,true).Margin(10),"#292C30",headerHeight);
            return Docked(Below(corner,left),null,Below(top,grid));
        }
    }
}
