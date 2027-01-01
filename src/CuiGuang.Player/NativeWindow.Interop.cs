using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CuiGuang.Player;

internal sealed partial class NativeWindow
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WindowClass
    {
        public uint Style;
        public nint Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background, Menu;
        public string ClassName;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Point(int x, int y) { public int X = x, Y = y; }
    [StructLayout(LayoutKind.Sequential)]
    struct Rect
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public Rect Bounds, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)]
    struct MessageData
    {
        public nint Window;
        public uint Id;
        public nint WParam, LParam;
        public uint Time;
        public Point Position;
        public uint Private;
    }
    delegate nint WindowProc(nint hwnd, uint message, nint wParam, nint lParam);
    const string User = "user32.dll";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string? name);
    [DllImport(User)] static extern bool SetProcessDpiAwarenessContext(nint context);
    [DllImport(User)] static extern bool SetProcessDPIAware();
    [DllImport(User, SetLastError = true)] static extern ushort RegisterClassW(ref WindowClass windowClass);
    [DllImport(User, CharSet = CharSet.Unicode)] static extern bool UnregisterClassW(string name, nint instance);
    [DllImport(User, CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern nint CreateWindowExW(uint extendedStyle, string name, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport(User)] static extern bool DestroyWindow(nint hwnd);
    [DllImport(User, CharSet = CharSet.Unicode)] static extern int MessageBoxW(nint hwnd, string text, string title, uint flags);
    [DllImport(User)] static extern bool ShowWindow(nint hwnd, int show);
    [DllImport(User, CharSet = CharSet.Unicode)] internal static extern bool SetWindowTextW(nint hwnd, string title);
    [DllImport(User)] static extern int SetWindowLongW(nint hwnd, int index, int value);
    [DllImport(User, SetLastError = true)] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport(User, SetLastError = true)] static extern bool AdjustWindowRectEx(ref Rect rect, uint style, bool menu, uint extendedStyle);
    [DllImport(User, SetLastError = true)] static extern bool GetClientRect(nint hwnd, out Rect rect);
    [DllImport(User)] static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport(User)] static extern bool IsWindowVisible(nint hwnd);
    [DllImport(User)] static extern bool IsIconic(nint hwnd);
    [DllImport(User)] static extern bool IsZoomed(nint hwnd);
    [DllImport(User)] static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport(User)] static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport(User, SetLastError = true)] static extern bool SystemParametersInfoW(uint action, uint param, out Rect rect, uint flags);
    [DllImport(User)] static extern nint LoadIconW(nint instance, nint name);
    [DllImport(User)] static extern nint LoadCursorW(nint instance, nint name);
    [DllImport(User)] static extern nint SetCursor(nint cursor);
    [DllImport(User)] static extern bool GetCursorPos(out Point point);
    [DllImport(User)] static extern bool SetCursorPos(int x, int y);
    [DllImport(User)] static extern bool ScreenToClient(nint window, ref Point point);
    [DllImport(User)] static extern bool ClientToScreen(nint window, ref Point point);
    [DllImport(User)] static extern nint GetForegroundWindow();
    [DllImport(User)] static extern bool GetKeyboardState([Out] byte[] states);
    [DllImport(User)] static extern nint DefWindowProcW(nint hwnd, uint message, nint w, nint l);
    [DllImport(User)] static extern bool PeekMessageW(out MessageData msg, nint hwnd, uint min, uint max, uint remove);
    [DllImport(User)] static extern bool TranslateMessage(ref MessageData msg);
    [DllImport(User)] static extern nint DispatchMessageW(ref MessageData msg);
    [DllImport(User)] static extern uint MsgWaitForMultipleObjectsEx(uint count, nint handles, uint timeout, uint wake, uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern bool SetWaitableTimer(SafeWaitHandle timer, in long dueTime, int period,
        nint completionRoutine, nint argument, bool resume);
    [DllImport(User)] internal static extern nint SendMessageW(nint hwnd, uint message, nint w, nint l);
    [DllImport(User)] internal static extern bool EnableWindow(nint hwnd, bool enable);
}
