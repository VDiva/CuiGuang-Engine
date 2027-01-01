using System.ComponentModel;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CuiGuang.Player;

// One UI thread owns the HWND, the D3D immediate context and the game loop. The
// window procedure only queues input. Scripts never run inside a Win32 callback.
internal sealed partial class NativeWindow : IDisposable
{
    const uint Popup = 0x80000000, Fixed = 0x00CA0000, Resizable = 0x00CF0000;
    readonly string className = "CuiGuang-" + Guid.NewGuid().ToString("N");
    readonly nint instance = GetModuleHandleW(null);
    readonly WindowProc procedure;
    readonly uint style;
    readonly bool hidden;
    readonly List<Point> clicks = [];
    readonly StringBuilder text = new();
    readonly HashSet<string> pressed = new(StringComparer.OrdinalIgnoreCase);
    readonly byte[] keyboard = new byte[256];
    readonly bool[] tapped = new bool[256];
    Rect restore;
    bool maximized, fullscreen, toggleFullscreen, centered;
    Vector2 wheel;
    public nint Handle { get; private set; }
    public bool Closing { get; private set; }
    public bool Minimized => IsIconic(Handle);
    public bool Focused => !hidden && GetForegroundWindow() == Handle;
    public int Width { get; private set; }
    public int Height { get; private set; }
    public string Title { set => SetWindowTextW(Handle, value); }

    public static void EnableDpiAwareness()
    {
        try { SetProcessDpiAwarenessContext(-4); } // Per-monitor V2
        catch (EntryPointNotFoundException) { SetProcessDPIAware(); }
    }

    public NativeWindow(string title, int width, int height, bool resizable = false,
        bool hidden = false, bool fullscreen = false, int split = 0)
    {
        this.hidden = hidden;
        style = resizable ? Resizable : Fixed;
        procedure = Dispatch;
        WindowClass wc = new()
        {
            Procedure = Marshal.GetFunctionPointerForDelegate(procedure),
            Instance = instance, ClassName = className, Cursor = LoadCursorW(0, 32512),
            Icon = LoadIconW(instance, 32512), Background = 16 // COLOR_BTNFACE + 1
        };
        if (RegisterClassW(ref wc) == 0) throw new Win32Exception();
        try
        {
            Rect size = new() { Right = width, Bottom = height };
            if (!AdjustWindowRectEx(ref size, style, false, 0) ||
                !SystemParametersInfoW(48, 0, out var area, 0)) throw new Win32Exception();
            if (!hidden)
            {
                size.Right = size.Left + Math.Min(size.Width, split == 0 ? area.Width * 94 / 100 : area.Width / 2);
                size.Bottom = size.Top + Math.Min(size.Height, area.Height * 94 / 100);
            }
            int x = split < 0 ? area.Left : split > 0 ? area.Right - size.Width : area.Left + (area.Width - size.Width) / 2;
            int y = area.Top + (area.Height - size.Height) / 2;
            Handle = CreateWindowExW(0, className, title, style, x, y, size.Width, size.Height, 0, 0, instance, 0);
            if (Handle == 0) throw new Win32Exception();
            if (fullscreen && !hidden) ToggleFullscreen();
            UpdateSize();
        }
        catch { Dispose(); throw; }
    }

    public void Show()
    {
        if (!hidden) ShowWindow(Handle, 5);
    }

    public static void Message(string text, string title) => MessageBoxW(0, text, title, 0);

    void ToggleFullscreen()
    {
        if (!fullscreen)
        {
            MonitorInfo screen = new() { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(MonitorFromWindow(Handle, 2), ref screen)) return;
            maximized = IsZoomed(Handle);
            if (maximized) ShowWindow(Handle, 9);
            if (!GetWindowRect(Handle, out restore)) return;
            ApplyBounds(screen.Bounds, Popup);
        }
        else
        {
            ApplyBounds(restore, style);
            if (maximized) ShowWindow(Handle, 3);
        }
        fullscreen = !fullscreen;
    }

    void ApplyBounds(Rect bounds, uint flags)
    {
        SetWindowLongW(Handle, -16, unchecked((int)flags) | (IsWindowVisible(Handle) ? 0x10000000 : 0));
        if (!SetWindowPos(Handle, 0, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x34))
            throw new Win32Exception();
    }

