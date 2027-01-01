using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

/// <summary>Document history contains only editable source, never scene objects or texture buffers.</summary>
abstract class CreativePanel : DockPanel, IDisposable
{
    public string Title { get; }
    protected const string Cyan = "#56D7C5", Ink = "#16191F", Slate = "#343B46";
    protected readonly StackPanel Tools = Row(), Inspector = new();
    protected readonly Grid Stage = new() { Background = B(Ink), ClipToBounds = true };
    protected readonly TextBlock Hint = Text("", Soft, 11.5);
    protected readonly TextBlock Document = Text("", Fg, 13, true);
    protected readonly string Guidance;
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };
    readonly List<string> past = [], future = [];
    internal (string[] Past,string[] Future) EditHistory()
    {
        CommitInput();
        static string Caption(string json)
        {
            // Inspect just the document structure, never deserialize texture data.
            try
            {
                using var doc=JsonDocument.Parse(json);
                var obj=doc.RootElement;
                if(obj.ValueKind==JsonValueKind.Object)
                {
                    if(obj.TryGetProperty("Changes",out var graphs)&&graphs.ValueKind==JsonValueKind.Object)
                    {
                        var first=graphs.EnumerateObject().FirstOrDefault();
                        if(first.Value.ValueKind==JsonValueKind.Undefined)return "初始状态";
                        obj=first.Value;
                    }
                    if(obj.ValueKind==JsonValueKind.Object && obj.TryGetProperty("Nodes",out var nodes))
                    {
                        var n=nodes.GetArrayLength();
                        string rough=obj.TryGetProperty("Roughness",out var f)?$" · 粗糙度 {f.GetSingle():0.##}":"";
                        return $"{n} 个节点"+rough;
                    }
                }
            }
            catch(JsonException){}
            return $"材质状态 · {json.Length/1024f:0.#} KiB";
        }
        return (past.Select(Caption).ToArray(),future.Select(Caption).ToArray());
    }
    string? currentSource, savedSource;
    TextBox? input;
    string? beforeInput;

    protected CreativePanel(string title, string icon, string guidance, bool customLayout = false)
    {
        Title = title; Guidance = guidance;
        if (!customLayout)
        {
            var header = Box(Docked(Row(Caption(icon, title, Accent), Line()), null, Document).Margin(16), Header, 45);
            SetDock(header, Dock.Top); Children.Add(header);
        }
        var footer = Box(Hint.Margin(customLayout ? 12 : 14), customLayout ? Bg : "#1D2026", customLayout ? 26 : 33);
        SetDock(footer, Dock.Bottom); Children.Add(footer);
        if (!customLayout)
        {
            var side = Box(Scroll(Inspector.Margin(13, 6)), "#252931");
            side.Width = 242;
            SetDock(side, Dock.Right); Children.Add(side);
            var toolbar = new ScrollViewer { Content = Tools.Margin(10), HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
            Children.Add(Below(Box(toolbar, "#20242C", 48), Stage));
        }
        Status();
    }

    protected static string Pack<T>(T value) => JsonSerializer.Serialize(value, Json);
    protected static T Unpack<T>(string value) => JsonSerializer.Deserialize<T>(value, Json)!;
    protected abstract string Snapshot();
    protected abstract void Restore(string state);
    protected abstract void SaveFile(string path);
    internal void SaveDraft(string path) => SaveFile(path);
    public virtual Action Prepare() => throw new InvalidOperationException("此文档需要保存为资源。");
    public abstract void Exercise();
    public virtual void Dispose() { }

    public EditorPage Page(Action<Action>? apply = null)
    {
        savedSource = currentSource = Snapshot();
        bool Dirty() => currentSource != savedSource || input != null && input.Text != beforeInput;
        void Save(string path)
        {
            CommitInput();
            if (path.Length != 0) SaveFile(path);
            else if (apply != null) apply(Prepare());
            else throw new InvalidOperationException("请指定资源保存路径。");
            savedSource = currentSource = Snapshot();
        }
        return new(this, Dirty, Save, Dispose, () => History(past, future), () => History(future, past));
    }

    protected void Checkpoint()
    {
        if (currentSource == null) return;
        string next = Snapshot();
        if (currentSource == next) return;
        if (past.Count >= 64) past.RemoveAt(0);
        past.Add(currentSource);
        future.Clear();
        currentSource = next;
    }

    void CommitInput()
    {
        if (input != null) Keyboard.ClearFocus();
        Checkpoint();
    }

    void History(List<string> source, List<string> destination)
    {
        CommitInput();
        if (source.Count == 0) return;
        destination.Add(currentSource!);
        currentSource = source[^1];
        source.RemoveAt(source.Count - 1);
        Restore(currentSource);
    }

    protected void Status(string? caption = null)
    {
        Hint.Text = caption ?? Guidance; Hint.Foreground = B(Soft);
        Hint.ToolTip = Hint.Text;
    }
    public void Error(string message)
    {
        Hint.Text = message; Hint.Foreground = B("#FFA584"); Hint.ToolTip = message;
    }
    protected static void At(Canvas canvas, FrameworkElement el, double x, double y)
    {
        Canvas.SetLeft(el, x); Canvas.SetTop(el, y); canvas.Children.Add(el);
    }
    protected static void Stroke(Canvas c, double x1, double y1, double x2, double y2, string color, double width = 1)
        => c.Children.Add(new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = B(color),
            StrokeThickness = width, IsHitTestVisible = false });

    protected static void GridLines(Canvas c, double step = 24)
    {
        for (double x = 0; x <= c.Width; x += step) Stroke(c, x, 0, x, c.Height, "#222831");
        for (double y = 0; y <= c.Height; y += step) Stroke(c, 0, y, c.Width, y, "#222831");
    }

    protected void Section(string title) => Inspector.Children.Add(Text(title, Cyan, 12, true).Margin(0, 13, 0, 6));
    protected void Field(string caption, FrameworkElement input)
    {
        var label = Text(caption, Soft, 11.8); label.Width = 72;
        Inspector.Children.Add(Docked(label, null, input).Margin(0, 3));
    }

    protected static string F(float n) => n.ToString("0.###", CultureInfo.InvariantCulture);
    protected FrameworkElement ColorEntry(string value, bool alpha, Action<string> commit, Action<string>? preview = null)
    {
        return ColorPicker.Field(value, alpha, commit, preview, box =>
        {
            box.GotKeyboardFocus += (_, _) => { input = box; beforeInput = box.Text; };
            box.LostKeyboardFocus += (_, _) => { if (input == box) input = null; };
        });
    }

    protected TextBox Entry(string value, Action<string> accept)
    {
        var box = new TextBox { Text = value };
        box.GotKeyboardFocus += (_, _) => { input = box; beforeInput = box.Text; box.SelectAll(); };
        box.LostKeyboardFocus += (_, _) =>
        {
            if (input != box) return;
            input = null;
            if (beforeInput != box.Text) { accept(box.Text); Checkpoint(); }
        };
        box.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Keyboard.ClearFocus(); } };
        return box;
    }
    protected TextBox Number(float value, Action<float> accept, float min = -1000000, float max = 1000000)
    {
        TextBox? field = null;
        field = Entry(F(value), text =>
        {
            if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float n) && float.IsFinite(n))
            {
                value = Math.Clamp(n, min, max);
                field!.Text = F(value); accept(value);
            }
            else field!.Text = F(value);
        });
        return field;
    }

    protected Button Choice(string[] items, int index, Action<int> accept, double width = double.NaN)
    {
        var button = Btn("", "", () => { }, width);
        void SetLabel(int i)
        {
            button.Content = Docked(null, Icon("down", Soft, 14), Text(i >= 0 && i < items.Length ? items[i] : "请选择", Fg, 11.8));
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        }
        SetLabel(index); button.Background = B(Slate);
        button.Click += (_, _) => Menu(button, items.Select((label, i) =>
            (label, "", (Action)(() => { SetLabel(i); accept(i); Checkpoint(); }))).ToArray());
        return button;
    }

    protected static SolidColorBrush ColorBrush(string text)
    {
        if (text.StartsWith('#') && text.Length is 7 or 9 && uint.TryParse(text.AsSpan(1), NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out var rgb))
            return new(Color.FromArgb(text.Length == 7 ? (byte)255 : (byte)(rgb >> 24), (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        return new(Colors.White);
    }

    protected Button Toggle(string text, bool active, Action<bool> changed)
    {
        var button = Btn("", "", () => { });
        void Redraw()
        {
            button.Content = Row(Icon(active ? "check" : "plus", active ? Cyan : Muted, 14), Text(text, active ? Fg : Soft, 12).Margin(6));
            button.Background = B(active ? "#263E40" : Slate);
        }
        button.Click += (_, _) => { active = !active; Redraw(); changed(active); Checkpoint(); };
        Redraw(); return button;
    }
}
