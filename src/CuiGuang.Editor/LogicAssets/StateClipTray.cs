using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class LogicForm
{
    sealed partial class StateView
    {
        readonly StackPanel clipRows = new();
        readonly TextBlock trayTitle = Text("", Soft, 11.5);
        readonly List<TextBlock> clipBadges = [];
        string[]? listedClips;
        // A drag is scoped to its own preview. Another graph or a newly loaded
        // actor must never interpret this index against a different clip bank.
        (string[] Bank, int Index)? draggingClip;
        const string ClipFormat = "CuiGuang.StateGraph.Clip";

        FrameworkElement BuildClipTray()
        {
            var list = Scroll(clipRows);
            list.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            list.MaxHeight = 116;
            modelPane.SizeChanged += (_, e) => list.MaxHeight = Math.Clamp(e.NewSize.Height * .21, 54, 158);
            viewport.AllowDrop = true;
            bool Accept(DragEventArgs e) => !disposed && !loading &&
                draggingClip is { } item && ReferenceEquals(item.Bank, form.clips) &&
                (uint)item.Index < form.clips.Length && e.Data.GetDataPresent(ClipFormat, false);
            viewport.DragOver += (_, e) =>
            {
                if (draggingClip == null) return;
                e.Effects = Accept(e) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            viewport.Drop += (_, e) =>
            {
                if (draggingClip == null) return;
                e.Handled = true;
                e.Effects = DragDropEffects.None;
                if (!Accept(e)) return;
                UseClip(draggingClip.Value.Index, e.GetPosition(board));
                e.Effects = DragDropEffects.Copy;
            };
            return Below(trayTitle.Margin(10, 5), list.Margin(5, 0, 5, 6));
        }

        void RefreshClipTray()
        {
            if (!ReferenceEquals(listedClips, form.clips))
            {
                var bank = listedClips = form.clips;
                clipRows.Children.Clear();
                clipBadges.Clear();
                foreach (int id in Enumerable.Range(0, bank.Length))
                {
                    var badge = Text("", Blue, 11);
                    clipBadges.Add(badge);
                    var title = Text(ClipText(id), Fg, 12);
                    title.TextTrimming = TextTrimming.CharacterEllipsis;
                    var row = Btn(Docked(Text($"{id:00}", Soft, 11).Margin(2, 0, 8, 0), badge.Margin(5, 0), title),
                        $"{ClipText(id)}   ·   点击添加或定位，拖至状态图指定位置", () =>
                        {
                            if (!disposed && !loading && ReferenceEquals(bank, form.clips)) UseClip(id, null);
                        });
                    row.Height = 26;
                    row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    Point? start = null;
                    row.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(row);
                    row.PreviewMouseLeftButtonUp += (_, _) => start = null;
                    row.PreviewMouseMove += (_, e) =>
                    {
                        if (e.LeftButton != MouseButtonState.Pressed || !row.IsMouseCaptured ||
                            start is not Point origin || narrow || loading) return;
                        var d = e.GetPosition(row) - origin;
                        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance &&
                            Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                        start = null;
                        row.ReleaseMouseCapture();
                        e.Handled = true;
                        draggingClip = (bank, id);
                        try { DragDrop.DoDragDrop(row, new DataObject(ClipFormat, id.ToString()), DragDropEffects.Copy); }
                        finally { draggingClip = null; }
                    };
                    clipRows.Children.Add(row);
                }
            }
            trayTitle.Text = $"模型片段  {form.clips.Length}    ·    点击添加或定位，拖入状态图";
            for (int i = 0; i < clipBadges.Count; ++i)
                clipBadges[i].Text = boxes.ContainsKey(i) ? "定位" : "＋ 添加";
        }

        void UseClip(int id, Point? drop)
        {
            if ((uint)id >= form.clips.Length) return;
            bool exists = boxes.ContainsKey(id);
            StopDebug();
            form.preview.Child = null;
            playing = traversed = transition = linking = null;
            selected = id;
            motionPage = null;
            showLayers = false;
            inspector.ScrollToTop();
            if (narrow) showModel = false;
            Layout(wide);
            if (!exists)
            {
                int cell = 0;
                Point p = drop is Point pos ? new(pos.X - Width / 2, pos.Y - Height / 2) : Vacant(ref cell);
                // Preserve existing states and their wires when dropped on a card.
                while (boxes.Values.Any(b => Math.Abs(b.X - p.X) < Width + 8 && Math.Abs(b.Y - p.Y) < Height + 8))
                    p.Y += Height + 12;
                manual = drop != null;
                form.Change(() => SaveLocation(id, p));
            }
            else
            {
                ShowClip(id);
                ShowDetails();
                Draw();
            }
            if (exists || drop != null)
            {
                var center = Center(boxes[id]);
                if (exists || Math.Abs(center.X * zoom + offsetX - viewport.ActualWidth / 2) > viewport.ActualWidth / 2 - Width * zoom / 2 ||
                    Math.Abs(center.Y * zoom + offsetY - viewport.ActualHeight / 2) > viewport.ActualHeight / 2 - Height * zoom / 2)
                {
                    manual = true;
                    View(zoom, viewport.ActualWidth / 2 - center.X * zoom, viewport.ActualHeight / 2 - center.Y * zoom);
                }
            }
            viewport.Focus();
        }

        static void CheckClipTray()
        {
            var form = new LogicForm(new StateMachineAsset { Nodes = [new(1, 450, 160)] }, null)
                { clips = ["Idle", "Walk", "Walk", "Jump"] };
            var graph = form.controller!;
            using var page = form.Page();
            page.Content.Measure(new Size(1260, 680));
            page.Content.Arrange(new Rect(0, 0, 1260, 680));
            graph.Zoom(new(180, 220), .7);
            graph.UseClip(1, new Point(-120, 150));
            if (page.Dirty() || graph.selected != 1 || graph.State.Nodes[0].X != 450)
                throw new InvalidOperationException("定位已有状态不应修改控制器。");
            graph.UseClip(2, new Point(810, 360));
            if (!page.Dirty() || graph.State.Nodes.Count != 2 || graph.State.Clip != 0 ||
                Center(graph.boxes[2]) != new Point(810, 360) || graph.State.Nodes[1].Clip != 2)
                throw new InvalidOperationException("同名片段须按原始编号加入状态图。");
            graph.UseClip(2, new Point(920, 420));
            page.Undo!();
            if (page.Dirty() || graph.boxes.ContainsKey(2) || graph.clipBadges[2].Text != "＋ 添加")
                throw new InvalidOperationException("拖入片段后撤销应恢复整个状态图。");
            ((Button)graph.clipRows.Children[3]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!graph.boxes.ContainsKey(3) || graph.selected != 3 || graph.State.Nodes.Count != 2)
                throw new InvalidOperationException("点击片段未创建状态。");
        }
    }
}
