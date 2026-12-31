using System.Numerics;
using System.Runtime.InteropServices;

namespace CuiGuang;

[Flags]
public enum PadButtons : ushort
{
    Up=1, Down=2, Left=4, Right=8, Start=16, Back=32, LeftStick=64, RightStick=128,
    LeftShoulder=256, RightShoulder=512, A=4096, B=8192, X=16384, Y=32768
}

/// <summary>One connected XInput slot, using the controller's integer sample units.</summary>
public readonly record struct GamepadState(int Slot, PadButtons Buttons, short LeftX=0, short LeftY=0,
    short RightX=0, short RightY=0, byte LeftTrigger=0, byte RightTrigger=0);

internal static class XInput
{
    [StructLayout(LayoutKind.Sequential)]
    struct State
    {
        public uint Packet;
        public PadButtons Buttons;
        public byte LT,RT;
        public short LX,LY,RX,RY;
    }

    [DllImport("xinput1_4.dll",ExactSpelling=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint XInputGetState(uint slot,out State state);
    [DllImport("user32.dll",ExactSpelling=true)]
    static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll",ExactSpelling=true)]
    static extern IntPtr GetAncestor(IntPtr handle,uint flags);
    [DllImport("user32.dll",ExactSpelling=true)]
    static extern uint GetWindowThreadProcessId(IntPtr window,out uint processId);

    // Disconnected XInput slots can stall for milliseconds on some drivers.
    // Only the background probe touches empty slots, at most once per second.
    static int connected, probing;
    static long nextProbe;
    static volatile bool unavailable;

    static void Probe()
    {
        try
        {
            for (int i=0;i<4;i++)
                if ((Volatile.Read(ref connected) & (1<<i))==0 && XInputGetState((uint)i,out _)==0)
                    Interlocked.Or(ref connected,1<<i);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { unavailable=true; }
        finally { Volatile.Write(ref probing,0); }
    }

    internal static int Poll(Span<GamepadState> result)
    {
        if (!OperatingSystem.IsWindows() || unavailable) return 0;
        var mask=Volatile.Read(ref connected);
        long now=Environment.TickCount64;
        if (mask!=15 && now>=nextProbe && Interlocked.CompareExchange(ref probing,1,0)==0)
        {
            nextProbe=now+1000;
            ThreadPool.QueueUserWorkItem(static _=>Probe(),null);
        }
        if (mask==0) return 0;
        var window=GetForegroundWindow();
        if (window==0) return 0;
        GetWindowThreadProcessId(window,out uint owner);
        if (owner!=Environment.ProcessId && (Input.HostWindow==0 || GetAncestor(Input.HostWindow,2)!=window)) return 0;
        int n=0;
        for (int i=0;i<4;i++)
        {
            if ((mask & (1<<i))==0) continue;
            if (XInputGetState((uint)i,out var s)!=0) { Interlocked.And(ref connected,~(1<<i)); continue; }
            result[n++]=new(i,s.Buttons,s.LX,s.LY,s.RX,s.RY,s.LT,s.RT);
        }
        return n;
    }
}

public static partial class Input
{
    /// <summary>Set for embedded views whose foreground top-level window belongs to a host process.</summary>
    public static nint HostWindow { get; set; }
    static readonly GamepadState[] pads=new GamepadState[4];
    static int padCount;
    static Vector2 move,look;
    static float leftTrigger,rightTrigger;

    static readonly PadButtons[] buttonOrder = [PadButtons.A,PadButtons.B,PadButtons.X,PadButtons.Y,
        PadButtons.LeftShoulder,PadButtons.RightShoulder,PadButtons.Back,PadButtons.Start,
        PadButtons.LeftStick,PadButtons.RightStick,PadButtons.Up,PadButtons.Down,PadButtons.Left,PadButtons.Right];
    static readonly string[,] buttonNames = new string[5,16];
    static Input()
    {
        for(int slot=0;slot<=4;slot++)
            for(int i=0;i<16;i++)
                buttonNames[slot,i]=slot==0 ? $"JoystickButton{i}" : $"Joystick{slot}Button{i}";
    }
    internal static GamepadState[]? CaptureGamepads()=>padCount==0 ? null : pads[..padCount];
    public static string[] GetJoystickNames()
    {
        if (padCount==0) return [];
        int size=0;
        for(int i=0;i<padCount;i++)size=Math.Max(size,pads[i].Slot+1);
        var names=new string[size];
        Array.Fill(names,"");
        for(int i=0;i<padCount;i++)names[pads[i].Slot]="XInput Controller";
        return names;
    }

    static Vector2 Stick(short x,short y,int dead)
    {
        var raw=new Vector2(x,y);
        float length=raw.Length();
        return length<=dead ? Vector2.Zero : raw*(Math.Min(1f,(length-dead)/(32767-dead))/length);
    }
    static float Trigger(byte raw)=>Math.Max(0,(int)raw-30)/225f;
    static void Hold(string name)
    {
        up.Remove(name);
        if (keys.Add(name)) down.Add(name);
    }
    static void ApplyGamepads(ReadOnlySpan<GamepadState> samples)
    {
        move=look=Vector2.Zero;
        leftTrigger=rightTrigger=0;
        int mask=0;
        padCount=0;
        foreach (var pad in samples)
        {
            if ((uint)pad.Slot>=4 || (mask & (1<<pad.Slot))!=0) throw new ArgumentException("手柄槽位须在 0–3 之间且不能重复。");
            mask|=1<<pad.Slot;
            pads[padCount++]=pad;
            var left=Stick(pad.LeftX,pad.LeftY,7849);
            var right=Stick(pad.RightX,pad.RightY,8689);
            var buttons=pad.Buttons;
            int dx=((buttons & PadButtons.Right)!=0?1:0)-((buttons & PadButtons.Left)!=0?1:0);
            int dy=((buttons & PadButtons.Up)!=0?1:0)-((buttons & PadButtons.Down)!=0?1:0);
            if (dx!=0 || dy!=0) left=new(dx,dy);
            if (left.LengthSquared()>move.LengthSquared()) move=left;
            if (right.LengthSquared()>look.LengthSquared()) look=right;
            leftTrigger=Math.Max(leftTrigger,Trigger(pad.LeftTrigger));
            rightTrigger=Math.Max(rightTrigger,Trigger(pad.RightTrigger));
            for(int i=0;i<16;i++)
            {
                if (i<14 ? (buttons & buttonOrder[i])==0 : (i==14?pad.LeftTrigger:pad.RightTrigger)<=30) continue;
                Hold(buttonNames[0,i]);
                Hold(buttonNames[pad.Slot+1,i]);
            }
        }
        if (move.X<-.5f) Hold("PadLeft");
        if (move.X>.5f) Hold("PadRight");
        if (move.Y<-.5f) Hold("PadDown");
        if (move.Y>.5f) Hold("PadUp");
    }
    static float Axis(bool positive,bool negative,float stick)=>positive==negative?stick:positive?1:-1;
}
