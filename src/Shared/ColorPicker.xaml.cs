using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace CuiGuang.Editor;

/// <summary>Scene colors use alpha first. RGB-only properties never acquire an alpha channel.</summary>
internal sealed partial class ColorPicker : Window
{
    readonly Color original;
    readonly bool alpha, explicitAlpha;
    readonly List<(TextBlock Label, Slider Slider, TextBox Number)> channels = [];
    readonly DispatcherTimer previewTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    Color current;
    double hue, saturation, brightness;
    bool hsv, syncing, sampling;
    Action<string>? preview;

    internal static bool TryParse(string text, bool alpha, out Color color)
    {
        color = Colors.White;
        var raw = text.AsSpan().Trim();
        if (raw.StartsWith("#")) raw = raw[1..];
        if (raw.Length is not (3 or 6) && !(alpha && raw.Length is 4 or 8) ||
            !uint.TryParse(raw, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint n)) return false;
        int shift = raw.Length < 5 ? 4 : 8;
        byte Channel(int i) => (byte)(((n >> (i * shift)) & (shift == 4 ? 15u : 255u)) * (shift == 4 ? 17 : 1));
        color = Color.FromArgb(raw.Length is 4 or 8 ? Channel(3) : (byte)255, Channel(2), Channel(1), Channel(0));
        return true;
    }

    static byte Byte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
    static string Hex(Color c, bool alpha) => alpha ? $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    internal static string Hex(Vector4 color, bool alpha) =>
        Hex(Color.FromArgb(Byte(color.W), Byte(color.X), Byte(color.Y), Byte(color.Z)), alpha);
    internal string Value => Hex(current, alpha && (explicitAlpha || current.A != 255));

