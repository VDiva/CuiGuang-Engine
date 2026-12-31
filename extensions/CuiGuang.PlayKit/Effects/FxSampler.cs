using System.Globalization;
using System.Numerics;

namespace CuiGuang.PlayKit.Effects;

public readonly record struct FxParticle(int Layer, int Id, float Age, float T, Vector3 Origin, Vector3 Velocity,
    FxMotion Motion, float Radius, float Opacity, uint Color, FxOutput Output, FxLife Curve,float Lifetime)
{
    public Vector3 Position(float secondsAgo=0)
    {
        float t=Math.Max(Age-secondsAgo,0), k=Motion.Drag;
        float d=k<.001f?t:(1-MathF.Exp(-k*t))/k;
        var force=new Vector3(Motion.Wind,Motion.Gravity,0);
        float inertia=k<.001f?t*t*.5f:(t-d)/k;
        float travel=Curve.Travel(t/Lifetime)*Lifetime;
        var position=Origin+Velocity*(k<.001f?travel:(1-MathF.Exp(-k*travel))/k)+force*inertia;
        if(Motion.Curl!=0)
            position+=new Vector3(MathF.Sin(Id+4*t),0,MathF.Cos(Id-4*t))*Math.Min(1,t*3)*Motion.Curl;
        // Evaluate at the requested age, including trail samples, without integrating previous frames.
        if(Motion.Updates.Count==0)return position;
        foreach(var update in Motion.Updates)
        {
            if(!update.Enabled || (update.Strength==0 && update.Kind!=FxUpdateKind.PlaneReflect))continue;
            var vector=new Vector3(update.X,update.Y,update.Z);
            float amount=update.Strength*t;
            switch(update.Kind)
            {
                case FxUpdateKind.Vortex:
                    if(t==0)break;
                    var (sin,cos)=MathF.SinCos(MathF.Tau*update.Strength*t);
                    float x=position.X-update.X, z=position.Z-update.Z;
                    position.X=update.X+x*cos+z*sin;
                    position.Z=update.Z-x*sin+z*cos;
                    break;
                case FxUpdateKind.Attraction:
                    if(t>0)position=vector+(position-vector)*MathF.Exp(-amount);
                    break;
                case FxUpdateKind.Repulsion:
                    var delta=position-vector;
                    float distance=delta.Length();
                    if(distance>1e-6f)position+=delta*(amount/distance);
                    else
                    {
                        // At the center, spread coincident burst particles around the Y axis.
                        var (dx,dz)=MathF.SinCos(Id*2.3999632f);
                        position+=new Vector3(dx,0,dz)*amount;
                    }
                    break;
                case FxUpdateKind.Drift:
                    position+=vector*amount;
                    break;
                case FxUpdateKind.Acceleration:
                    position+=vector*(.5f*amount*t);
                    break;
                case FxUpdateKind.Sway:
                    position+=vector*MathF.Sin(MathF.Tau*amount);
                    break;
                case FxUpdateKind.Turbulence:
                    // Different phases per particle, with zero displacement at birth.
                    float phase=Id*2.3999632f;
                    float angle=MathF.Tau*amount;
                    static float Wave(float start,float change)=>.5f*(MathF.Sin(start+change)-MathF.Sin(start));
                    position+=vector*new Vector3(Wave(phase,angle),Wave(phase+2,angle*1.37f),Wave(phase+4,angle*.83f));
                    break;
                case FxUpdateKind.Helix:
                    var (hx,hz)=MathF.SinCos(MathF.Tau*amount);
                    position+=vector*new Vector3(hx,MathF.Abs(amount),hz-1);
                    break;
                case FxUpdateKind.PlaneReflect:
                    // Reflect the sampled path, including a zero-gain clamp to the plane.
                    if(position.Y<update.Y)position.Y=update.Y+(update.Y-position.Y)*update.Strength;
                    break;
                case FxUpdateKind.SphereLimit:
                    var offset=position-vector;
                    if(offset.LengthSquared()>update.Strength*update.Strength)
                        position=vector+Vector3.Normalize(offset)*update.Strength;
                    break;
            }
        }
        return position;
    }
}

