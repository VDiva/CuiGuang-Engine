using CuiGuang.Core;
using CuiGuang.Editor;
using static CuiGuang.Editor.BlueprintWatch;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static int CheckBlueprintDebug()
    {
        var original=World.Create(false);
        var box=World.Primitive("立方体"); box.Name="开关";
        var light=World.Primitive("球体"); light.Name="信号灯";
        box.AssetLinks[".cgbp"]="demo";
        original.Objects.AddRange([box,light]);
        box.Add(new VisualLogicComponent {Event=EventKind.Start,Action=GameAction.AddScore});
        box.Add(new VisualLogicComponent {Event=EventKind.Start,Action=GameAction.ToggleObject,Target=light.Name});
        box.Add(new VisualLogicComponent {Event=EventKind.Timer,Interval=.1f,Action=GameAction.AddScore});
        box.Add(new VisualLogicComponent {Event=EventKind.Trigger,Action=GameAction.AddScore});
        box.Add(new VisualLogicComponent {Event=EventKind.Collision,Action=GameAction.AddScore});
        box.Add(new VisualLogicComponent {Event=EventKind.KeyPress,Key="F",Action=GameAction.AddScore});
        var runtime=new BlueprintWatch.Runtime();
        var root=Path.Combine(Path.GetTempPath(),"BlueprintProbe-"+Guid.NewGuid().ToString("N"));
        using var pipe=BlueprintWatch.Start(root,runtime) ?? throw new IOException("调试管道不可用");
        using var play=new PlaySession(original.Clone());
        var live=play.Find(box.Name)!;
        var target=play.Find(light.Name)!;
        T Wait<T>(Task<T> task)
        {
            while(!task.IsCompleted)
            {
                pipe.Pump(PlaySession.Current?.Scene ?? original);
                Thread.Sleep(2);
            }
            return task.GetAwaiter().GetResult();
        }
        static void Must(bool ok,string label)
        {
            if(!ok)throw new InvalidDataException("蓝图调试失败 · "+label);
            Console.WriteLine("PASS "+label);
        }
        var token=Guid.NewGuid();
        var actor=Wait(ListAsync(root,default)).Single(o=>o.AssetId=="demo");
        Breakpoint[] stops=[new(0,true),new(1,false),new(2,false),new(3,true),new(4,true),new(5,true)];
        Frame Run(string action)=>Wait(SendAsync(root,token,actor.Id,actor.Signature,action,stops,default));
        try
        {
            Wait(SendAsync(root,token,actor.Id,"different","attach",stops,default));
            throw new InvalidDataException("签名不一致仍可附加。");
        }
        catch(InvalidOperationException){}
        Must(actor.Remote && !Run("attach").Running,"pipe actor discovery, compiled signature and pre-play attachment");
        runtime.Begin(play,original);
        play.Start();
        Must(Run("poll") is {Running:true, Paused:true, Source:true, Rule:0, Score:0},"startup event waits before execution");
        Must(Run("step") is {Paused:true, Source:false, Rule:0, Score:0},"single step selects pending action");
        Must(Run("step") is {Paused:true, Score:1} && target.Enabled,"one action runs once and following action is held");
        Must(Run("continue") is {Rule:1, Source:false, Paused:true,Enabled:true},"next same-frame action breakpoint");
        Must(Run("continue") is {Paused:false, Score:1, Enabled:false} && !target.Enabled && light.Enabled,"continue changes live target without editing the original");
        play.Step(.11f);
        Must(Run("poll") is {Rule:2, Paused:true, Score:1},"timer breakpoint");
        Must(Run("continue").Score==2,"resume timer action once");
        play.Contact(live,target,true);
        Must(Run("poll") is {Rule:3,Paused:true},"trigger breakpoint");
        Run("continue");
        play.Contact(live,target,false);
        Must(Run("poll") is {Rule:4,Paused:true},"collision breakpoint");
        Run("continue");
        CuiGuang.Input.Sample(["F"]); play.Step(.01f);
        Must(Run("poll") is {Rule:5,Paused:true, Score:4},"key breakpoint");
        Run("detach");
        Must(!runtime.Paused && play.Score==5 && play.BeforeBlueprint==null,"detach drains pending action and removes hook");
        actor=Wait(ListAsync(root,default)).Single(o=>o.AssetId=="demo");
        Run("attach"); play.Contact(live,target,true);
        runtime.Tick(Environment.TickCount64+6000);
        Must(!runtime.Attached && !runtime.Paused && play.Score==6,"lost client automatically resumes scene");
        Run("attach");
        try
        {
            Wait(SendAsync(root,Guid.NewGuid(),actor.Id,actor.Signature,"attach",stops,default));
            throw new InvalidDataException("另一个调试器抢占了当前连接。");
        }
        catch(InvalidOperationException){}
        play.Contact(live,target,true);
        Must(Run("poll") is {Paused:true,Rule:3,Score:6},"another debugger cannot take over the connection");
        var trigger=live.Components.OfType<VisualLogicComponent>().Single(c=>c.Event==EventKind.Trigger);
        trigger.Action=GameAction.Restart;
        try
        {
            Run("poll");
            throw new InvalidDataException("规则被修改后仍在运行。");
        }
        catch(InvalidOperationException){}
        Must(!runtime.Attached && !play.RestartRequested && play.Score==6,"in-place rule edits invalidate the binding without executing a replacement");
        trigger.Action=GameAction.AddScore;
        Run("attach"); play.Contact(live,target,true);
        runtime.Stop();
        Must(!runtime.Attached && play.Score==6 && play.BeforeBlueprint==null,"stop discards pending actions");

        var door=BlueprintAsset.KeyDoor();
        door.Nodes[0].Data.Event=EventKind.Trigger;
        door.Nodes[8].Data.Target=target.Name;
        SceneAssetApplication.ApplyRules(live,door.Compile());
        runtime.Begin(play,original);
        actor=Wait(ListAsync(root,default)).Single(o=>o.AssetId=="demo");
        stops=[new(4,false),new(9,false)];
        Run("attach");
        play.BlueprintVariables(live)["Keys"]=1;
        target.Enabled=true;
        play.Contact(live,target,true);
        Must(Run("poll") is {Node:4,Rule:0,Paused:true},"typed branch pauses on the event wire");
        Must(Run("step") is {Node:7,Rule:7,Paused:true} && play.BlueprintVariables(live)["Keys"]==1,"branch selects only the true wire");
        var set=Run("step");
        Must(set is {Node:8,Paused:true} && play.BlueprintVariables(live)["Keys"]==0 && target.Enabled &&
            set.History!.Any(line=>line.Contains("Keys  1 → 0")),"step records variable changes before the door action");
        Must(!Run("continue").Paused && !target.Enabled,"branch toggles the chosen door once");
        play.Contact(live,target,true);
        Must(Run("step") is {Node:9,Rule:9,Paused:true} && !target.Enabled,"empty inventory follows only the false wire");
        Run("detach");
        Must(play.BeforeFlow==null && !target.Enabled && play.BlueprintVariables(live)["Keys"]==0,"detaching drains only the chosen branch");
        runtime.Stop();

        BlueprintNode Node(FlowOp op,string name="",float number=0)=>new(false,0,0,new()){Flow=new(op,name,number)};
        var calls=new BlueprintAsset
        {
            Nodes=[new(true,0,0,new(){Event=EventKind.Trigger}),Node(FlowOp.Sequence),Node(FlowOp.Call,"Gain"),
                Node(FlowOp.Function,"Gain"),Node(FlowOp.Delay,number:.08f),new(false,0,0,new(){Action=GameAction.AddScore}),
                Node(FlowOp.Set,"Ready",1)],
            Edges=[new(0,1,true),new(1,2,true),new(1,6,true){Output=FlowPin.Else},new(3,4,true),new(4,5,true)]
        };
        SceneAssetApplication.ApplyRules(live,calls.Compile());
        play.Contact(live,target,true);
        play.Step(.04f);
        Must(play.Score==6 && !play.BlueprintVariables(live).ContainsKey("Ready"),"delay suspends function and caller");
        play.Step(.05f);
        Must(play.Score==7 && play.BlueprintVariables(live)["Ready"]==1,"sequence resumes after delayed function once");
        Must(play.CallBlueprint(live,"Gain") && !play.CallBlueprint(live,"Missing"),"scripts can invoke a named entry");
        play.Step(.1f);
        Must(play.Score==8,"script entry shares the simulation clock");
        calls.Edges.Add(new(5,2,true));
        bool blocked=false;
        try { calls.Validate(); } catch (InvalidDataException) { blocked=true; }
        Must(blocked,"indirect function recursion rejected");
        door.Edges.Add(new(1,4,true){Output=FlowPin.Value,Input=FlowPin.Condition});
        blocked=false;
        try { door.Validate(); } catch (InvalidDataException) { blocked=true; }
        Must(blocked,"numeric output cannot drive a boolean pin");
        var toggle=new BlueprintAsset
        {
            Nodes=[new(true,0,0,new(){Key="Q"}),Node(FlowOp.Branch),Node(FlowOp.Boolean,number:1),
                new(false,0,0,new(){Action=GameAction.Pause})],
            Edges=[new(0,1,true),new(2,1,true){Output=FlowPin.Value,Input=FlowPin.Condition},new(1,3,true)]
        };
        SceneAssetApplication.ApplyRules(live,toggle.Compile());
        CuiGuang.Input.Sample(["Q"]); play.Step(.01f);
        Must(play.Paused,"a branched keyboard action can pause gameplay");
        CuiGuang.Input.Sample([]); play.Step(.01f);
        CuiGuang.Input.Sample(["Q"]); play.Step(.01f);
        CuiGuang.Input.Sample([]);
        Must(!play.Paused,"the same flow can unpause without advancing gameplay");
        using var watcher=AnimationWatch.Start(root) ?? throw new IOException("观察管道不可用");
        AnimationWatch.Snapshot[] Snapshot(Guid id)
        {
            var reading=AnimationWatch.ReadAsync(root,id,CancellationToken.None);
            while(!reading.IsCompleted) { watcher.Pump(play); Thread.Sleep(2); }
            return reading.GetAwaiter().GetResult();
        }
        var guard=live.Add(new LogicAssetsComponent { Behavior=BehaviorAsset.Guard(target.Name) });
        target.Enabled=true;
        target.Position=live.WorldPosition-System.Numerics.Vector3.UnitZ*4;
        guard.Start(live);
        guard.Update(live,.1f);
        var entry=Snapshot(AnimationWatch.BehaviorPicker).Single();
        var frame=Snapshot(entry.Id).Single();
        Must(frame.Behavior is { Sight:12,Path.Length:>0,Trace.Length:>0 } info &&
            info.Name==target.Name && frame.Values?.GetValueOrDefault("Visible")==1,
            "behavior watch pipe returns actor, sight, navigation, evaluated branches and blackboard");
        guard.Enabled=false;
        Must(Snapshot(entry.Id).Length==0,"behavior watch invalidates a disabled agent");
        return 0;
    }
}
