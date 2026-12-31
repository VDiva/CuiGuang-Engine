using CuiGuang.Core;
using System.IO;
using System.Numerics;

namespace CuiGuang.PlayKit;

public sealed class ProgressState
{
    public int Health=5,Treasure,Defeated,Deaths;
    public float Seconds;
}
public sealed class Expedition : IDisposable
{
    public readonly Chapter Chapter;
    public readonly ProgressState Progress;
    public readonly PlaySession Game;
    public Labyrinth? Map=>Chapter.Plan;
    public readonly NavSurface? Nav;
    public readonly GameObject? Hero;
    public readonly HashSet<int> Seen=[],Beacons=[0];
    public readonly Dictionary<int,string> Pins=[];
    public int Room=>Map?.Locate(Hero!.WorldPosition)??0;
    public int BossHealth {get;private set;}=3;
    public bool Open=>Map!=null && !Find("星门").Enabled;
    public bool Finished {get;private set;}
    public bool ShowMap,ShowRoute=true;
    public int? Destination;
    public float Shake;
    public string Note {get;private set;}="";
    public event Action<Vector3,bool>? Sound;
    float hurt,cooldown,toast;
    int spawn;
    readonly Dictionary<string,int> waypoint=[];
    int nextGuide=-1;
    (int Room,int Destination,bool Open) lastGuide=(-1,-1,false);
    public Expedition(Chapter level,Scene ready,ProgressState progress)
    {
        Chapter=level;Progress=progress;
        Game=new PlaySession(ready);
        Hero=Game.Find("玩家")??ready.Objects.FirstOrDefault(o=>o.Get<CharacterComponent>()!=null);
        if(Map==null)return;
        foreach(string name in new[]{"玩家","星门","星钥","镇守者","巡守","宝箱","营地","传送阵","陷阱"})_ = Find(name);
        Nav=Map.Graph();Discover();
    }
    public GameObject Find(string name)=>Game.Find(name)??throw new InvalidDataException("缺少对象 "+name);
    public void Say(string text){Note=text;toast=2.4f;}
    public int[] Route()
    {
        if(Map==null || Nav==null)return [];
        return Nav.Path(Room,Destination??(Open?Map.End:Map.Key),(a,b)=>Open||!Map.Gate.Matches(a,b.To));
    }
    void Discover()
    {
        Seen.Add(Room);
        foreach(var e in Nav!.Links[Room])Seen.Add(e.To);
    }
    public void Teleport(int n)
    {
        if(Map==null || !Beacons.Contains(n))return;
        Hero!.WorldPosition=Map.At(n,.58f);
        if(Hero.Get<RigidBodyComponent>() is {} rb)rb.Velocity=default;
        spawn=n;Destination=null;ShowMap=false;Discover();
        Say(n==0?"返回入口":"已传送至营地");
    }
    public string TaskText=>Map==null ? (Game.Goal>0?$"收集  {Game.Score} / {Game.Goal}":"自由预览") :
        !Open?"寻找金色星钥":BossHealth>0?$"击退镇守者  ·  {BossHealth} / 3":"踏上传送阵";
    public void Step(float dt,HashSet<string> actions)
    {
        Input.Sample(actions);
        if(Input.GetKeyDown("M")&&Map!=null) ShowMap=!ShowMap;
        if(Input.GetKeyDown("F"))ShowRoute=!ShowRoute;
        if(Input.GetKeyDown("P"))Game.Paused=!Game.Paused;
        if(ShowMap||Game.Paused||Finished)return;
        bool wasOpen=Open;
        Game.Step(dt);
        Progress.Seconds+=dt;
        if(Map==null){Finished=Game.Won;return;}
        if(!wasOpen&&Open)
        {
            Destination=null;Say("星钥已收集，铜门开启");Sound?.Invoke(Map.At(Map.Key),false);
        }
        if((toast-=dt)<0)Note="";
        cooldown-=dt;hurt-=dt;Shake=Math.Max(0,Shake-dt);
        var pos=Hero!.WorldPosition;
        Discover();
        if(Room==Destination)Destination=null;
        if(Game.Find("引路萤") is {} guide)
        {
            var goal=(Room,Destination??-1,Open);
            if(goal!=lastGuide)
            {
                lastGuide=goal;
                var route=Route();
                nextGuide=route.Length>1?route[1]:-1;
            }
            guide.Enabled=ShowRoute&&nextGuide>=0;
            if(guide.Enabled)
            {
                var heading=Map.At(nextGuide)-Map.At(Room);
                float phase=Game.Elapsed*3.6f;
                var target=Map.At(Room,1.08f+.14f*MathF.Sin(phase))+heading*(.34f+.065f*MathF.Sin(phase*.63f));
                guide.Position=Vector3.Distance(guide.Position,target)>6 ? target : Vector3.Lerp(guide.Position,target,1-MathF.Exp(-8*dt));
                guide.Rotation=new(0,MathF.Atan2(heading.X,heading.Z)/GameObject.Rad,MathF.Sin(phase*4)*12);
            }
        }
        if(Room==Map.Camp && Beacons.Add(Room))
        {
            Progress.Health=5;spawn=Room;Say("营地已激活，体力恢复");Sound?.Invoke(Map.At(Room),false);
        }
        bool Close(Vector3 v,float r)=>Vector2.DistanceSquared(new(v.X,v.Z),new(pos.X,pos.Z))<r*r;
        if(Find("宝箱") is {Enabled:true} chest && Close(chest.WorldPosition,1.45f))
        {
            chest.Enabled=false;Progress.Treasure++;Progress.Health=Math.Min(5,Progress.Health+2);
            Say("打开宝箱，获得琥珀并恢复体力");Sound?.Invoke(chest.WorldPosition,false);
        }
        void Damage(Vector3 source)
        {
            if(hurt>0)return;
            Progress.Health--;hurt=1.35f;Shake=.19f;Sound?.Invoke(source,true);
            if(Progress.Health<=0)
            {
                Progress.Deaths++;Progress.Health=5;Teleport(spawn);Say("已在最近的营地复活");
            }
            else Say("受到伤害  ·  靠近敌人按交互键反击");
        }
        if(pos.Y< -3)Teleport(spawn);
        if(Close(Map.At(Map.Trap),1.18f)&&pos.Y<.76f) Damage(Map.At(Map.Trap));
        var guard=Find("巡守");var boss=Find("镇守者");
        bool strike=actions.Contains("E")&&cooldown<=0;
        if(guard.Enabled)
        {
            var here=Map.Locate(guard.WorldPosition);
            int target=Open&&Close(guard.WorldPosition,8)?Room:waypoint.GetValueOrDefault("巡守",Map.Guard);
            if(here==target && !Close(guard.WorldPosition,8))
            {
                target=target==Map.Guard?Map.End:Map.Guard;
                waypoint["巡守"]=target;
            }
            var route=Nav!.Path(here,target,(a,e)=>Open||!Map.Gate.Matches(a,e.To));
            if(route.Length>0)
            {
                var dest=route.Length>1?Map.At(route[1]):target==Room?pos:Map.At(target);
                var delta=dest-guard.WorldPosition;delta.Y=0;
                if(delta.LengthSquared()>.02f)
                {
                    var speed=NavSurface.Avoid(guard.WorldPosition,Vector3.Normalize(delta)*1.6f,boss.Enabled?[boss.WorldPosition]:[],.67f);
                    guard.Position+=speed*dt;
                }
            }
            if(strike&&Close(guard.WorldPosition,2.2f)&&here==Room)
            {
                guard.Enabled=false;Progress.Defeated++;cooldown=.3f;strike=false;
                Say("巡守已击退");Sound?.Invoke(guard.WorldPosition,true);
            }
            else if(Close(guard.WorldPosition,.94f)&&here==Room)Damage(guard.WorldPosition);
        }
        if(Open&&boss.Enabled&&Room==Map.End)
        {
            if(strike&&Close(boss.WorldPosition,2.85f))
            {
                cooldown=.32f;Shake=.08f;Sound?.Invoke(boss.WorldPosition,true);
                BossHealth--;boss.Rotation+=new Vector3(0,48,0);
                if(BossHealth==0){boss.Enabled=false;Progress.Defeated++;Say("镇守者已倒下，前往紫色光环");}
            }
            else if(Close(boss.WorldPosition,1.1f))Damage(boss.WorldPosition);
        }
        if(Open&&!boss.Enabled&&Close(Map.At(Map.End),1.24f)) Finished=true;
    }
    public void Dispose()=>Game.Dispose();
}
