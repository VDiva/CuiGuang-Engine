using CuiGuang.Core;

namespace CuiGuang;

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

public static partial class Input
{
    static readonly string[] Names = Enum.GetValues<KeyCode>().Select(k=>k switch
    {
        KeyCode.UpArrow=>"Up",KeyCode.DownArrow=>"Down",KeyCode.LeftArrow=>"Left",KeyCode.RightArrow=>"Right",
        KeyCode.Backspace=>"Back", KeyCode.LeftControl=>"LeftCtrl",KeyCode.RightControl=>"RightCtrl",
        >= KeyCode.Alpha0 and <= KeyCode.Alpha9 => "D"+(k-KeyCode.Alpha0),
        _=>k.ToString()
    }).ToArray();
    static readonly Dictionary<string,string[]> defaults=InputProfile.Defaults().ToDictionary(
        a=>a.Name,a=>a.Keys.Split(',').Select(PhysicalName).ToArray(),StringComparer.OrdinalIgnoreCase);
    internal static string PhysicalName(string value)
    {
        if (value.Equals("Enter",StringComparison.OrdinalIgnoreCase)) return "Return";
        if (value.Length > 0 && char.IsLetter(value[0]) && Enum.TryParse<KeyCode>(value,true,out var code)
            && code != KeyCode.None && Enum.IsDefined(code)) return Names[(int)code];
        return Names.Skip(1).FirstOrDefault(s=>s.Equals(value,StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"无法识别按键「{value}」。请使用 KeyCode 名称，例如 Space、E、JoystickButton0。");
    }
    static string FormatKeys(KeyCode[] keys)
    {
        if(keys.Any(k=>(uint)k>=Names.Length)) throw new ArgumentOutOfRangeException(nameof(keys));
        return string.Join(",",keys.Where(k=>k!=KeyCode.None).Distinct());
    }
    static ActionBindings Controls => PlaySession.Current?.Controls ?? throw new InvalidOperationException("需要运行中的场景。");
    /// <summary>Temporary override for this play session only.</summary>
    public static void BindButton(string name,params KeyCode[] keys) => Controls.Bind(name,FormatKeys(keys),false);
    /// <summary>Persist a player override. Pass no keys for a touch-only button.</summary>
    public static void RebindButton(string name,params KeyCode[] keys) => Controls.Bind(name,FormatKeys(keys),true);
    public static void RebindChord(string name,string keys) => Controls.Bind(name,keys,true);
    public static void ResetBinding(string name) => Controls.Bind(name,null,true);
    public static string GetBinding(string name) => Controls.Find(name)?.Keys ?? "";
    static bool Button(string name,HashSet<string> state)
    {
        if (PlaySession.Current?.Controls is {} map)
            return map.Find(name) is {} binding && (state == down ? binding.Down : state == up ? binding.Up : binding.Pressed);
        if (defaults.TryGetValue(name,out var codes)) foreach (var code in codes) if (state.Contains(code)) return true;
        return false;
    }
    public static bool GetButton(string buttonName)=>Button(buttonName,keys);
    public static bool GetButtonDown(string buttonName)=>Button(buttonName,down);
    public static bool GetButtonUp(string buttonName)=>Button(buttonName,up);
    public static bool GetKey(KeyCode key) => GetKey(Names[(int)key]);
    public static bool GetKeyDown(KeyCode key) => GetKeyDown(Names[(int)key]);
    public static bool GetKeyUp(KeyCode key) => GetKeyUp(Names[(int)key]);
    public static bool GetMouseButton(int i) => i is >=0 and <3 && GetKey(KeyCode.Mouse0+i);
    public static bool GetMouseButtonDown(int i) => i is >=0 and <3 && GetKeyDown(KeyCode.Mouse0+i);
    public static bool GetMouseButtonUp(int i) => i is >=0 and <3 && GetKeyUp(KeyCode.Mouse0+i);
}