    void UpdateSize()
    {
        if (!GetClientRect(Handle, out var bounds)) throw new Win32Exception();
        Width = bounds.Width;
        Height = bounds.Height;
    }

    nint Dispatch(nint hwnd, uint message, nint w, nint l)
    {
        switch (message)
        {
            case 0x0010: // WM_CLOSE. Release the swap chain before the actual HWND.
            case 0x0111 when (w & 0xffff) == 2: // Cancel button in the updater
                Closing = true;
                return 0;
            case 0x02e0 when !fullscreen: // WM_DPICHANGED
                var bounds = Marshal.PtrToStructure<Rect>(l);
                SetWindowPos(hwnd, 0, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x14);
                return 0;
            case 0x0020 when (l & 0xffff) == 1 && Focused && Input.CursorLocked:
                SetCursor(0);
                return 1;
            case 0x0100: // WM_KEYDOWN
            case 0x0104: // WM_SYSKEYDOWN. DefWindowProc still handles Alt+F4.
                if ((l & 0x40000000) == 0)
                {
                    if ((uint)w < 256) tapped[(int)w] = true;
                    if (w == 0x7A) toggleFullscreen = true; // F11
                }
                break;
            case 0x0102: // WM_CHAR includes committed IME input and keyboard layout mapping.
                if (w is 8 or >= 32 and <= 65535 && text.Length < 8192) text.Append((char)w);
                return 0;
            case 0x0201:
                tapped[1] = true;
                if (clicks.Count < 128) clicks.Add(new((short)l, (short)(l >> 16)));
                break;
            case 0x0204: tapped[2] = true; break;
            case 0x0207: tapped[4] = true; break;
            case 0x020A: wheel.Y += (short)(w >> 16) / 120f; return 0;
            case 0x020E: wheel.X += (short)(w >> 16) / 120f; return 0;
            case 0x0008: ResetInput(); break; // WM_KILLFOCUS
        }
        return DefWindowProcW(hwnd, message, w, l);
    }

    public void Pump(bool allowFullscreenSwitch)
    {
        while (PeekMessageW(out var message, 0, 0, 0, 1))
        {
            if (message.Id == 0x0012) { Closing = true; break; }
            TranslateMessage(ref message);
            DispatchMessageW(ref message);
        }
        if (allowFullscreenSwitch && toggleFullscreen && !hidden) ToggleFullscreen();
        toggleFullscreen = false;
        UpdateSize();
    }

    // Wait for the next frame deadline or input, whichever comes first.
    public static void Wait(int milliseconds) =>
        MsgWaitForMultipleObjectsEx(0, 0, (uint)Math.Max(1, milliseconds), 0x04ff, 4);

    SafeWaitHandle? frameTimer;
    bool timerUnavailable;
    double armedDeadline;

    // An integer millisecond timeout can slip past the next refresh on systems
    // with a coarse clock. Use a one-shot timer only for visible, capped games.
    // Input still wakes the message pump without restarting the frame budget.
    public unsafe void WaitForFrame(Stopwatch clock, double deadline)
    {
        if (!timerUnavailable)
        {
            const uint highResolution = 2, synchronizeAndModify = 0x100002;
            frameTimer ??= CreateWaitableTimerExW(0, 0, highResolution, synchronizeAndModify);
            double left = deadline - clock.Elapsed.TotalSeconds;
            if (left <= 0) return;
            long relative = -(long)Math.Ceiling(left * TimeSpan.TicksPerSecond);
            if (!frameTimer.IsInvalid && (armedDeadline == deadline ||
                SetWaitableTimer(frameTimer, in relative, 0, 0, 0, false)))
            {
                armedDeadline = deadline;
                nint handle = frameTimer.DangerousGetHandle();
                uint result = MsgWaitForMultipleObjectsEx(1, (nint)(&handle), (uint)(left * 1000) + 16, 0x04ff, 4);
                GC.KeepAlive(frameTimer);
                if (result == 1) return; // The timer remains armed while messages are dispatched.
                armedDeadline = 0;
                if (result != uint.MaxValue) return;
            }
            // Older Windows versions do not support CREATE_WAITABLE_TIMER_HIGH_RESOLUTION.
            timerUnavailable = true;
            frameTimer.Dispose();
            frameTimer = null;
        }
        double remaining = deadline - clock.Elapsed.TotalSeconds;
        if (remaining > 0) Wait((int)(remaining * 1000));
    }

