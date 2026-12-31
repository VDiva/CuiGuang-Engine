using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Gameplay;
using CuiGuang.Runtime;

static class ExtendedLogicChecks
{
    static void Verify(bool value,string why)
    {
        if(!value) throw new InvalidOperationException(why);
    }

    internal static void Run(string folder)
    {
        Calls(folder);
        Guards(folder);
        Rigs(folder);
    }

    static void Calls(string folder)
    {
        static BlueprintNode N(FlowOp op,string key="",float v=0)=>new(false,0,0,new()){Flow=new(op,key,v)};
        static BlueprintEdge Input(int from,int to,FlowPin pin=FlowPin.A)=>new(from,to,true){Output=FlowPin.Value,Input=pin};
        var asset=new BlueprintAsset
        {
            Nodes=[
                new(true,0,0,new(){Key="F"}),N(FlowOp.Call,"Sum"),N(FlowOp.Set,"answer"),N(FlowOp.Number,v:2),N(FlowOp.Number,v:5),
                N(FlowOp.Function,"Sum"),N(FlowOp.ArgumentA),N(FlowOp.ArgumentB),N(FlowOp.LocalSet,"cache"),
                N(FlowOp.Call,"Product"),N(FlowOp.LocalGet,"cache"),N(FlowOp.Add),N(FlowOp.Return),
                N(FlowOp.Function,"Product"),N(FlowOp.LocalSet,"cache",99),N(FlowOp.Delay,v:.04f),
                N(FlowOp.Multiply),N(FlowOp.Return),
                N(FlowOp.Function,"Wait"),N(FlowOp.Delay,v:.08f)
            ],
            Edges=[
                new(0,1,true), Input(3,1),Input(4,1,FlowPin.B),new(1,2,true),Input(1,2),
                new(5,8,true),Input(6,8),new(8,9,true),Input(7,9),Input(3,9,FlowPin.B),new(9,12,true),
                Input(10,11),Input(9,11,FlowPin.B),Input(11,12),
                new(13,14,true),new(14,15,true),new(15,17,true),Input(6,16),Input(7,16,FlowPin.B),Input(16,17),
                new(18,19,true)
            ]
        };
        var loaded=Path.Combine(folder,"functions.cgbp");
        var library=asset.FunctionLibrary();
        library.Save(loaded);
        Verify(((BlueprintAsset)LogicAsset.Load(loaded)).Nodes.All(n=>!n.Source && n.Flow?.Text!="answer"),
            "Function library must not import unrelated event nodes");
        var actor=new GameObject("caller");
        actor.Components.AddRange(asset.Compile());
        using var play=new PlaySession(new Scene{ Objects={actor} });
        play.Start();
        float first=-1,second=-1,last=-1;
        Verify(play.CallBlueprint(actor,"Sum",4,3,result=>first=result) &&
            play.CallBlueprint(actor,"Sum",6,7,result=>second=result) &&
            play.CallBlueprint(actor,"Wait",0,0,result=>last=result),"Missing function");
        Verify(first<0 && last<0,"Delayed callback invoked too soon");
        CuiGuang.Input.Sample(["F"]); play.Step(.02f); CuiGuang.Input.Sample([]);
        play.Step(.025f);
        Verify(first==10 && second==20 && last<0,"Nested locals or concurrent calls crossed invocation scopes");
        play.Step(.05f);
        Verify(last==0 && play.BlueprintVariables(actor)["answer"]==12 && !play.BlueprintVariables(actor).ContainsKey("cache"),
            "Function result connection or default asynchronous return");
        Console.WriteLine("PASS  function library extraction, nested calls, arguments, return values, delayed invocation and local isolation");
    }

    static void Guards(string folder)
    {
        var tree=BehaviorAsset.Guard();
        tree.MemorySeconds=.25f;
        var path=Path.Combine(folder,"guard.cgbt");
        tree.Save(path);
        var guard=new GameObject("守卫");
        var config=guard.Add(new LogicAssetsComponent { Behavior=(BehaviorAsset)LogicAsset.Load(path) });
        var player=new GameObject("玩家"){ Position=new(0,0,-6) };
        var point=new GameObject("巡逻点1"){Position=new(3,0,0)};
        var wall=new GameObject("墙"){Position=new(0,.8f,-3),Enabled=false};
        wall.Add(new ColliderComponent { Size=new(3,3,.5f),Static=true });
        using var session=new PlaySession(new Scene {Objects={guard,player,point,wall}});
        session.Start();
        session.Step(.1f);
        var ai=config.Agent!;
        Verify(config.Values["Visible"]==1 && guard.WorldPosition.Z<-.3f && ai.Path.Count>0,"Guard sight and path");
        wall.Enabled=true;
        player.Position=new(1,0,-7);
        session.Step(.1f);
        Verify(config.Values["Visible"]==0 && ai.Reason.Contains("墙") && ai.Destination==new Vector3(0,0,-6),
            "Occlusion must investigate last position, not track through walls");
        wall.Enabled=false;
        player.Position=new(0,0,4);
        session.ReportNoise(new(2,0,0),4,player);
        session.Step(.1f);
        Verify(config.Values["Heard"]==1 && ai.Destination==new Vector3(2,0,0),"Hearing cue");
        player.Enabled=false;
        bool returning=false,patrolling=false;
        for(int i=0;i<30;i++)
        {
            session.Step(.1f);
            returning|=ai.Trace.Any(v=>v.Operation==BehaviorOp.ReturnHome && v.Result==NodeResult.Running);
            patrolling|=ai.Trace.Any(v=>v.Operation==BehaviorOp.Patrol && v.Result==NodeResult.Running);
        }
        Verify(returning && patrolling,"Guard should return to post then resume patrol");
        guard.Rotation=Vector3.Zero;
        player.Enabled=true;
        player.Position=guard.Position-Vector3.UnitZ;
        session.Step(.1f);
        Verify(config.Values["Attack"]==1 && ai.Destination==null,"In-range attack should halt navigation");
        Console.WriteLine("PASS  guard sight, occlusion, memory, noise, search, return, patrol and attack range");
    }

