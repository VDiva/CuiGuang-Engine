using C = CuiGuang.Core;
using N = System.Numerics.Vector3;
using System.Runtime.CompilerServices;

namespace UnityEngine;

public enum QueryTriggerInteraction { UseGlobal, Ignore, Collide }

public struct LayerMask
{
    public int value { get;set; }
    public static implicit operator int(LayerMask mask)=>mask.value;
    public static implicit operator LayerMask(int value)=>new(){value=value};
    static readonly string[] names = ["Default","TransparentFX","Ignore Raycast","","Water","UI"];
    public static int NameToLayer(string layerName)=>string.IsNullOrEmpty(layerName)?-1:Array.IndexOf(names,layerName);
    public static string LayerToName(int layer)=>(uint)layer<names.Length?names[layer]:"";
    public static int GetMask(params string[] layerNames)
    {
        int mask=0;
        foreach(var name in layerNames) if(NameToLayer(name) is int layer && layer>=0) mask |= 1<<layer;
        return mask;
    }
}

public struct Ray
{
    Vector3 heading;
    public Vector3 origin {get;set;}
    public Vector3 direction {readonly get=>heading;set=>heading=value.normalized;}
    public Ray(Vector3 origin,Vector3 direction){this.origin=origin;heading=direction.normalized;}
    public readonly Vector3 GetPoint(float distance)=>origin+direction*distance;
}

public struct RaycastHit
{
    public Collider collider {get;internal set;}
    public Vector3 point {get;set;}
    public Vector3 normal {get;set;}
    public float distance {get;set;}
    public readonly Rigidbody? rigidbody => collider?.attachedRigidbody;
    public readonly Transform? transform => rigidbody?.transform ?? collider?.transform;
}

public static class Physics
{
    public const int AllLayers=-1, IgnoreRaycastLayer=1<<2, DefaultRaycastLayers=~IgnoreRaycastLayer;
    sealed class Settings
    {
        public readonly int[] Ignore=new int[32];
        public bool Triggers=true;
    }
    static readonly ConditionalWeakTable<C.PlaySession,Settings> preferences=new();
    static Settings Current=>preferences.GetOrCreateValue(GameObject.Current);
    public static bool queriesHitTriggers {get=>Current.Triggers;set=>Current.Triggers=value;}
    public static bool GetIgnoreLayerCollision(int layer1,int layer2)
    {
        if ((uint)layer1>=32 || (uint)layer2>=32) throw new ArgumentOutOfRangeException();
        return (Current.Ignore[layer1]&(1<<layer2))!=0;
    }
    public static void IgnoreLayerCollision(int layer1,int layer2,bool ignore=true)
    {
        if ((uint)layer1>=32 || (uint)layer2>=32) throw new ArgumentOutOfRangeException();
        var masks=Current.Ignore;
        if(ignore){masks[layer1]|=1<<layer2;masks[layer2]|=1<<layer1;}
        else {masks[layer1]&=~(1<<layer2);masks[layer2]&=~(1<<layer1);}
    }
    internal static bool Ignored(C.PlaySession session,C.GameObject a,C.GameObject b) =>
        preferences.TryGetValue(session,out var settings) &&
        (settings.Ignore[(a.UnitySource?.Layer??0)&31] & (1<<(b.UnitySource?.Layer??0)))!=0;

    // Use the same world-space sphere and box bounds as the simulation.
    static bool Hit(in C.Physics.Bounds box,N origin,N d,out float distance,out N normal)
    {
        N p=origin-box.Center;
        normal=default;
        distance=0;
        if(box.Sphere)
        {
            float b=N.Dot(p,d), c=p.LengthSquared()-box.Half.X*box.Half.X;
            float det=b*b-c;
            if(c<0 || b>=0 || det<0) return false;
            distance=-b-MathF.Sqrt(det);
            normal=N.Normalize(p+d*distance);
            return distance>=0;
        }
        float near=float.NegativeInfinity, far=float.PositiveInfinity;
        int side=0;
        for(int i=0;i<3;i++)
        {
            if(MathF.Abs(d[i])<1e-9f)
            {
                if(MathF.Abs(p[i])>box.Half[i]) return false;
                continue;
            }
            float t0=(-box.Half[i]-p[i])/d[i], t1=(box.Half[i]-p[i])/d[i];
            if(t1<t0)(t0,t1)=(t1,t0);
            if(t0>near){near=t0;side=i;}
            far=Math.Min(far,t1);
            if(far<near) return false;
        }
        if(near<0) return false;
        normal[side]=d[side]>0?-1:1;
        distance=near;
        return true;
    }

    static bool Include(QueryTriggerInteraction mode)=> mode==QueryTriggerInteraction.Collide ||
        mode==QueryTriggerInteraction.UseGlobal && queriesHitTriggers;
    static bool Filter(C.GameObject obj,int mask)=>obj.Components.Count!=0 &&
        (mask & (1<<(obj.UnitySource?.Layer??0)))!=0 && obj.ActiveInHierarchy;