    static readonly Brush Checker = Checks();
    static Brush Checks()
    {
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            dc.DrawRectangle(Brushes.LightGray, null, new Rect(0, 0, 10, 10));
            dc.DrawRectangle(Brushes.Gray, null, new Rect(0, 0, 5, 5));
            dc.DrawRectangle(Brushes.Gray, null, new Rect(5, 5, 5, 5));
        }
        var brush = new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 10, 10)
        };
        brush.Freeze();
        return brush;
    }

    static void Paint(Border box, Color color)
    {
        box.Background = Checker;
        if (box.Child is not Border ink) box.Child = ink = new Border();
        ink.Background = new SolidColorBrush(color);
    }

    internal static string? Pick(FrameworkElement anchor, string initial, bool alpha, Action<string>? preview = null)
    {
        var picker = new ColorPicker(initial, alpha) { Owner = GetWindow(anchor) };
        bool shown = false;
        if (preview != null) picker.preview = hex => { shown = true; preview(hex); };
        try { return picker.ShowDialog() == true ? picker.Value : null; }
        // Restore before the caller records undo, including when the title-bar close button was used.
        finally { if (shown) preview!(initial); }
    }

    // The swatch and the text box share a commit path, so a drag produces just one undo entry.
    internal static FrameworkElement Field(string initial, bool alpha, Action<string> commit,
        Action<string>? preview = null, Action<TextBox>? trackInput = null)
    {
        var text = new TextBox { Text = initial, Height = 24, Width = alpha ? 90 : 76, FontSize = 12,
            ToolTip = alpha ? "输入 #RRGGBB 或 #AARRGGBB" : "输入 #RRGGBB" };
        var chip = new Border { Cursor = Cursors.Hand, MinWidth = 22, Height = 21, Margin = new(0, 0, 5, 0),
            BorderThickness = new(1), BorderBrush = Brushes.DimGray, ToolTip = "单击调色" };
        TryParse(initial, alpha, out var color);
        Paint(chip, color);
        void Apply(string value)
        {
            if (!TryParse(value, alpha, out var next)) { text.Text = initial; return; }
            text.Text = Hex(next, alpha && (value.Trim().TrimStart('#').Length is 4 or 8));
            if (next == color && TryParse(initial, alpha, out _)) { text.Text = initial; return; }
            Paint(chip, next);
            initial = text.Text;
            color = next;
            commit(initial);
        }
        trackInput?.Invoke(text);
        text.GotKeyboardFocus += (_, _) => text.Dispatcher.BeginInvoke(text.SelectAll);
        text.LostKeyboardFocus += (_, _) => { if (text.Text != initial) Apply(text.Text); };
        text.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) text.Text = initial;
            else if (e.Key != Key.Enter) return;
            e.Handled = true;
            Keyboard.ClearFocus();
        };
        chip.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (text.IsKeyboardFocusWithin) Keyboard.ClearFocus();
            if (Pick(chip, initial, alpha, preview) is { } value) Apply(value);
        };
        var row = new DockPanel();
        DockPanel.SetDock(text, Dock.Right);
        row.Children.Add(text);
        row.Children.Add(chip);
        return row;
    }

    internal ColorPicker(string initial, bool alpha, Action<string>? onPreview = null)
    {
        InitializeComponent();
        this.alpha = alpha;
        explicitAlpha = alpha && initial.Trim().TrimStart('#').Length is 4 or 8;
        TryParse(initial, alpha, out original);
        Paint(Original, original);
        Original.MouseLeftButtonDown += (_, _) => SetRgb(original);
        HueBar.Background = Spectrum(true);
        Drag(Square, p => SetHsv(hue, p.X, 1 - p.Y));
        Drag(HueBar, p => SetHsv(p.Y * 360, saturation, brightness));
        Square.SizeChanged += (_, _) => Markers();
        RgbMode.Click += (_, _) => { hsv = false; Sync(); };
        HsvMode.Click += (_, _) => { hsv = true; Sync(); };
        for (int i = 0; i < (alpha ? 4 : 3); i++) AddChannel(i);
        HexBox.ToolTip = alpha ? "#RRGGBB 或 #AARRGGBB" : "#RRGGBB";
        HexBox.TextChanged += (_, _) =>
        {
            if (syncing) return;
            var text = HexBox.Text.Trim();
            bool ok = TryParse(text, alpha, out var color) && text.TrimStart('#').Length >= 6;
            Validate(HexBox, ok);
            if (ok) SetRgb(color, HexBox);
        };
        foreach (var rgb in new[] { "FFFFFF", "A5A5A5", "151515", "EA5256", "FF9748", "FFD04D",
                     "84D65B", "38CCAE", "57C5F7", "4276EF", "A077F6", "F377AF" })
        {
            TryParse(rgb, false, out var ink);
            var button = new Button { Background = new SolidColorBrush(ink), ToolTip = "#" + rgb,
                Height = 21, Margin = new(2, 0, 2, 0) };
            button.Click += (_, _) => SetRgb(ink with { A = current.A });
            Palette.Children.Add(button);
        }
        Dropper.Click += (_, _) => StartSampling();
        Accept.Click += (_, _) => DialogResult = true;
        var lastPreview = original;
        previewTimer.Tick += (_, _) =>
        {
            previewTimer.Stop();
            if (current == lastPreview) return;
            lastPreview = current;
            preview?.Invoke(Value);
        };
        Closed += (_, _) => { StopSampling(); previewTimer.Stop(); };
        SetRgb(original);
        preview = onPreview;
    }

    void Validate(TextBox box, bool ok)
    {
        box.Foreground = ok ? Brushes.White : Brushes.Salmon;
        Accept.IsEnabled = ok && !sampling;
    }

    static void Drag(FrameworkElement target, Action<Point> move)
    {
        void Update(MouseEventArgs e)
        {
            var p = e.GetPosition(target);
            move(new(Math.Clamp(p.X / target.ActualWidth, 0, 1), Math.Clamp(p.Y / target.ActualHeight, 0, 1)));
        }
        target.PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (target.Focusable) target.Focus();
            target.CaptureMouse();
            Update(e);
        };
        target.MouseMove += (_, e) => { if (target.IsMouseCaptured) Update(e); };
        target.MouseLeftButtonUp += (_, e) => { target.ReleaseMouseCapture(); e.Handled = true; };
    }

    void AddChannel(int index)
    {
        var row = new DockPanel { Height = 31 };
        var label = new TextBlock { Width = 22, VerticalAlignment = VerticalAlignment.Center };
        var slider = new Slider();
        var number = new TextBox { Width = 48, Margin = new(8, 0, 0, 0) };
        row.Children.Add(label);
        DockPanel.SetDock(number, Dock.Right);
        row.Children.Add(number);
        var track = new Grid();
        if (index == 3) track.Children.Add(new Border { Background = Checker, Margin = new(4, 0, 4, 0), Height = 14 });
        track.Children.Add(slider);
        row.Children.Add(track);
        Channels.Children.Add(row);
        channels.Add((label, slider, number));
        // Drag anywhere along a color ramp. The thumb center travels between the two 4 px insets.
        Drag(slider, point => slider.Value = Math.Round(slider.Maximum *
            Math.Clamp((point.X * slider.ActualWidth - 4) / Math.Max(1, slider.ActualWidth - 8), 0, 1)));
        slider.ValueChanged += (_, _) => { if (!syncing) Change(index, (int)slider.Value, null); };
        number.TextChanged += (_, _) =>
        {
            if (syncing) return;
            bool ok = int.TryParse(number.Text, out int n) && n >= 0 && n <= slider.Maximum;
            Validate(number, ok);
            if (ok) Change(index, n, number);
        };
    }

    static Color Channel(Color c, int index, byte value) => index switch
    {
        0 => c with { R = value }, 1 => c with { G = value }, 2 => c with { B = value }, _ => c with { A = value }
    };

    void Change(int index, int n, TextBox? source)
    {
        if (index == 3) { current.A = (byte)n; Sync(source); }
        else if (!hsv) SetRgb(Channel(current, index, (byte)n), source);
        else SetHsv(index == 0 ? n : hue, index == 1 ? n / 100d : saturation, index == 2 ? n / 100d : brightness, source);
    }

    void SetRgb(Color color, TextBox? source = null)
    {
        current = color;
        double r = color.R, g = color.G, b = color.B;
        double max = Math.Max(r, Math.Max(g, b)), diff = max - Math.Min(r, Math.Min(g, b));
        brightness = max / 255;
        // Keep the chosen hue on gray and keep saturation at black.
        if (max != 0) saturation = diff / max;
        if (diff != 0)
            hue = (360 + 60 * (max == r ? (g - b) / diff : max == g ? (b - r) / diff + 2 : (r - g) / diff + 4)) % 360;
        Sync(source);
    }

    static Color Hsv(double h, double s, double v)
    {
        double part = h / 60, x = v * s * (1 - Math.Abs(part % 2 - 1)), c = v * s, m = v - c;
        var (r, g, b) = ((int)part % 6) switch
        {
            0 => (c, x, 0d), 1 => (x, c, 0d), 2 => (0d, c, x),
            3 => (0d, x, c), 4 => (x, 0d, c), _ => (c, 0d, x)
        };
        return Color.FromRgb(Byte(r + m), Byte(g + m), Byte(b + m));
    }

    void SetHsv(double h, double s, double v, TextBox? source = null)
    {
        (hue, saturation, brightness) = (h, s, v);
        current = Hsv(h, s, v) with { A = current.A };
        Sync(source);
    }

    static LinearGradientBrush Spectrum(bool vertical)
    {
        var brush = new LinearGradientBrush { EndPoint = vertical ? new(0, 1) : new(1, 0) };
        for (int i = 0; i <= 6; i++) brush.GradientStops.Add(new(Hsv(i * 60, 1, 1), i / 6d));
        brush.Freeze();
        return brush;
    }

    void Markers()
    {
        Canvas.SetLeft(CursorRing, saturation * Square.ActualWidth - 7);
        Canvas.SetTop(CursorRing, (1 - brightness) * Square.ActualHeight - 7);
        Canvas.SetTop(HueMarker, hue / 360 * HueBar.ActualHeight - 3.5);
    }

    void Sync(TextBox? source = null)
    {
        syncing = true;
        Paint(Sample, current);
        Square.Background = new SolidColorBrush(Hsv(hue, 1, 1));
        Markers();
        if (source != HexBox) HexBox.Text = Value;
        Validate(HexBox, true);
        var active = new SolidColorBrush(Color.FromRgb(34, 85, 137));
        RgbMode.Background = hsv ? Brushes.Transparent : active;
        HsvMode.Background = hsv ? active : Brushes.Transparent;
        Guide.Text = sampling ? "单击取色，Esc 取消" : alpha ? "#RRGGBB 或 #AARRGGBB" : "#RRGGBB";
        var solid = current with { A = 255 };
        for (int i = 0; i < channels.Count; i++)
        {
            var (label, slider, number) = channels[i];
            label.Text = (hsv ? "HSVA" : "RGBA")[i].ToString();
            AutomationProperties.SetName(number, label.Text);
            slider.Maximum = hsv && i < 3 ? i == 0 ? 360 : 100 : 255;
            slider.Value = Math.Round((hsv, i) switch
            {
                (_, 3) => current.A, (true, 0) => hue, (true, 1) => saturation * 100, (true, 2) => brightness * 100,
                (_, 0) => current.R, (_, 1) => current.G, _ => current.B
            });
            if (source != number) number.Text = slider.Value.ToString("0", CultureInfo.InvariantCulture);
            Validate(number, true);
            slider.Background = (hsv, i) switch
            {
                (true, 0) => Spectrum(false),
                (true, 1) => new LinearGradientBrush(Hsv(hue, 0, brightness), Hsv(hue, 1, brightness), 0),
                (true, 2) => new LinearGradientBrush(Colors.Black, Hsv(hue, saturation, 1), 0),
                _ => new LinearGradientBrush(Channel(solid, i, 0), Channel(solid, i, 255), 0)
            };
        }
        syncing = false;
        if (preview != null && !previewTimer.IsEnabled) previewTimer.Start();
    }

    [DllImport("user32.dll")] static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll")] static extern uint GetPixel(nint dc, int x, int y);

    void StartSampling()
    {
        if (!CaptureMouse()) return;
        sampling = true;
        Cursor = Cursors.Cross;
        Guide.Text = "单击取色，Esc 取消";
        Accept.IsEnabled = false;
    }

    void StopSampling()
    {
        if (!sampling) return;
        sampling = false;
        Cursor = null;
        ReleaseMouseCapture();
        Sync();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (e.OriginalSource == this) StopSampling();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (sampling && e.Key == Key.Escape) { e.Handled = true; StopSampling(); }
        else base.OnPreviewKeyDown(e);
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        if (!sampling) { base.OnPreviewMouseDown(e); return; }
        e.Handled = true;
        var p = PointToScreen(e.GetPosition(this));
        StopSampling();
        if (e.ChangedButton != MouseButton.Left) return;
        nint dc = GetDC(0);
        if (dc == 0) return;
        try
        {
            uint rgb = GetPixel(dc, (int)p.X, (int)p.Y);
            if (rgb != uint.MaxValue)
                SetRgb(Color.FromArgb(current.A, (byte)rgb, (byte)(rgb >> 8), (byte)(rgb >> 16)));
        }
        finally { ReleaseDC(0, dc); }
    }
}
