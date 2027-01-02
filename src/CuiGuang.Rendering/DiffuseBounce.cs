using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // Only explicitly selected lights trace rays. Reuse local-space geometry
    // across rigid motion and sample the current transform and material each frame.
    readonly Dictionary<GameObject,RadianceComponent> _radiantOwners = new();
    readonly ConditionalWeakTable<Mesh,TriangleBlocks> _bounceBlocks = new();
    public int ActiveBounceLights { get; private set; }
    public int ActiveEmissionLights { get; private set; }
    int _bounceRayBudget;
    public int BounceRaysTraced { get; private set; }

    void QueueRadiance(GameObject owner, RadianceComponent settings, Vector3 eye)
    {
        if (settings.BounceStrength > 0) _radiantOwners[owner] = settings;
        int index = settings.EmissionSlot;
        if ((uint)index >= owner.Meshes.Count || !(settings.Flux > 0 && settings.Range > 0) ||
            owner.GetComponent<MeshRendererComponent>() is { Enabled: false }) return;
        var slot = owner.MaterialSlots.GetValueOrDefault(index);
        if (slot?.AlphaMode == MaterialAlphaMode.Overlay) return;
        float emission = slot is { Emission: >= 0 } ? slot.Emission : owner.Meshes[index].Material.Emission;
        if (slot?.Animation is { PulseHz: > 0 } fx)
            emission *= .5f + .5f * MathF.Cos(MathF.Tau * _surfaceTime * fx.PulseHz);
        var tint = slot?.Tint ?? owner.Tint;
        var flux = Positive(settings.Color) * new Vector3(tint.X,tint.Y,tint.Z) *
                   (Bounded(emission * settings.Flux,0,1e5f)*Unit(tint.W));
        var centre = Vector3.Transform(settings.Offset,owner.World);
        if (!float.IsFinite(centre.LengthSquared()) || !(flux.LengthSquared() > 1e-10f)) return;
        AddRadianceLight(owner,eye,centre,flux,Math.Min(settings.Range,1000),false);
        ActiveEmissionLights++;
    }

    void AddRadianceLight(GameObject owner, Vector3 eye, Vector3 centre, Vector3 flux, float radius, bool bounce,
        Vector3 normal = default, Vector4? filter = null)
    {
        float cost = (.25f+Vector3.DistanceSquared(eye,centre))/(radius*MathF.Sqrt(Math.Max(.01f,flux.Length())));
        // Never let secondary sources displace a direct light in the 64-light list.
        // Reuse the cone attenuation in both surface and volume shaders.
        // A 180-degree source emits only into the hemisphere of the hit;
        // real spotlights are limited to 179 degrees.
        _pendingLights.Add((bounce ? float.MaxValue : cost, _pendingLights.Count, owner, new LocalLight {
            Filter = filter ?? new Vector4(9,1,1,0),
            PositionRange = new(centre,radius), RadianceInner = new(flux,bounce ? .48f : 0),
            AxisOuter = bounce ? new(normal,0) : new(0,0,0,-2)
        }, false, default, default, null, null));
    }

    void CollectIndirectLights(Vector3 eye)
    {
        if (_radiantOwners.Count == 0) return;
        int direct = _pendingLights.Count;
        int budget = Math.Min(12,MaxLocalLights-direct);
        // On capped profiles spend rays first on nearby, bright sources.
        if(_bounceRayBudget>0 && direct>1)
            _pendingLights.Sort(static (a,b)=>a.Cost==b.Cost ? a.Order.CompareTo(b.Order) : a.Cost.CompareTo(b.Cost));
        for (int i=0; i<direct && budget>0; i++)
        {
            var source=_pendingLights[i];
            if (!_radiantOwners.TryGetValue(source.Owner,out var settings)) continue;
            var light=source.Light;
            var p=light.PositionRange;
            var origin=new Vector3(p.X,p.Y,p.Z);
            var axis=new Vector3(light.AxisOuter.X,light.AxisOuter.Y,light.AxisOuter.Z);
            bool spot=light.AxisOuter.W > -1;
            var right = spot ? Vector3.Normalize(Vector3.Cross(axis,Math.Abs(axis.Y)<.98f?Vector3.UnitY:Vector3.UnitZ)) : Vector3.UnitX;
            var up = spot ? Vector3.Cross(axis,right) : Vector3.UnitZ;
            int count=Math.Clamp(settings.BounceSamples,0,12);
            if(_bounceRayBudget>0)
                count=Math.Min(count,(_bounceRayBudget-BounceRaysTraced)/(settings.ClipBounce?2:1));
            if(count<=0) continue;
            var doors=Photometry.Doors(source.Fixture as RectLightComponent);
            var distribution=Distribution(source.Fixture);
            Vector3 rightAxis=new(source.Right.X,source.Right.Y,source.Right.Z);
            Vector3 upAxis=new(source.Up.X,source.Up.Y,source.Up.Z);
            float radius=Bounded(settings.BounceRadius,.05f,40,3);
            for(int j=0;j<count && budget>0;j++)
            {
                float z=1-(j+.5f)/count*(spot ? 1-light.AxisOuter.W : 2);
                var (sn,cs)=MathF.SinCos(2.3999632f*j);
                var d=(spot ? axis : Vector3.UnitY)*z+(cs*right+sn*up)*MathF.Sqrt(Math.Max(0,1-z*z));
                float filter=Photometry.Filter(d,axis,rightAxis,upAxis,doors,distribution);
                if(filter<=0) continue;
                float distance=p.W;
                BounceRaysTraced++;
                if(!TraceDiffuse(origin,d,ref distance,out var normal,out var albedo)) continue;
                float fade=1-distance*distance/(p.W*p.W);
                var rgb=light.RadianceInner;
                float cone=spot?Math.Clamp((z-light.AxisOuter.W)/Math.Max(.001f,rgb.W-light.AxisOuter.W),0,1):1;
                float energy=Bounded(settings.BounceStrength,0,4)*fade*fade*cone*
                    Math.Abs(Vector3.Dot(normal,d))/count;
                var flux=albedo*new Vector3(rgb.X,rgb.Y,rgb.Z)*(energy*filter);
                if (!(flux.LengthSquared()>.000001f)) continue;
                var patch=origin+d*distance+normal*Math.Min(radius*.02f,.03f);
                float reach=radius;
                if(settings.ClipBounce)
                {
                    BounceRaysTraced++;
                    TraceDiffuse(patch,normal,ref reach,out _,out _);
                    if(reach<.025f) continue;
                }
                AddRadianceLight(source.Owner,eye,patch,flux,reach,true,normal,light.Filter);
                budget--; ActiveBounceLights++;
            }
        }
    }

    static bool HitsBox(Vector3 p,Vector3 d,Vector3 lo,Vector3 hi,float limit)
    {
        var a=(lo-p)*d; var b=(hi-p)*d;
        var l=Vector3.Min(a,b);var h=Vector3.Max(a,b);
        return Math.Max(0,Math.Max(l.X,Math.Max(l.Y,l.Z))) <= Math.Min(limit,Math.Min(h.X,Math.Min(h.Y,h.Z)));
    }

    sealed class TriangleBlocks
    {
        public const int Size=96;
        public readonly (Vector3 Lo,Vector3 Hi)[] Boxes;
        public TriangleBlocks(Mesh mesh)
        {
            var ix=mesh.Indices;
            var verts=mesh.FrameVertices;
            Boxes=new (Vector3,Vector3)[(ix.Length+Size-1)/Size];
            for(int i=0;i<Boxes.Length;i++)
            {
                var lo=new Vector3(float.MaxValue);var hi=-lo;
                for(int j=i*Size;j<Math.Min(ix.Length,(i+1)*Size);j++){
                    var v=verts[ix[j]].Position;
                    lo=Vector3.Min(lo,v);hi=Vector3.Max(hi,v);
                }
                Boxes[i]=(lo,hi);
            }
        }
    }

    // Local rigid surfaces only. Skip vertex-animated geometry rather than
    // reading skinned vertices back from the GPU or testing a stale bind pose.
    bool TraceDiffuse(Vector3 origin,Vector3 direction,ref float nearest,out Vector3 normal,out Vector3 color)
        => TraceDiffuse(origin,direction,ref nearest,out normal,out color,out _);

    bool TraceDiffuse(Vector3 origin,Vector3 direction,ref float nearest,out Vector3 normal,out Vector3 color,out int hit)
    {
        normal=color=default;
        hit=-1;
        bool found=false;
        for(int i=0;i<_itemCount;i++)
        {
            ref readonly var item=ref _items[i];
            var mesh=item.Mesh.Source;
            if(item.Graphic!=null || item.Model==SurfaceModel.Water || mesh.Pose!=null ||
                item.Mesh.Revision!=0 || item.Slot?.AlphaMode==MaterialAlphaMode.Blend || item.Clusters!=null) continue;
            var world=_bounds[i].World;
            var inv=Matrix4x4.Transpose(item.Normal);
            var p=Vector3.TransformNormal(origin-world.Translation,inv);
            var d=Vector3.TransformNormal(direction,inv);
            static float Inv(float n)=>Math.Abs(n)<1e-10f?1e20f:1/n;
            Vector3 recip=new(Inv(d.X),Inv(d.Y),Inv(d.Z));
            var b=_bounds[i];
            if(!HitsBox(p,recip,b.Center-b.Extents,b.Center+b.Extents,nearest))continue;
            var blocks=_bounceBlocks.GetValue(mesh,static m=>new TriangleBlocks(m)).Boxes;
            var verts=mesh.FrameVertices;var ix=mesh.Indices;
            for(int k=0;k<blocks.Length;k++)
            {
                if(!HitsBox(p,recip,blocks[k].Lo,blocks[k].Hi,nearest))continue;
                int end=Math.Min(ix.Length,(k+1)*TriangleBlocks.Size);
                for(int j=k*TriangleBlocks.Size;j+2<end;j+=3)
                {
                    ref readonly var a=ref verts[ix[j]];
                    ref readonly var u=ref verts[ix[j+1]];
                    ref readonly var v=ref verts[ix[j+2]];
                    var ab=u.Position-a.Position;var ac=v.Position-a.Position;
                    var h=Vector3.Cross(d,ac);float det=Vector3.Dot(h,ab);
                    if(Math.Abs(det)<1e-9f)continue;
                    var r=p-a.Position;float x=Vector3.Dot(r,h)/det;
                    if(x<0||x>1)continue;
                    var q=Vector3.Cross(r,ab);float y=Vector3.Dot(d,q)/det;
                    if(y<0||x+y>1)continue;
                    float t=Vector3.Dot(ac,q)/det;
                    if(!(t>.015f&&t<nearest))continue;
                    var tint=item.Slot?.Tint??item.Owner.Tint;
                    var rgb=(a.Color*(1-x-y)+u.Color*x+v.Color*y)*tint;
                    var hitColor=Vector3.Clamp(new(rgb.X,rgb.Y,rgb.Z),Vector3.Zero,Vector3.One);
                    if(item.Slot?.Albedo is {Valid:true} map){
                        var uv=(a.UV*(1-x-y)+u.UV*x+v.UV*y)*item.Slot.Tiling+item.Slot.Offset;
                        int col=(int)((uv.X-MathF.Floor(uv.X))*map.Width);
                        int row=(int)((uv.Y-MathF.Floor(uv.Y))*map.Height);
                        int at=4*(Math.Clamp(row,0,map.Height-1)*map.Width+Math.Clamp(col,0,map.Width-1));
                        rgb.W*=map.Bgra[at+3]/255f;
                        hitColor*=new Vector3(map.Bgra[at+2],map.Bgra[at+1],map.Bgra[at])/255;
                    }
                    if (item.Slot?.AlphaMode!=MaterialAlphaMode.Opaque && rgb.W<(item.Slot?.AlphaCutoff??.5f)) continue;
                    normal=Vector3.Normalize(Vector3.TransformNormal(Vector3.Cross(ab,ac),item.Normal));
                    if(Vector3.Dot(normal,direction)>0)normal=-normal;
                    color=hitColor*hitColor*(1-Unit(MetalFactor(item.Owner,item.Index,item.Slot)));
                    nearest=t;found=true;hit=i;
                }
            }
        }
        return found;
    }
}
