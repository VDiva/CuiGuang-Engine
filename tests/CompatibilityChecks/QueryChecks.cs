using System.Numerics;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Core.PhysicsEngine;
using CuiGuang.Gameplay;

static class QueryChecks
{
    static void Check(bool ok,string message)
    {
        if(!ok) throw new Exception(message);
    }

    internal static void Run()
    {
        var scene = new Scene();
        using var session = new PlaySession(scene);
        session.Start();
        var far = new GameObject("far") {Position=new(0,0,8)};
        var box = far.Add(new ColliderComponent {Size = new(2)});
        var near = new GameObject("near") {Layer=8,Position=new(0,0,4)};
        var ball = near.Add(new ColliderComponent {Shape=CollisionShape.Sphere,Size=new(2)});
        scene.Objects.AddRange([far,near]);
        Vector3 direction = new(0,0,2);
        Check(Physics.Raycast(default,direction,out var hit) && hit.Collider==ball && hit.Distance==3 && hit.Normal.Z==-1,"nearest sphere");
        Check(Physics.Raycast(default,direction,out hit,8,1) && hit.Collider==box && hit.Distance==7,"mask");
        Check(!Physics.Raycast(default,direction,out _,2) && !Physics.Raycast(default,Vector3.Zero,out _),"short ray");
        ball.Trigger=true;
        Check(Physics.Raycast(default,direction,out hit,20,-1,false) && hit.Collider==box,"ignore trigger");
        var buffer=new PhysicsHit[1];
        Check(Physics.OverlapSphere(new(0,0,3),.5f,buffer)==1 && buffer[0].Collider==ball,"sphere nonalloc");
        Check(Physics.OverlapSphere(new(0,0,6),2).Length==2 && Physics.OverlapSphere(new(0,0,6),2,buffer)==1,"bounded overlap sphere");
        session.Physics.SetLayerCollision(0,8,false);
        Check(!session.Physics.GetLayerCollision(8,0),"layer pair");
        near.Enabled=false;
        Check(Physics.OverlapSphere(new(0,0,4),1).Length==0,"inactive query");
        Input.BindButton("Interact",KeyCode.E);
        Input.Sample(["E"]);
        Check(Input.GetButtonDown("Interact") && Input.GetButton("Interact"),"input down");
        Input.Sample([]);
        Check(Input.GetButtonUp("Interact"),"input up");
        var pool = new ObjectPool<List<int>>(1, ()=>[], items=>items.Clear());
        if (!pool.TryRent(out var first)) throw new InvalidOperationException();
        first.Add(42);
        Check(!pool.TryRent(out _) && pool.Return(first) && !pool.Return(first),"capacity and double release");
        Check(pool.TryRent(out var second) && second==first && second.Count==0,"pool reuse");
        Console.WriteLine("PASS  raycast, nonalloc overlaps, layer filtering, input bindings and object pools");
    }
}