    public static bool Raycast(Vector3 origin,Vector3 direction,out RaycastHit hitInfo,float maxDistance=float.PositiveInfinity,
        int layerMask=DefaultRaycastLayers,QueryTriggerInteraction queryTriggerInteraction=QueryTriggerInteraction.UseGlobal)
        => Raycast(new Ray(origin,direction),out hitInfo,maxDistance,layerMask,queryTriggerInteraction);
    public static bool Raycast(Vector3 origin,Vector3 direction,float maxDistance=float.PositiveInfinity,
        int layerMask=DefaultRaycastLayers,QueryTriggerInteraction queryTriggerInteraction=QueryTriggerInteraction.UseGlobal)
        => Raycast(origin,direction,out _,maxDistance,layerMask,queryTriggerInteraction);
    public static bool Raycast(Ray ray,float maxDistance=float.PositiveInfinity,int layerMask=DefaultRaycastLayers,
        QueryTriggerInteraction queryTriggerInteraction=QueryTriggerInteraction.UseGlobal)
        => Raycast(ray,out _,maxDistance,layerMask,queryTriggerInteraction);
    public static bool Raycast(Ray ray,out RaycastHit hitInfo,float maxDistance=float.PositiveInfinity,
        int layerMask=DefaultRaycastLayers,QueryTriggerInteraction queryTriggerInteraction=QueryTriggerInteraction.UseGlobal)
    {
        hitInfo=default;
        if(!(maxDistance>=0) || !(ray.direction.sqrMagnitude>0)) return false;
        bool triggers=Include(queryTriggerInteraction);
        foreach(var owner in GameObject.Current.Scene.Objects)
        {
            if (!Filter(owner,layerMask)) continue;
            foreach(var component in owner.Components)
            {
                if(component is not C.ColliderComponent {Enabled:true} col || (!triggers && col.Trigger)) continue;
                if(!Hit(C.Physics.Bounds.From(owner,col),ray.origin,ray.direction,out var t,out var n) || !(t<=maxDistance)) continue;
                maxDistance=t;
                hitInfo=new(){collider=(Collider)GameObject.Wrap(owner).View(col)!,distance=t,normal=n,point=ray.GetPoint(t)};
            }
        }
        return hitInfo.collider!=null;
    }
    public static bool Linecast(Vector3 start,Vector3 end,out RaycastHit hitInfo,int layerMask=DefaultRaycastLayers,
        QueryTriggerInteraction queryTriggerInteraction=QueryTriggerInteraction.UseGlobal)
        => Raycast(start,end-start,out hitInfo,(end-start).magnitude,layerMask,queryTriggerInteraction);
    public static bool Linecast(Vector3 start,Vector3 end,int layerMask=DefaultRaycastLayers,
        QueryTriggerInteraction queryTriggerInteraction=QueryTriggerInteraction.UseGlobal)
        => Linecast(start,end,out _,layerMask,queryTriggerInteraction);

    public static Collider[] OverlapSphere(Vector3 position,float radius,int layerMask=AllLayers,
        QueryTriggerInteraction queryTriggerInteraction=QueryTriggerInteraction.UseGlobal)
    {
        List<Collider> results=[];
        Overlaps(position,radius,layerMask,queryTriggerInteraction,null,results);
        return results.ToArray();
    }
    public static int OverlapSphereNonAlloc(Vector3 position,float radius,Collider[] results,int layerMask=AllLayers,
        QueryTriggerInteraction queryTriggerInteraction=QueryTriggerInteraction.UseGlobal) =>
        Overlaps(position,radius,layerMask,queryTriggerInteraction,results,null);
    public static bool CheckSphere(Vector3 position,float radius,int layerMask=DefaultRaycastLayers,
        QueryTriggerInteraction queryTriggerInteraction=QueryTriggerInteraction.UseGlobal) =>
        Overlaps(position,radius,layerMask,queryTriggerInteraction,null,null)!=0;

    static int Overlaps(N point,float r,int mask,QueryTriggerInteraction mode,Collider[]? buffer,List<Collider>? list)
    {
        if(!(r>=0)||buffer?.Length==0)return 0;
        bool triggers=Include(mode);
        int count=0;
        foreach(var owner in GameObject.Current.Scene.Objects)
        {
            if(!Filter(owner,mask)) continue;
            foreach(var component in owner.Components)
            {
                if(component is not C.ColliderComponent {Enabled:true} col || (!triggers && col.Trigger))continue;
                var b=C.Physics.Bounds.From(owner,col);
                var gap=point-b.Center;
                if(!b.Sphere)gap-=N.Clamp(gap,-b.Half,b.Half);
                float radius=b.Sphere?r+b.Half.X:r;
                if(gap.LengthSquared()>radius*radius)continue;
                if(buffer==null && list==null)return 1;
                var collider=(Collider)GameObject.Wrap(owner).View(col)!;
                if(buffer!=null)buffer[count]=collider;
                else list!.Add(collider);
                if(++count==buffer?.Length)return count;
            }
        }
        return count;
    }
}
