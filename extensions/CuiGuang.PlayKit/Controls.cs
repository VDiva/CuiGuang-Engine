using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Input;

namespace CuiGuang.PlayKit;

public sealed class Options
{
    public int Width {get;set;}=1280;
    public int Quality {get;set;}=2;
    public int Fps {get;set;}=60;
    public bool Full {get;set;}
    public double Master {get;set;}=.55;
    public double Effects {get;set;}=.85;
    public double Music {get;set;}=.6;
    public double Voice {get;set;}=.9;
    public double Reverb {get;set;}=.22;
    public double Sensitivity {get;set;}=1;
    public double Shake {get;set;}=.4;
    public double FontSize {get;set;}=16;
    public int SubtitleColor {get;set;}
    public bool Contrast {get;set;}
    public bool Rumble {get;set;}=true;
    public int Scheme {get;set;}
    public Dictionary<string,string>[] Schemes {get;set;}=[Bindings(),Bindings(true)];
    public static Dictionary<string,string> Bindings(bool alt=false)=>new(){
        ["W"]=alt?"Up":"W",["S"]=alt?"Down":"S",["A"]=alt?"Left":"A",["D"]=alt?"Right":"D",
        ["Space"]="Space",["E"]=alt?"Enter":"E",["M"]="M",["R"]="R",["F"]="F",["P"]="P"};
    public static readonly string Config=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CuiGuang","PlayKit","options.json");
    public static Options Load(string? file=null)
    {
        try
        {
            var s=JsonSerializer.Deserialize<Options>(File.ReadAllText(file??Config))!;
            if(s==null || s.Schemes is not {Length:2} || s.Scheme is <0 or >1 || s.Schemes.Any(m=>m==null||m.Count!=Bindings().Count||Bindings().Keys.Any(k=>!m.TryGetValue(k,out var v)||!InputRouter.Valid(v)))) return new();
            s.SubtitleColor=Math.Clamp(s.SubtitleColor,0,2);
            s.Width=Math.Clamp(s.Width,800,3840);s.Quality=Math.Clamp(s.Quality,0,2);s.Fps=Math.Clamp(s.Fps,24,144);
            s.FontSize=Math.Clamp(s.FontSize,12,30);s.Sensitivity=Math.Clamp(s.Sensitivity,.5,2);s.Shake=Math.Clamp(s.Shake,0,1);
            s.Master=Math.Clamp(s.Master,0,1);s.Reverb=Math.Clamp(s.Reverb,0,.65);
            s.Effects=Math.Clamp(s.Effects,0,1);s.Voice=Math.Clamp(s.Voice,0,1);s.Music=Math.Clamp(s.Music,0,1);
            return s;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return new();}
    }
    public void Save(string? file=null)
    {
        var path=Path.GetFullPath(file??Config);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp=path+"."+Guid.NewGuid()+".tmp";
        try { File.WriteAllText(temp,JsonSerializer.Serialize(this,new JsonSerializerOptions{WriteIndented=true})); File.Move(temp,path,true); }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}

public sealed class InputRouter
{
    [StructLayout(LayoutKind.Sequential)]
    struct State { public uint Serial;public ushort Buttons; public byte LT,RT;public short X,Y,RX,RY; }
    [StructLayout(LayoutKind.Sequential)]
    struct Vibration { public ushort Left,Right; }
    [DllImport("xinput1_4.dll")] static extern int XInputGetState(uint user,out State state);
    [DllImport("xinput1_4.dll")] static extern int XInputSetState(uint user,ref Vibration vibration);
    readonly Dictionary<string,double> started=[],lastTap=[];
    readonly HashSet<string> fired=[];
    public bool Pad {get;private set;}
    public bool Connected {get;private set;}
    long motorUntil;
    public void Pulse(int duration=100)
    {
        if(!Connected && motorUntil==0)return;
        var v=duration>0?new Vibration{Left=16500,Right=7400}:default;
        XInputSetState(0,ref v);motorUntil=duration>0?Environment.TickCount64+duration:0;
    }
    public static bool Valid(string? raw)
    {
        if(string.IsNullOrWhiteSpace(raw))return false;
        var plain=raw.StartsWith("hold:")?raw[5..]:raw.StartsWith("double:")?raw[7..]:raw;
        var keys=plain.Split('+');
        return keys.Length<=3 && keys.All(s=>s is "Mouse0" or "Mouse1" || (Enum.TryParse<Key>(s,true,out var k)&&Enum.IsDefined(k)&&k>Key.None&&k<=Key.OemClear));
    }
    public bool Test(string id,string chord,Func<string,bool> down,double now)
    {
        bool hold=chord.StartsWith("hold:"),twice=chord.StartsWith("double:");
        bool active=chord[(chord.IndexOf(':')+1)..].Split('+').All(down);
        if(!active){started.Remove(id);fired.Remove(id);return false;}
        if(started.TryAdd(id,now))
        {
            if(twice && now-lastTap.GetValueOrDefault(id,-10)<.32) {fired.Add(id);lastTap.Remove(id);}
            else lastTap[id]=now;
        }
        return hold ? now-started[id]>=.45 : !twice || fired.Contains(id);
    }
    public HashSet<string> Read(Options s,bool focus)
    {
        if(motorUntil>0 && (Environment.TickCount64>=motorUntil||!focus))Pulse(0);
        HashSet<string> actions=[];
        if(!focus){started.Clear();lastTap.Clear();fired.Clear();return actions;}
        bool Physical(string name)=>name switch{"Mouse0"=>Mouse.LeftButton==MouseButtonState.Pressed,"Mouse1"=>Mouse.RightButton==MouseButtonState.Pressed,_=>Keyboard.IsKeyDown(Enum.Parse<Key>(name,true))};
        foreach(var (id,chord) in s.Schemes[s.Scheme])if(Test(id,chord,Physical,Environment.TickCount64/1000d))actions.Add(id);
        if(actions.Count>0)Pad=false;
        Connected=XInputGetState(0,out var pad)==0;
        if(!Connected)Pad=false;
        if(Connected)
        {
            void Button(string action,int mask,bool analog=false)
            {
                if((pad.Buttons&mask)==0&&!analog)return;
                Pad=true;actions.Add(action);
            }
            double deadZone=10500/s.Sensitivity;
            Button("A",4,pad.X< -deadZone);Button("D",8,pad.X>deadZone);
            Button("W",1,pad.Y>deadZone);Button("S",2,pad.Y< -deadZone);
            Button("Space",0x1000);Button("E",0x4000);Button("M",0x8000);
            Button("F",0x2000);Button("P",0x10);Button("R",0x20);
        }
        return actions;
    }
}