// Analytical sampling keeps seek, pause and live edits independent of UI frame rate.
public static class FxSampler
{
    public const int PerOutputLimit=700;
    public static IEnumerable<FxParticle> At(FxGraph graph,float seconds)
    {
        if (seconds<0 || seconds>graph.Duration || !float.IsFinite(seconds)) yield break;
        for(int layer=0;layer<graph.Layers.Count;layer++)
        {
            var output=graph.Layers[layer].Draw;
            if (!output.Enabled) continue;
            var curve=graph.Layers[output.From].Life;
            var motion=graph.Layers[curve.From].Move;
            var e=graph.Layers[motion.From].Emit;
            float now=seconds-e.Delay;
            if(now<0 || now>e.Duration+e.Lifetime) continue;
            int n=e.Burst+(int)MathF.Floor(Math.Min(now,e.Duration)*e.Rate);
            var mesh=e.Shape==FxShape.Mesh?new FxMesh(e.Triangles):null;
            uint a=uint.Parse(curve.Start.AsSpan(1),NumberStyles.HexNumber,CultureInfo.InvariantCulture);
            uint b=uint.Parse(curve.End.AsSpan(1),NumberStyles.HexNumber,CultureInfo.InvariantCulture);
            for(int i=Math.Max(0,n-PerOutputLimit);i<n;i++)
            {
                float birth=i<e.Burst ? 0 : (i-e.Burst+1)/e.Rate;
                float age=now-birth;
                if(age<0 || age>=e.Lifetime) continue;
                uint seed=unchecked((uint)(graph.Seed*37+motion.From*2753+i*4813));
                float Unit()
                {
                    seed=unchecked(1664525*seed+1013904223);
                    return (seed>>8)/16777216f;
                }
                float theta=Unit()*MathF.Tau, ct=MathF.Cos(theta),st=MathF.Sin(theta);
                float y=e.Shape==FxShape.Sphere?2*Unit()-1:1-(1-MathF.Cos(e.Spread*MathF.PI/180))*Unit();
                float s=MathF.Sqrt(Math.Max(0,1-y*y));
                Vector3 direction=new(s*ct,y,s*st);
                Vector3 shape=e.Shape switch
                {
                    FxShape.Sphere=>direction,
                    FxShape.Box=>new(2*Unit()-1,2*Unit()-1,2*Unit()-1),
                    FxShape.Cone=>new Vector3(ct,0,st)*MathF.Sqrt(Unit()),
                    FxShape.Mesh=>mesh!.Sample(Unit(),Unit(),Unit()),
                    FxShape.Ring=>new(ct,0,st),
                    FxShape.Line=>new(2*Unit()-1,0,0),
                    _=>Vector3.Zero
                };
                float phase=birth*5;
                Vector3 path=e.Path switch
                {
                    FxPath.Orbit=>new(1.6f*MathF.Cos(phase),.3f*MathF.Sin(phase*2),1.6f*MathF.Sin(phase)),
                    FxPath.Slash=>new(2.5f*MathF.Cos(phase),1.4f*MathF.Sin(phase),.6f*MathF.Cos(phase*2)),
                    _=>Vector3.Zero
                };
                float t=age/e.Lifetime;
                float blend=FxLife.Value(curve.ColorMix,t);
                uint Blend(int shift)
                {
                    int lo=(int)(a>>shift)&255,hi=(int)(b>>shift)&255;
                    return (uint)(lo+(hi-lo)*blend)<<shift;
                }
                yield return new(layer,i,age,t,new Vector3(e.X,e.Y,e.Z)+shape*e.Radius+path,
                    direction*e.Speed*(.6f+Unit()*.6f),motion,output.Scale*FxLife.Value(curve.Size,t),
                    FxLife.Value(curve.Opacity,t),Blend(16)|Blend(8)|Blend(0),output,curve,e.Lifetime);
            }
        }
    }
}

