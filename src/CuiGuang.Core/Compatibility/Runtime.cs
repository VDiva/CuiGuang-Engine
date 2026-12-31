using System.Collections;
using InputState = CuiGuang.Input;
using Clock = CuiGuang.Time;

namespace UnityEngine;

[AttributeUsage(AttributeTargets.Field)] public sealed class SerializeField : Attribute;
[AttributeUsage(AttributeTargets.Field)] public sealed class HideInInspector : Attribute;
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class DisallowMultipleComponent : Attribute;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
public sealed class RequireComponent : Attribute
{
    public Type m_Type0;
    public Type? m_Type1, m_Type2;
    public RequireComponent(Type requiredComponent) => m_Type0 = requiredComponent;
    public RequireComponent(Type requiredComponent, Type requiredComponent2) : this(requiredComponent)
        => m_Type1 = requiredComponent2;
    public RequireComponent(Type requiredComponent, Type requiredComponent2, Type requiredComponent3)
        : this(requiredComponent, requiredComponent2) => m_Type2 = requiredComponent3;
}
[AttributeUsage(AttributeTargets.Class, Inherited=false)]
public sealed class AddComponentMenu(string menuName, int order = 0) : Attribute
{
    public string componentMenu { get; } = menuName;
    public int componentOrder { get; } = order;
}
[AttributeUsage(AttributeTargets.Field)] public sealed class HeaderAttribute(string header) : Attribute { public string header { get; } = header; }
[AttributeUsage(AttributeTargets.Field)] public sealed class TooltipAttribute(string tooltip) : Attribute { public string tooltip { get; } = tooltip; }
[AttributeUsage(AttributeTargets.Field)] public sealed class RangeAttribute(float min,float max) : Attribute
{
    public float min { get; } = min;
    public float max { get; } = max;
}
public enum RuntimeInitializeLoadType { SubsystemRegistration, AfterAssembliesLoaded, BeforeSplashScreen, BeforeSceneLoad, AfterSceneLoad }
[AttributeUsage(AttributeTargets.Method)] public sealed class RuntimeInitializeOnLoadMethodAttribute(
    RuntimeInitializeLoadType loadType = RuntimeInitializeLoadType.AfterSceneLoad) : Attribute
{
    public RuntimeInitializeLoadType loadType { get; } = loadType;
}