    static readonly string?[] KeyNames = BuildKeyNames();
    static string?[] BuildKeyNames()
    {
        string?[] names = new string?[256];
        for (int i = 0; i < 26; ++i) names[65 + i] = ((char)(65 + i)).ToString();
        for (int i = 0; i < 10; ++i) { names[48 + i] = $"D{i}"; names[96 + i] = $"NumPad{i}"; }
        for (int i = 0; i < 24; ++i) names[112 + i] = $"F{i + 1}";
        names[1] = "Mouse0"; names[2] = "Mouse1"; names[4] = "Mouse2"; names[5] = "Mouse3"; names[6] = "Mouse4";
        names[8] = "Back"; names[9] = "Tab"; names[13] = "Return"; names[19] = "Pause"; names[20] = "CapsLock";
        names[27] = "Escape"; names[32] = "Space"; names[33] = "PageUp"; names[34] = "PageDown";
        names[35] = "End"; names[36] = "Home"; names[37] = "Left"; names[38] = "Up";
        names[39] = "Right"; names[40] = "Down"; names[45] = "Insert"; names[46] = "Delete";
        names[106] = "Multiply"; names[107] = "Add"; names[109] = "Subtract"; names[110] = "Decimal"; names[111] = "Divide";
        names[160] = "LeftShift"; names[161] = "RightShift"; names[162] = "LeftCtrl"; names[163] = "RightCtrl";
        names[164] = "LeftAlt"; names[165] = "RightAlt"; names[186] = "OemSemicolon"; names[187] = "OemPlus";
        names[188] = "OemComma"; names[189] = "OemMinus"; names[190] = "OemPeriod"; names[191] = "OemQuestion";
        names[192] = "OemTilde"; names[219] = "OemOpenBrackets"; names[220] = "OemPipe";
        names[221] = "OemCloseBrackets"; names[222] = "OemQuotes";
        return names;
    }

    void ResetInput()
    {
        clicks.Clear();
        Array.Clear(tapped);
        text.Clear();
        wheel = default;
        centered = false;
    }

    public bool CancelPressed => tapped[27];

    public void SampleInput(int renderWidth, int renderHeight, Action<Vector2> click)
    {
        if (!Focused || Minimized || Width == 0 || Height == 0)
        {
            Input.Sample([], Input.MousePosition, []);
            ResetInput();
            return;
        }
        Vector2 Pixel(Point p) => new(p.X * (float)renderWidth / Width, p.Y * (float)renderHeight / Height);
        pressed.Clear();
        if (!GetKeyboardState(keyboard)) Array.Clear(keyboard);
        for (int i = 0; i < keyboard.Length; ++i)
            if ((tapped[i] || (keyboard[i] & 128) != 0) && KeyNames[i] is { } name) pressed.Add(name);
        if (pressed.Contains("Return")) pressed.Add("Enter");

        GetCursorPos(out var point);
        ScreenToClient(Handle, ref point);
        var mouse = Pixel(point);
        var delta = Vector2.Zero;
        bool locked = Input.CursorLocked;
        if (locked)
        {
            Point center = new(Width / 2, Height / 2);
            if (centered) delta = mouse - Pixel(center);
            mouse = Pixel(center);
            if (ClientToScreen(Handle, ref center)) SetCursorPos(center.X, center.Y);
            SetCursor(0);
        }
        else if (centered) SetCursor(LoadCursorW(0, 32512));

        foreach (var p in clicks) click(locked ? mouse : Pixel(p));
        Input.PointerScrolled(wheel);
        Input.Sample(pressed, mouse);
        if (locked) Input.AddMouseDelta(delta - Input.MouseDelta);
        Core.UiInput.TextInput = text.ToString();
        ResetInput();
        centered = locked;
    }

    public void Dispose()
    {
        frameTimer?.Dispose();
        if (Handle != 0) DestroyWindow(Handle);
        Handle = 0;
        UnregisterClassW(className, instance);
        GC.KeepAlive(procedure);
    }
}