public static class FxPresets
{
    public static IReadOnlyList<string> Names { get; } = ["焰心与余烬","冲击爆破","月弧刀光","霜印法阵","晶体溶解","星尘环流","螺旋汇聚","流光喷泉"];
    public static FxGraph Create(int index)
    {
        var graph=new FxGraph();
        FxLayer Make(string name,FxStyle style,string start,string end,float rate,float life,float scale,float speed,int burst=0)
        {
            var row=graph.Add(name,style);
            row.Life.Start=start; row.Life.End=end;
            row.Emit.Rate=rate; row.Emit.Lifetime=life; row.Emit.Speed=speed; row.Emit.Burst=burst;
            row.Draw.Scale=scale;
            return row;
        }
        FxLayer Flash(string name,FxStyle style,string start,string end,float scale,float life)
        {
            var r=Make(name,style,start,end,0,life,scale,0,1);
            r.Emit.Shape=FxShape.Point; r.Move.Gravity=r.Move.Curl=0;
            r.Life.Size=[.03f,.64f,.87f,.96f,1];
            r.Life.Opacity=[1,.95f,.7f,.3f,0];
            return r;
        }
        switch(index)
        {
            case 0:
                var smoke=Make("烟羽",FxStyle.Smoke,"#876961","#445E70",14,2.3f,1.15f,1.55f);
                smoke.Emit.Y=.65f; smoke.Move.Gravity=.15f; smoke.Move.Wind=.3f;
                smoke.Life.Size=[.2f,.5f,.8f,1,1.3f]; smoke.Life.Opacity=[0,.35f,.3f,.2f,0];
                var flame=Make("焰心",FxStyle.Glow,"#FFF7BA","#FF3808",100,.94f,.42f,2.9f);
                flame.Life.ColorMix=[.1f,.42f,.86f,1,1]; flame.Life.Speed=[1.8f,.94f,1,.62f,.35f];
                flame.Emit.Radius=.42f; flame.Emit.Spread=12;
                flame.Life.Size=[1,.92f,.8f,.45f,0]; flame.Life.Opacity=[1,.95f,.7f,.3f,0];
                var embers=Make("余烬",FxStyle.Streak,"#FFF498","#FF6721",28,1.36f,.03f,3.7f);
                embers.Draw.Tail=.055f; embers.Emit.Spread=30;
                break;
            case 1:
                graph.Duration=2.5f;
                Flash("冲击",FxStyle.Shockwave,"#FFF3AD","#F3470F",3.7f,1.1f);
                var fog=Make("尘雾",FxStyle.Smoke,"#EC875C","#42383D",0,2.3f,1.18f,2.2f,46);
                fog.Emit.Shape=FxShape.Sphere; fog.Emit.Y=1; fog.Move.Drag=.95f;
                fog.Life.Opacity=[.6f,.45f,.23f,.1f,0];
                var sparks=Make("火星",FxStyle.Streak,"#FFFFFF","#F86720",0,1.45f,.04f,6.8f,118);
                sparks.Emit.Shape=FxShape.Sphere; sparks.Emit.Y=1; sparks.Move.Gravity=-6; sparks.Draw.Tail=.07f;
                break;
            case 2:
                var blade=Make("弧光",FxStyle.Ribbon,"#EAFFFF","#49BBFA",150,.46f,.3f,0);
                blade.Emit.Shape=FxShape.Point; blade.Emit.Path=FxPath.Slash; blade.Emit.Y=1;
                blade.Move.Gravity=blade.Move.Curl=0; blade.Life.Size=[.18f,1,.56f,.18f,0];
                blade.Life.Opacity=[1,.97f,.62f,.3f,0];
                var snow=Make("碎星",FxStyle.Spark,"#F4FFFF","#4382FF",56,.64f,.07f,.64f);
                snow.Emit.Path=FxPath.Slash; snow.Emit.Y=1; snow.Move.Gravity=-2.4f;
                graph.Duration=3.6f;
                break;
            case 3:
                var glyph=Flash("地面刻印",FxStyle.Decal,"#B9FFF1","#6464FF",2.3f,4);
                glyph.Life.Size=[.32f,.92f,1,1,1]; glyph.Life.Opacity=[.1f,1,1,.96f,0];
                var ice=Make("冰尘",FxStyle.Spark,"#E0FFFC","#26BCFF",56,1,.084f,2.2f);
                ice.Emit.Radius=2; ice.Emit.Spread=5;
                break;
            case 4:
                var gem=Flash("溶解",FxStyle.Dissolve,"#37FBC4","#3576E4",1.28f,3);
                gem.Emit.Y=1.1f; gem.Life.Size=[1,1,1,1,1]; gem.Life.Opacity=[1,1,1,1,1];
                var bits=Make("剥落",FxStyle.Spark,"#D3FFF9","#54CAFF",66,1,.065f,2);
                bits.Emit.Shape=FxShape.Box; bits.Emit.Y=1.1f; bits.Emit.Radius=.9f;
                break;
            case 5:
                var orbit=Make("环流",FxStyle.Glow,"#9DFFF2","#9158FF",162,.95f,.23f,.4f);
                orbit.Emit.Path=FxPath.Orbit; orbit.Emit.Y=.6f; orbit.Move.Gravity=1.3f;
                var trail=Make("晶尘",FxStyle.Spark,"#D6FFF8","#888AFE",1,1,.06f,0);
                trail.Move.From=0; trail.Move.Gravity=1.1f;
                break;
            case 6:
                foreach(int sign in new[]{-1,1})
                {
                    var helix=Make(sign>0?"蓝焰":"金尘",FxStyle.Streak,sign>0?"#74EFFF":"#FFBC50",
                        sign>0?"#8375FF":"#FF5644",92,2.4f,.044f,1.5f);
                    helix.Emit.X=sign*1.65f; helix.Emit.Radius=.18f; helix.Emit.Spread=9;
                    helix.Move.Gravity=helix.Move.Drag=helix.Move.Curl=0;
                    helix.Move.Updates.Add(new(){Kind=FxUpdateKind.Vortex,Strength=.72f});
                    helix.Move.Updates.Add(new(){Kind=FxUpdateKind.Attraction,Strength=.85f,Y=2.7f});
                }
                break;
            case 7:
                var fountain=Make("环形水束",FxStyle.Streak,"#D3FFFF","#378BFF",130,1.75f,.035f,3.8f);
                fountain.Emit.Shape=FxShape.Ring; fountain.Emit.Radius=.45f; fountain.Emit.Spread=7;
                fountain.Move.Gravity=fountain.Move.Curl=fountain.Move.Drag=0;
                fountain.Move.Updates.Add(new(){Kind=FxUpdateKind.Repulsion,Strength=.55f});
                fountain.Move.Updates.Add(new(){Kind=FxUpdateKind.Acceleration,Y=-5.6f});
                fountain.Move.Updates.Add(new(){Kind=FxUpdateKind.PlaneReflect,Strength=.22f});
                fountain.Draw.Tail=.082f;
                var mist=Make("漂浮微光",FxStyle.Spark,"#FFFAEB","#74EFFF",52,2,.062f,.55f);
                mist.Emit.Shape=FxShape.Line; mist.Emit.Radius=1.2f; mist.Emit.Spread=20;
                mist.Move.Gravity=mist.Move.Curl=0;
                mist.Move.Updates.Add(new(){Kind=FxUpdateKind.Helix,X=.28f,Y=.48f,Z=.28f,Strength=.65f});
                mist.Move.Updates.Add(new(){Kind=FxUpdateKind.Turbulence,X=.3f,Y=.25f,Z=.3f,Strength=1.22f});
                break;
            default: throw new ArgumentOutOfRangeException(nameof(index));
        }
        graph.Validate();
        return graph;
    }
}