public static class Application
{
    public static bool isPlaying => CuiGuang.Core.PlaySession.Current != null;
    public static string productName => CuiGuang.Core.PlaySession.Current is not { } session ? "" :
        string.IsNullOrWhiteSpace(session.Settings.ProductName) ? session.Scene.Name : session.Settings.ProductName;
    public static string companyName => CuiGuang.Core.PlaySession.Current?.Settings.CompanyName ?? "";
    public static string version => CuiGuang.Core.PlaySession.Current?.Settings.Version ?? "";
}
public static class Debug
{
    public static void Log(object? message) => CuiGuang.Debug.Log(message);
    public static void LogWarning(object? message) => Log("Warning · " + message);
    public static void LogError(object? message) => Log("Error · " + message);
    public static void LogException(Exception exception) => Log(exception);
}
public static class Time
{
    public static float time => Clock.time;
    public static float deltaTime => Clock.deltaTime;
    public static float fixedDeltaTime => Clock.fixedDeltaTime;
    public static int frameCount => Clock.frameCount;
    public static float unscaledTime => Clock.unscaledTime;
    public static float unscaledDeltaTime => Clock.unscaledDeltaTime;
    public static float timeScale
    {
        get=>Clock.timeScale;
        set=>Clock.timeScale = float.IsFinite(value) ? Math.Clamp(value,0,100) : throw new ArgumentOutOfRangeException(nameof(value));
    }
}
public enum KeyCode
{
    None, A,B,C,D,E,F,G,H,I,J,K,L,M,N,O,P,Q,R,S,T,U,V,W,X,Y,Z, Space, Escape, Return, Tab, Backspace,
    UpArrow,DownArrow,LeftArrow,RightArrow,LeftShift,RightShift,LeftControl,RightControl,LeftAlt,RightAlt,
    Mouse0,Mouse1,Mouse2, Alpha0,Alpha1,Alpha2,Alpha3,Alpha4,Alpha5,Alpha6,Alpha7,Alpha8,Alpha9,
    F1,F2,F3,F4,F5,F6,F7,F8,F9,F10,F11,F12,
    JoystickButton0,JoystickButton1,JoystickButton2,JoystickButton3,JoystickButton4,JoystickButton5,JoystickButton6,JoystickButton7,JoystickButton8,JoystickButton9,JoystickButton10,JoystickButton11,JoystickButton12,JoystickButton13,JoystickButton14,JoystickButton15,
    Joystick1Button0,Joystick1Button1,Joystick1Button2,Joystick1Button3,Joystick1Button4,Joystick1Button5,Joystick1Button6,Joystick1Button7,Joystick1Button8,Joystick1Button9,Joystick1Button10,Joystick1Button11,Joystick1Button12,Joystick1Button13,Joystick1Button14,Joystick1Button15,
    Joystick2Button0,Joystick2Button1,Joystick2Button2,Joystick2Button3,Joystick2Button4,Joystick2Button5,Joystick2Button6,Joystick2Button7,Joystick2Button8,Joystick2Button9,Joystick2Button10,Joystick2Button11,Joystick2Button12,Joystick2Button13,Joystick2Button14,Joystick2Button15,
    Joystick3Button0,Joystick3Button1,Joystick3Button2,Joystick3Button3,Joystick3Button4,Joystick3Button5,Joystick3Button6,Joystick3Button7,Joystick3Button8,Joystick3Button9,Joystick3Button10,Joystick3Button11,Joystick3Button12,Joystick3Button13,Joystick3Button14,Joystick3Button15,
    Joystick4Button0,Joystick4Button1,Joystick4Button2,Joystick4Button3,Joystick4Button4,Joystick4Button5,Joystick4Button6,Joystick4Button7,Joystick4Button8,Joystick4Button9,Joystick4Button10,Joystick4Button11,Joystick4Button12,Joystick4Button13,Joystick4Button14,Joystick4Button15
}
public static class Screen
{
    static CuiGuang.Core.PlaySession? Game => CuiGuang.Core.PlaySession.Current;
    public static int width => Game is { UiViewport.X: > 0 } game ? (int)MathF.Round(game.UiViewport.X) : Game?.Settings.Width ?? 800;
    public static int height => Game is { UiViewport.Y: > 0 } game ? (int)MathF.Round(game.UiViewport.Y) : Game?.Settings.Height ?? 600;
}

