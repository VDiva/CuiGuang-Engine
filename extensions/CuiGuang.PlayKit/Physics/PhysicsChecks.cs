using System.Numerics;
using System.IO;
using CuiGuang.Core;
using static CuiGuang.PlayKit.Physics.WorkshopWorld;

namespace CuiGuang.PlayKit.Physics;

public static class PhysicsChecks
{
    static void Verify(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException("物理测试失败 · "+name);
    }

    public static void Run()
    {
        using var yard = new WorkshopWorld();
        void RunFor(int count, float throttle=0,float turn=0)
        {
            for (int i=0;i<count;i++) yard.Step(throttle,turn);
            foreach (var p in yard.Parts)
                Verify(float.IsFinite(p.Position.LengthSquared()) && Math.Abs(p.Rotation.LengthSquared()-1)<.005f,
                    $"刚体位置或方向无效 {p.Kind}");
        }
        var fixedCorner=yard.Cloth[0,0].Position;
        var freeCorner=yard.Cloth[4,5].Position;
        var gate=yard.Door.Position;
        var chest=yard.Lid.Position;
        var lift=yard.Platform.Position;
        var weight=yard.Spawn(Form.Box,new(3.2f,1.3f,-2.8f))!;
        yard.ChestOpen=true;
        RunFor(200);
        Verify(yard.GateOpen && yard.Pressed && yard.Door.Position.Z < gate.Z-1,"压力板联动门");
        Verify(yard.Lid.Position.Y>chest.Y+.45f,"铰链开箱");
        Verify(yard.Platform.Position.Y > lift.Y+1.5f && yard.Parts.Any(p=>p.Kind==Role.Crate && p.Position.X>7 && p.Position.Y>yard.Platform.Position.Y),"升降台载物");
        Verify(Vector3.Distance(yard.Cloth[0,0].Position,fixedCorner)<.001f &&
            Vector3.Distance(yard.Cloth[4,5].Position,freeCorner)>.04f,"旗布约束和风场");
        Verify(yard.Chain.All(e => e.B.Position.Y > 0 && Vector3.Distance(e.B.Position,e.A.Position)<2.2f),"吊链弹簧");
        Verify(yard.Parts.Where(p=>p.Shape is Form.Crystal or Form.Capsule).All(p=>p.Position.Y is >.2f and <1.2f),"凸包和胶囊落地");
        Verify(yard.Dismantle(weight,false) && !yard.Dismantle(weight,false),"重复拆除保护");
        yard.ChestOpen=false;
        RunFor(200);
        Verify(!yard.GateOpen && Vector3.Distance(yard.Door.Position,gate)<.08f,"门锁复位");
        Verify(!yard.Dismantle(yard.Door,false),"禁止删除机关");
        var ball=yard.Spawn(Form.Sphere,new(5.8f,1.5f,0))!;
        RunFor(75);
        var pick=yard.Pick(new(5.8f,10,0),-Vector3.UnitY,out var hit,out var normal);
        Verify(pick==ball && normal.Y>.9f,"空间射线拾取");
        yard.Grab(ball,hit);
        yard.Pull(hit+Vector3.UnitY*3);
        RunFor(80);
        Verify(yard.Held==ball && ball.Position.Y>2.8f,"抓取约束");
        yard.Pull(hit+new Vector3(3,3,0));
        RunFor(4);
        yard.Drop();
        Verify(yard.Held==null && ball.Body.Velocity.Linear.X>1,"投出保留动量");
        var fragile=yard.Spawn(Form.Box,new(-10,7,1))!;
        fragile.Body.ApplyImpulse(new(0,-15,0),new(.3f,0,0));
        Verify(fragile.Body.Velocity.Angular.Length()>1,"偏心冲量");
        RunFor(120);
        Verify(yard.Fractured>0 && !yard.Contains(fragile) && yard.Parts.Count(p=>p.Kind==Role.Shard)>=8,"冲击破碎");
        var start=yard.Chassis.Position;
        RunFor(130,1);
        Verify(yard.Chassis.Position.X>start.X+2,"车轮动力");
        RunFor(60,1,1);
        Verify(Math.Abs(yard.Chassis.Rotation.Y)>.04f,"前轮转向");
        CheckSnapshot(yard);
        CheckResource(yard);
        yard.ResetCar();
        Verify(Vector3.Distance(yard.Chassis.Position,start)<.3f,"车辆复位");
    }

