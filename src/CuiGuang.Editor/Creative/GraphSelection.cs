using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class GraphPanel
{
    readonly HashSet<SurfaceNode> additional = [];
    readonly Dictionary<SurfaceComment, Border> frames = [];
    Border? marquee;
    Point selectionOrigin;
    SurfaceNode[] initialSelection = [];

    static bool ExtendSelection => (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
    bool IsPicked(SurfaceNode? node) => node != null && (node == selected || additional.Contains(node));
    SurfaceNode[] Selection() => graph.Nodes.Where(IsPicked).ToArray();

    void SelectNodes(IEnumerable<SurfaceNode> nodes)
    {
        var result = nodes.Distinct().ToArray();
        selected = result.FirstOrDefault();
        additional.UnionWith(result.Skip(1));
        linking = 0;
    }

    void ToggleNode(SurfaceNode node)
    {
        var nodes = Selection().ToList();
        if (!nodes.Remove(node)) nodes.Add(node);
        SelectNodes(nodes);
    }

    void BeginSelection(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource != viewport || dragging != null || panOrigin != null) return;
        if (linking != 0) { linking = 0; Rebuild(); return; }
        if (!viewport.CaptureMouse()) return;
        selectionOrigin = e.GetPosition(board);
        initialSelection = ExtendSelection ? Selection() : [];
        marquee = new Border
        {
            Background = B("#303EA6FF"), BorderBrush = B(Blue), BorderThickness = new(1 / zoom),
            IsHitTestVisible = false, Width = 0, Height = 0
        };
        At(board, marquee, selectionOrigin.X, selectionOrigin.Y);
        e.Handled = true;
    }

    void DragSelection(object sender, MouseEventArgs e)
    {
        if (marquee == null) return;
        var rect = new Rect(selectionOrigin, e.GetPosition(board));
        Canvas.SetLeft(marquee, rect.X); Canvas.SetTop(marquee, rect.Y);
        marquee.Width = rect.Width; marquee.Height = rect.Height;
    }

    void EndSelection(object sender, MouseButtonEventArgs e)
    {
        if (marquee == null) return;
        var rect = new Rect(selectionOrigin, e.GetPosition(board));
        SelectNodes(initialSelection.Concat(graph.Nodes.Where(n =>
            rect.IntersectsWith(new Rect(n.Position.X, n.Position.Y, CardWidth, NodeHeight(n))))));
        CancelSelection();
        viewport.ReleaseMouseCapture();
        details.ScrollToTop();
        Rebuild();
        e.Handled = true;
    }

    void CancelSelection()
    {
        if (marquee != null) board.Children.Remove(marquee);
        marquee = null;
        initialSelection = [];
    }

    void ShiftSelection(Vector2 delta)
    {
        var nodes = Selection();
        foreach (var n in nodes) delta = Vector2.Clamp(delta, new Vector2(-10000) - n.Position, new Vector2(10000) - n.Position);
        foreach (var n in nodes) MoveNode(n, n.Position + delta);
        UpdateCommentBounds();
        DrawMinimap();
    }

    // The in-app clipboard can carry sampled images between materials without putting image bytes in text history.
    sealed record NodeClip(WeakReference<SurfaceGraph>? Owner, SurfaceNode[] Nodes, SurfaceComment[] Comments);
    sealed record Transfer(SurfaceNode[] Nodes, SurfaceComment[] Comments);
    static NodeClip? clipboard;
    static string? lastCopiedText;
    const string NodeHeader = "CuiGuang.SurfaceNodes/1 ";
    NodeClip CopyNodes()
    {
        var nodes = Selection().Select(n => n.Copy()).ToArray();
        foreach (var node in nodes.Where(n => n.FunctionName != null))
            node.Expression = graph.Functions.FirstOrDefault(f => f.Name == node.FunctionName)?.Expression;
        var ids = nodes.Select(n => n.Id).ToHashSet();
        return new(new(graph), nodes, graph.Comments.Where(c => c.Members.All(ids.Contains)).ToArray());
    }

    void CopySelection()
    {
        if (selected == null) return;
        clipboard = CopyNodes();
        // Avoid allocating a multi-megabyte clipboard document for each high-resolution texture.
        bool localOnly = clipboard.Nodes.Sum(n => (long)(n.Texture?.StoredByteCount ?? 0)) > 1024 * 1024;
        lastCopiedText = NodeHeader + (localOnly ? "local-" + Guid.NewGuid().ToString("N")
            : Pack(new Transfer(clipboard.Nodes, clipboard.Comments)));
        try { Clipboard.SetText(lastCopiedText); }
        catch (System.Runtime.InteropServices.ExternalException) { lastCopiedText = null; localOnly = true; }
        Status($"已复制 {clipboard.Nodes.Length} 个节点。" + (localOnly
            ? "可在此窗口的其他材质中粘贴。" : "可在其他材质图中按 Ctrl+V 粘贴。"));
    }

    static NodeClip? DecodeClip(string text)
    {
        if (text.Length > 2 * 1024 * 1024 || !text.StartsWith(NodeHeader + "{", StringComparison.Ordinal)) return null;
        var packet = Unpack<Transfer>(text[NodeHeader.Length..]);
        if (packet?.Nodes is not { Length: > 0 and <= 64 } nodes || packet.Comments is not { Length: <= 64 } comments)
            return null;
        var ids = new HashSet<int>();
        if (nodes.Any(n => n == null || n.Id <= 0 || !ids.Add(n.Id) || !Enum.IsDefined(n.Kind) || n.Texture?.Valid == false ||
            n.Parameter is { } name && (name.Length > 64 || string.IsNullOrWhiteSpace(name) ||
                n.Kind is not (SurfaceNodeKind.Color or SurfaceNodeKind.Scalar)) ||
            !(Math.Abs(n.Position.X) <= 10000 && Math.Abs(n.Position.Y) <= 10000) ||
            !float.IsFinite(n.UVScale.LengthSquared()) || !float.IsFinite(n.UVOffset.LengthSquared()) ||
            n.Rgb > 0xFFFFFF || n.HeaderColor > 0xFFFFFF || n.Expression?.Length > 512 || n.Control is { Valid: false } ||
            n.FunctionName?.Length > 64 || n.Texture is { Name: null })) return null;
        var framed = new HashSet<int>();
        if (comments.Any(c => c == null || string.IsNullOrWhiteSpace(c.Text) || c.Text.Length > 120 || c.Color > 0xFFFFFF ||
            c.Members is not { Length: > 0 and <= 64 } || c.Members.Any(id => !ids.Contains(id) || !framed.Add(id)))) return null;
        return new(null, nodes, comments);
    }

    void PasteSelection()
    {
        NodeClip? copied;
        try
        {
            var text = Clipboard.GetText();
            copied = clipboard != null && (lastCopiedText == null || text == lastCopiedText) ? clipboard : DecodeClip(text);
        }
        catch (System.Runtime.InteropServices.ExternalException) { copied = clipboard; }
        catch (System.Text.Json.JsonException) { copied = null; }
        if (copied == null) { Error("剪贴板中没有可用的材质节点。"); return; }
        PasteNodes(copied, true);
    }

    void PasteNodes(NodeClip? data, bool atCursor)
    {
        if (data == null || data.Nodes.Length == 0) return;
        if (graph.Nodes.Count + data.Nodes.Length > 64) { Error("粘贴后超过每槽 64 个节点的限制。"); return; }
        bool same = data.Owner != null && data.Owner.TryGetTarget(out var owner) && owner == graph;
        var used = graph.Nodes.Select(n => n.Id).ToHashSet();
        var free = Enumerable.Range(1, 64).Where(id => !used.Contains(id));
        var ids = data.Nodes.Zip(free, (node, id) => (node.Id, id)).ToDictionary(p => p.Id, p => p.id);
        int Remap(int id) => ids.GetValueOrDefault(id, same && used.Contains(id) ? id : 0);
        var min = data.Nodes.Select(n => n.Position).Aggregate(Vector2.Min);
        var max = data.Nodes.Select(n => n.Position).Aggregate(Vector2.Max);
        var delta = new Vector2(0, max.Y - min.Y + CardHeight + 52);
        if (atCursor && viewport.IsMouseOver)
        {
            var p = Mouse.GetPosition(board);
            delta = new Vector2((float)p.X, (float)p.Y) - min;
        }
        delta = Vector2.Clamp(delta, new Vector2(-10000) - min, new Vector2(10000) - max);
        var added = new List<SurfaceNode>();
        foreach (var original in data.Nodes)
        {
            var copy = original.Copy();
            if (copy.FunctionName != null)
            {
                if (graph.Functions.Any(f => f.Name == copy.FunctionName && (same || f.Expression == copy.Expression)))
                    copy.Expression = null;
                else { copy.FunctionName = null; copy.Kind = SurfaceNodeKind.Custom; }
            }
            copy.Id = ids[original.Id];
            copy.A = Remap(original.A); copy.B = Remap(original.B); copy.Mask = Remap(original.Mask);
            copy.Position += delta;
            if (copy.Parameter != null && graph.Nodes.Any(n => n.Parameter == copy.Parameter)) copy.Parameter = null;
            added.Add(copy);
        }
        graph.Nodes.AddRange(added);
        graph.Comments.AddRange(data.Comments.Select(c => c with { Members = c.Members.Select(Remap).ToArray() }));
        SelectNodes(added);
        Update();
        if (!atCursor || !viewport.IsMouseOver) FitGraph();
    }

    Rect CommentBounds(SurfaceComment comment)
    {
        var bounds = Rect.Empty;
        foreach (var n in graph.Nodes.Where(n => comment.Members.Contains(n.Id)))
            bounds.Union(new Rect(n.Position.X, n.Position.Y, CardWidth, NodeHeight(n)));
        return bounds.IsEmpty ? bounds : new Rect(bounds.Left - 13, bounds.Top - 39, bounds.Width + 26, bounds.Height + 52);
    }

    void UpdateCommentBounds()
    {
        foreach (var (comment, frame) in frames)
        {
            var rect = CommentBounds(comment);
            if (rect.IsEmpty) continue;
            Canvas.SetLeft(frame, rect.X); Canvas.SetTop(frame, rect.Y);
            frame.Width = rect.Width; frame.Height = rect.Height;
        }
    }

    void DrawComments()
    {
        frames.Clear();
        foreach (var comment in graph.Comments)
        {
            var text = Text(comment.Text, "#A9E3D9", 13, true);
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            var header = Box(text.Margin(10, 0), $"#{comment.Color ?? 0x27413Fu:X6}", 27);
            header.ToolTip = comment.Text + "\n拖动标题移动整组，选中后可修改注释。";
            header.VerticalAlignment = VerticalAlignment.Top;
            header.Cursor = Cursors.SizeAll;
            header.MouseLeftButtonDown += (_, e) =>
            {
                SelectNodes(graph.Nodes.Where(n => comment.Members.Contains(n.Id)));
                if (selected == null) return;
                var p = e.GetPosition(board);
                grip = new Vector2((float)p.X, (float)p.Y) - selected.Position;
                if (board.CaptureMouse()) dragging = selected;
                Rebuild();
                e.Handled = true;
            };
            var frame = new Border { Child = header, BorderBrush = B($"#{comment.Color ?? 0x527C75u:X6}"), BorderThickness = new(1), CornerRadius = new(5) };
            frames[comment] = frame;
            board.Children.Add(frame);
        }
        UpdateCommentBounds();
    }

    void MakeComment()
    {
        if (selected == null) { Status("先框选节点，再按 C 添加注释。"); return; }
        var ids = Selection().Select(n => n.Id).ToArray();
        graph.Unframe(ids);
        graph.Comments.Add(new("注释 " + (graph.Comments.Count + 1), ids));
        changed.Add(slot);
        Checkpoint();
        Rebuild();
        details.ScrollToTop();
        commentEditor?.Focus();
    }

    TextBox? commentEditor;
    void SelectionTools()
    {
        commentEditor = null;
        if (selected == null) return;
        var comment = graph.Comments.FirstOrDefault(c => c.Members.Contains(selected.Id) &&
            additional.All(n => c.Members.Contains(n.Id)));
        if (additional.Count == 0 && comment == null) return;
        var fields = Group("选择和注释");
        if (additional.Count > 0)
        {
            context.Text = $"已选 {additional.Count + 1} 个节点";
            NodeAppearance(fields);
            fields.Children.Add(Row(
                Btn("复制", "保留组内连线复制到下方    Ctrl+D", Duplicate),
                Btn("删除", "删除所选节点    Del", Remove),
                Btn("添加注释", "为所选节点添加注释框    C", MakeComment)));
        }
        if (comment == null) return;
        Property(fields, "分组颜色", HeaderPalette(value =>
        {
            graph.Comments[graph.Comments.IndexOf(comment)] = comment with { Color = value };
            LayoutChanged();
        }));
        commentEditor = Entry(comment.Text, text =>
        {
            if (string.IsNullOrWhiteSpace(text)) { Rebuild(); return; }
            int index = graph.Comments.IndexOf(comment);
            if (index < 0) return;
            graph.Comments[index] = comment with { Text = text.Trim() };
            changed.Add(slot);
            Checkpoint();
            Rebuild();
        });
        commentEditor.MaxLength = 120;
        Property(fields, "注释", commentEditor, Tool("close", "移除注释框，保留所有节点", () =>
        {
            graph.Comments.Remove(comment);
            changed.Add(slot);
            Checkpoint();
            Rebuild();
        }, 24));
    }
}