public static class Input
{
    static readonly string[] Names = Enum.GetValues<KeyCode>().Select(k=>k switch
    {
        KeyCode.UpArrow=>"Up",KeyCode.DownArrow=>"Down",KeyCode.LeftArrow=>"Left",KeyCode.RightArrow=>"Right",
        KeyCode.Backspace=>"Back", KeyCode.LeftControl=>"LeftCtrl",KeyCode.RightControl=>"RightCtrl",
        >= KeyCode.Alpha0 and <= KeyCode.Alpha9 => "D"+(k-KeyCode.Alpha0),
        _=>k.ToString()
    }).ToArray();
    public static Vector3 mousePosition => new(InputState.MousePosition.X,Screen.height-InputState.MousePosition.Y);
    public static bool anyKey => InputState.anyKey;
    public static bool anyKeyDown => InputState.anyKeyDown;
    public static string[] GetJoystickNames()=>InputState.GetJoystickNames();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CuiGuang.Core.PlaySession,Dictionary<string,KeyCode[]>> bindings=new();
    static readonly Dictionary<string,KeyCode[]> defaults=new(StringComparer.OrdinalIgnoreCase)
    {
        ["Jump"]=[KeyCode.Space,KeyCode.JoystickButton0],
        ["Fire1"]=[KeyCode.Mouse0,KeyCode.LeftControl,KeyCode.JoystickButton2,KeyCode.JoystickButton15],
        ["Fire2"]=[KeyCode.Mouse1,KeyCode.LeftAlt,KeyCode.JoystickButton3,KeyCode.JoystickButton14],
        ["Submit"]=[KeyCode.Return,KeyCode.Space,KeyCode.JoystickButton0],
        ["Cancel"]=[KeyCode.Escape,KeyCode.JoystickButton1]
    };
    public static void BindButton(string name,params KeyCode[] keys)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if(keys.Any(k=>(uint)k>=Names.Length)) throw new ArgumentOutOfRangeException(nameof(keys));
        bindings.GetValue(GameObject.Current,_=>new(StringComparer.OrdinalIgnoreCase))[name]=keys.ToArray();
    }
    static bool Button(string name,Func<KeyCode,bool> query)
    {
        KeyCode[]? keys=null;
        if(CuiGuang.Core.PlaySession.Current is {} session && bindings.TryGetValue(session,out var mapping)) mapping.TryGetValue(name,out keys);
        keys??=defaults.GetValueOrDefault(name);
        if(keys!=null) foreach(var key in keys) if(query(key)) return true;
        return false;
    }
    public static bool GetButton(string buttonName)=>Button(buttonName,GetKey);
    public static bool GetButtonDown(string buttonName)=>Button(buttonName,GetKeyDown);
    public static bool GetButtonUp(string buttonName)=>Button(buttonName,GetKeyUp);
    public static bool GetKey(KeyCode key) => GetKey(Names[(int)key]);
    public static bool GetKeyDown(KeyCode key) => GetKeyDown(Names[(int)key]);
    public static bool GetKeyUp(KeyCode key) => GetKeyUp(Names[(int)key]);
    public static bool GetKey(string key) => InputState.GetKey(key);
    public static bool GetKeyDown(string key) => InputState.GetKeyDown(key);
    public static bool GetKeyUp(string key) => InputState.GetKeyUp(key);
    public static float GetAxis(string name) => InputState.GetAxis(name);
    public static float GetAxisRaw(string name) => InputState.GetAxis(name);
    public static bool GetMouseButton(int i) => i is >=0 and <3 && GetKey(KeyCode.Mouse0+i);
    public static bool GetMouseButtonDown(int i) => i is >=0 and <3 && GetKeyDown(KeyCode.Mouse0+i);
    public static bool GetMouseButtonUp(int i) => i is >=0 and <3 && GetKeyUp(KeyCode.Mouse0+i);
}

public sealed record WaitForSeconds(float Seconds) : CuiGuang.WaitForSeconds(Seconds);
public sealed record WaitForSecondsRealtime(float waitTime);
public sealed record WaitForFixedUpdate;
public sealed record WaitForEndOfFrame;
public sealed record WaitUntil(Func<bool> Condition);
public sealed record WaitWhile(Func<bool> Condition);

public sealed class Coroutine
{
    internal readonly IEnumerator Root;
    readonly Stack<IEnumerator> stack = new();
    internal bool Done { get; private set; }
    bool advancing;
    object? waiting;
    int started;
    float until;
    internal Coroutine(IEnumerator root) { Root = root; stack.Push(root); }

    internal bool Ready(string phase)
    {
        if (Done || advancing) return false;
        if (waiting is WaitForFixedUpdate) return phase == "Fixed";
        if (waiting is WaitForEndOfFrame) return phase == "End";
        if (phase != "Frame" || Time.frameCount == started) return false;
        return waiting switch
        {
            CuiGuang.WaitForSeconds => Time.time >= until,
            WaitForSecondsRealtime => Time.unscaledTime >= until,
            WaitUntil w => w.Condition(),
            WaitWhile w => !w.Condition(),
            Coroutine c => c.Done,
            _ => true
        };
    }

    internal void Advance()
    {
        advancing = true;
        try
        {
            while (!Done && stack.TryPeek(out var top))
            {
                if (!top.MoveNext()) { (stack.Pop() as IDisposable)?.Dispose(); continue; }
                waiting = top.Current;
                if (waiting is IEnumerator child)
                {
                    if (stack.Contains(child)) throw new InvalidOperationException("协程循环等待自身");
                    stack.Push(child);
                    continue;
                }
                started = Time.frameCount;
                if (waiting is CuiGuang.WaitForSeconds w) until = Time.time + w.Seconds;
                if (waiting is WaitForSecondsRealtime r) until = Time.unscaledTime + r.waitTime;
                return;
            }
            Done = true;
        }
        catch { Done = true; throw; }
        finally { advancing = false; if (Done) Cancel(); }
    }
    internal void Cancel()
    {
        Done = true;
        if (advancing) return;
        while (stack.TryPop(out var e))
            try { (e as IDisposable)?.Dispose(); }
            catch (Exception ex) { Debug.LogException(ex); }
    }
}