    static void CheckResource(WorkshopWorld yard)
    {
        string path=Path.Combine(Path.GetTempPath(),"CuiGuang-"+Guid.NewGuid().ToString("N")+".cgphys");
        try
        {
            PhysicsPanel.CreateAsset(path);
            var initial=PhysicsAsset.Read(path);
            Verify(initial.Wind && !initial.Lever && !initial.ChestOpen,"新建物理资源");
            var crystal=yard.Parts.Single(p=>p.Shape==Form.Crystal);
            Verify(yard.Dismantle(crystal,false),"移除试验晶体");
            var capsule=yard.Spawn(Form.Capsule,new(-3,6,2))!;
            capsule.Body.ApplyLinearImpulse(new(.8f,1.2f,-.3f));
            yard.Wind=false;
            yard.Lever=true;
            yard.ChestOpen=true;
            var view=new ViewState(.81f,.57f,17,true,true);
            yard.Capture(view).Write(path,overwrite:true);
            var asset=PhysicsAsset.Read(path);
            using var restored=WorkshopWorld.Restore(asset);
            Verify(asset.View==view && !restored.Wind && restored.Lever && restored.ChestOpen,"物理资源机关和视角");
            Verify(restored.Fractured==yard.Fractured && restored.Parts.Count==yard.Parts.Count &&
                !restored.Parts.Any(p=>p.Shape==Form.Crystal) &&
                restored.Parts.Any(p=>p.Shape==Form.Capsule && p.Position==capsule.Position &&
                    p.Body.Velocity.Linear==capsule.Body.Velocity.Linear),"物理资源保存增删、破碎和动量");
            Verify(restored.Chassis.Position==yard.Chassis.Position &&
                restored.Cloth[3,4].Position==yard.Cloth[3,4].Position &&
                restored.Chain[^1].B.Position==yard.Chain[^1].B.Position,"物理资源保留车辆、布料与吊链");
            for(int i=0;i<24;i++) restored.Step();
            Verify(restored.Parts.All(p=>float.IsFinite(p.Position.LengthSquared())),"物理资源继续运行");
            File.WriteAllText(path,"{}");
            try { PhysicsAsset.Read(path); Verify(false,"损坏的资源应拒绝加载"); }
            catch(InvalidDataException) { }
        }
        finally { if(File.Exists(path)) File.Delete(path); }
    }

    static void CheckSnapshot(WorkshopWorld yard)
    {
        var eye=new Vector3(9,19,26);
        var forward=Vector3.Normalize(-eye);
        var scene=new YardModel(yard).Snapshot(eye,forward);
        using var buffer=new MemoryStream();
        SceneFile.Write(scene,buffer);
        buffer.Position=0;
        var loaded=SceneFile.Read(buffer);
        var camera=new FlyCamera();
        camera.Match(loaded.Objects.Single(o=>o.Source==World.Camera));
        Verify(Vector3.Dot(camera.Forward,forward)>.9999f,"快照相机视角");
        Verify(loaded.Objects.Count(o=>o.Parent?.Name.StartsWith("车身")==true)==4,"快照车轮父级");
        Verify(loaded.Objects.Any(o=>o.Name.StartsWith("旗布") && o.Meshes.Count==2) &&
            loaded.Objects.Count(o=>o.Name.StartsWith("链索"))==yard.Chain.Count,"双面布料及吊链快照");
        var index=2;
        foreach(var p in yard.Parts.Where(p=>p.Shape!=Form.Cloth))
        {
            var o=loaded.Objects[index++];
            Verify(Matrix4x4.Decompose(o.World,out _,out var q,out var location) &&
                Vector3.Distance(location,p.Position)<.0005f && Math.Abs(Quaternion.Dot(q,p.Rotation))>.9999f,
                $"快照变换 {o.Name}");
            var collider=o.Get<ColliderComponent>();
            if(p.Shape is Form.Capsule or Form.Wheel or Form.Crystal) Verify(collider==null,"不近似复杂碰撞体");
            if(p.Shape==Form.Sphere || p.Kind==Role.Ground)
                Verify(collider is { Static:true } && collider.Size==p.Size,"保留简单碰撞体");
        }
    }
}