    static byte[] Rig(string baseName,bool moving)
    {
        var model=SharpGLTF.Schema2.ModelRoot.CreateModel();
        var scene=model.UseScene("Rig");
        var root=scene.CreateNode(baseName);
        var middle=root.CreateNode("Mid");
        var tip=middle.CreateNode("Tip");
        var cloth=tip.CreateNode("Cloth");
        middle.LocalMatrix=tip.LocalMatrix=Matrix4x4.CreateTranslation(-Vector3.UnitY);
        cloth.LocalMatrix=Matrix4x4.CreateTranslation(Vector3.UnitX);
        var clip=model.CreateAnimation("Motion");
        clip.CreateTranslationChannel(root,new Dictionary<float,Vector3>{[0]=Vector3.Zero,[1]=moving ? Vector3.UnitX : Vector3.Zero},true);
        if (moving) clip.CreateRotationChannel(middle,new Dictionary<float,Quaternion>
            { [0]=Quaternion.Identity,[1]=Quaternion.CreateFromAxisAngle(Vector3.UnitZ,MathF.PI/2) },true);
        return model.WriteGLB().ToArray();
    }

    static void Rigs(string folder)
    {
        var db=ProjectDatabase.Create(Path.Combine(folder,"Motion"));
        var motion=Rig("Hips",true);
        File.WriteAllBytes(Path.Combine(db.AssetRoot,"motion.glb"),motion);
        db.Refresh();
        var actor=new GameObject("Actor") {Position=Vector3.UnitY*2};
        var animator=actor.Add(new AnimatorComponent{ Data=Rig("Root",false) });
        var asset=new StateMachineAsset{ Tracks=new() { Dynamics=new()
        {
            Motion=RigMotion.Apply, MotionBone="Root", Library=[new(0,"Assets/motion.glb",0,2)], BoneMap=new() { ["Root"]="Hips" }
        } } };
        var controller=Path.Combine(folder,"bank.cgstate");
        asset.Save(controller);
        ((StateMachineAsset)LogicAsset.Load(controller)).Apply(animator);
        var rig=animator.Tracks!.Dynamics!;
        var clone=(AnimatorComponent)animator.Clone();
        clone.Tracks!.Dynamics!.BoneMap.Clear();
        Verify(rig.BoneMap.Count==1,"Rig settings must be cloned");
        var floor=new GameObject("ground"){Position=new(0,-.25f,0)};
        floor.Add(new ColliderComponent{Size=new(10,.5f,10),Static=true});
        var marker=new GameObject("marker"){Position=new(1,1,0)};
        using var game=new PlaySession(new Scene{Objects={actor,floor,marker}});
        var links=ProjectAudit.References(game.Scene,null,db.Root,CancellationToken.None);
        Verify(links.Any(r=>r.Kind=="共享动作" && r.Level==Finding.Link),"Missing motion library link in project audit");
        var source=db.At(Path.Combine(db.AssetRoot,"motion.glb"))!;
        rig.Library[0]=rig.Library[0] with {Asset=source.Id};
        db.Move(source,db.AssetRoot,"renamed.glb");
        using(var bytes=new MemoryStream())
        {
            var temp=World.Create(true);
            temp.Objects.Add(actor.Clone());
            SceneFile.Write(temp,bytes);
            bytes.Position=0;
            var configuration=SceneFile.Read(bytes).Objects.Single(o=>o.Name=="Actor").Get<AnimatorComponent>()!.Tracks?.Dynamics;
            Verify(configuration?.Library[0].Asset==source.Id && configuration.BoneMap["Root"]=="Hips",
                "Scene serialization of motion library, mapping and root settings");
        }
        game.Start(projectRoot:db.Root);
        animator.Update(actor,.5f);
        Verify(MathF.Abs(actor.Position.X-1)<.001f && animator.TryGetBoneLocalMatrix("Tip",out var tip) &&
            MathF.Abs(tip.Translation.X-.7071f)<.001f,"Shared motion retargeting and scaled root displacement");
        animator.RemoveSharedMotion(0);
        rig.Motion=RigMotion.Disabled;
        actor.Position=Vector3.UnitY*2;
        rig.Feet.Add(new("Tip",.1f));
        animator.Update(actor,0);
        Verify(animator.TryGetBoneWorldMatrix("Tip",out var foot) && MathF.Abs(foot.Translation.Y-.1f)<.001f,
            "Foot planting should align the tip to the ground");
        rig.Feet.Clear();
        rig.Goals.Add(new("Tip","marker",2));
        animator.Update(actor,0);
        Verify(animator.TryGetBoneWorldMatrix("Tip",out var hand) &&
            Vector3.Distance(hand.Translation,marker.Position)<.01f,"Whole-body IK should converge at scene target");
        rig.Goals.Clear();
        rig.Springs.Add(new("Cloth",Gravity:9,Radius:0));
        actor.Position+=Vector3.UnitY;
        for(int i=0;i<50;i++) animator.Update(actor,1f/60);
        Verify(animator.TryGetBoneWorldMatrix("Tip",out var start) &&
            animator.TryGetBoneWorldMatrix("Cloth",out var end) && end.Translation.Y<start.Translation.Y-.01f &&
            Math.Abs(Vector3.Distance(start.Translation,end.Translation)-1)<.001f,"Spring dynamics must preserve bone length");
        Console.WriteLine("PASS  motion library, retarget mapping, root motion, foot planting, full body IK and damped spring constraints");
    }
}
