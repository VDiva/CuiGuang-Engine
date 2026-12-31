using CuiGuang.Core;
using U=UnityEngine;
using UnityEngine.Pool;

static class QueryChecks
{
    static void Check(bool ok,string message)
    {
        if(!ok) throw new Exception(message);
    }
    internal static void Run()
    {
        using var session=new PlaySession(new Scene());
        session.Start();
        var far=new U.GameObject("far");
        far.transform.position=new(0,0,8);
        var box=far.AddComponent<U.BoxCollider>();
        box.size=new(2,2,2);
        var near=new U.GameObject("near"){layer=8};
        near.transform.position=new(0,0,4);
        var ball=near.AddComponent<U.SphereCollider>();
        ball.radius=1;
        var ray=new U.Ray(default,new(0,0,2));
        Check(U.Physics.Raycast(ray,out var hit) && hit.collider==ball && hit.distance==3 && hit.normal.z==-1,"nearest sphere");
        Check(U.Physics.Raycast(ray,out hit,8,1) && hit.collider==box && hit.distance==7,"mask");
        Check(!U.Physics.Linecast(default,new(0,0,2)) && !U.Physics.Raycast(default,U.Vector3.zero),"short ray");
        ball.isTrigger=true;
        Check(U.Physics.Raycast(ray,out hit,20,-1,U.QueryTriggerInteraction.Ignore) && hit.collider==box,"ignore trigger");
        var buffer=new U.Collider[1];
        Check(U.Physics.OverlapSphereNonAlloc(new(0,0,3),.5f,buffer)==1 && buffer[0]==ball,"sphere nonalloc");
        Check(U.Physics.OverlapSphere(new(0,0,6),2).Length==2,"overlap sphere");
        U.Physics.IgnoreLayerCollision(0,8);
        Check(U.Physics.GetIgnoreLayerCollision(8,0),"layer pair");
        near.SetActive(false);
        Check(!U.Physics.CheckSphere(new(0,0,4),1),"inactive query");
        U.Input.BindButton("Interact",U.KeyCode.E);
        CuiGuang.Input.Sample(["E"]);
        Check(U.Input.GetButtonDown("Interact") && U.Input.GetButton("Interact"),"input down");
        CuiGuang.Input.Sample([]);
        Check(U.Input.GetButtonUp("Interact"),"input up");
        using var pool=new ObjectPool<object>(()=>new(),maxSize:1);
        var first=pool.Get();var second=pool.Get();
        pool.Release(first);pool.Release(second);
        Check(pool.CountAll==1 && pool.Get()==first,"pool reuse");
        pool.Release(first);
        try{pool.Release(first);throw new Exception("double release");}catch(InvalidOperationException){}
        using(ListPool<int>.Get(out var items)) items.Add(42);
        using(ListPool<int>.Get(out var again)) Check(again.Count==0,"pool clear");
        Console.WriteLine("PASS  raycast, linecast, nonalloc overlaps, layer filtering, input bindings and object pools");
    }
}
