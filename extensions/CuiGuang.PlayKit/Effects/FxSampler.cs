using System.Globalization;
using System.Numerics;

namespace CuiGuang.PlayKit.Effects;

public readonly record struct FxParticle(int Layer, int Id, float Age, float T, Vector3 Origin, Vector3 Velocity,
    FxMotion Motion, float Radius, float Opacity, uint Color, FxOutput Output, FxLife Curve,float Lifetime)
{
    public float EmissionScale {get;init;} = 1;
    public float SpeedPick {get;init;} = 1;
    internal Vector3 LocalCorrection {get;init;}
    internal float AnchorTime {get;init;}
    public Vector3 Position(float secondsAgo=0)=>Position(secondsAgo,false)+LocalCorrection;
    internal Vector3 Position(float secondsAgo,bool beforeReflection)
    {
        float t=Math.Max(Age-secondsAgo,0), k=Motion.Drag;
        float d=k<.001f?t:(1-MathF.Exp(-k*t))/k;
        var force=new Vector3(Motion.Wind,Motion.Gravity,0);
        float inertia=k<.001f?t*t*.5f:(t-d)/k;
        // Unit speed is the default. Its integral is the normalized age, including
        // the endpoint clamp. Keep the same multiply by Lifetime for exact seeks.
        float normalized=t/Lifetime;
        float travel=(Curve.SpeedTimes==null && Curve.Shapes.Count==0 && Curve.Speed is [1,1,1,1,1]
            ? Math.Min(normalized,1) : Curve.Travel(normalized,SpeedPick))*Lifetime;
        var position=Origin+Velocity*(k<.001f?travel:(1-MathF.Exp(-k*travel))/k)+force*inertia;
        if(Motion.Curl!=0)
            position+=new Vector3(MathF.Sin(Id+4*t),0,MathF.Cos(Id-4*t))*Math.Min(1,t*3)*Motion.Curl;
        // Evaluate at the requested age, including trail samples, without integrating previous frames.
        if(Motion.Updates.Count==0)return Motion.Warp(position, t, normalized, Id);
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
                    if(beforeReflection)return position;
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
        return Motion.Warp(position, t, normalized, Id);
    }
}

public sealed class FxStats
{
    public int[] Requested {get;}=new int[FxGraph.MaxLayers];
    public int[] Live {get;}=new int[FxGraph.MaxLayers];
    public int Dropped=>Requested.Sum()-Live.Sum();
    public double[] Milliseconds {get;}=new double[FxGraph.MaxLayers];
    internal void Reset(){Array.Clear(Requested);Array.Clear(Live);Array.Clear(Milliseconds);}
}

// Analytical sampling keeps seek, pause and live edits independent of UI frame rate.
public static class FxSampler
{
    public const int PerOutputLimit=700;

    // Extra bursts are merged into the regular stream by birth time. A seek can
    // skip all but the final 700 records, including when every parent spawns 64 children.
    internal readonly struct Schedule(FxEmitter source)
    {
        readonly FxBurst[] events=source.Bursts.Count==0?[]:source.Bursts.OrderBy(b=>b.Time).ToArray();
        int Continuous(float time)=>(int)MathF.Floor(Math.Min(time,source.Duration)*source.Rate);
        public int Count(float time)
        {
            if(time<0)return 0;
            int total=source.Burst+Continuous(time);
            foreach(var burst in events)
            {
                if(burst.Time>time)break;
                total+=burst.Count;
            }
            return total;
        }
        public float Birth(int index)
        {
            index-=source.Burst;
            if(index<0)return 0;
            foreach(var burst in events)
            {
                int before=Continuous(burst.Time);
                if(index<before)break;
                if(index<before+burst.Count)return burst.Time;
                index-=burst.Count;
            }
            return (index+1)/source.Rate;
        }
    }

    internal readonly struct Emitter
    {
        public readonly FxOutput Output;
        public readonly FxLife Curve;
        public readonly FxMotion Motion;
        public readonly FxEmitter Source;
        readonly FxMesh? Mesh;
        readonly int layer;
        readonly int seedBase;
        readonly uint start,end;
        readonly uint[] colors;
        static uint Rgb(string value)=>uint.Parse(value.AsSpan(1),NumberStyles.HexNumber,CultureInfo.InvariantCulture);
        public Emitter(FxGraph graph,int index)
        {
            layer=index;
            Output=graph.Layers[index].Draw;
            Curve=graph.Layers[Output.From].Life;
            Motion=graph.Layers[Curve.From].Move;
            Source=graph.Layers[Motion.From].Emit;
            seedBase=graph.Seed;
            Mesh=Source.Shape==FxShape.Mesh?Source.Surface():null;
            start=Rgb(Curve.Start); end=Rgb(Curve.End);
            colors=Curve.Gradient.Count==0?[]:Curve.Gradient.Select(stop=>Rgb(stop.Color)).ToArray();
        }
        uint Color(float blend)
        {
            uint a=start,b=end;
            float from=0,to=1;
            for(int j=0;j<colors.Length;j++)
            {
                var stop=Curve.Gradient[j];
                if(blend<=stop.Time){b=colors[j];to=stop.Time;break;}
                a=colors[j];from=stop.Time;
            }
            float mix=Math.Clamp((blend-from)/(to-from),0,1);
            uint Blend(int shift)
            {
                int lo=(int)(a>>shift)&255,hi=(int)(b>>shift)&255;
                return (uint)(lo+(hi-lo)*mix)<<shift;
            }
            return Blend(16)|Blend(8)|Blend(0);
        }
        public FxParticle Sample(int i,float birth,float age,Vector3 origin)
        {
            var e=Source;
            uint seed=unchecked((uint)(seedBase*37+Motion.From*2753+i*4813));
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
                FxShape.Mesh=>Mesh!.Sample(Unit(),Unit(),Unit()),
                FxShape.Ring=>new(ct,0,st),
                FxShape.Line=>new(2*Unit()-1,0,0),
                _=>Vector3.Zero
            };
            float phase=birth*5;
            Vector3 path=e.Path switch
            {
                FxPath.Orbit=>new(1.6f*MathF.Cos(phase),.3f*MathF.Sin(phase*2),1.6f*MathF.Sin(phase)),
                FxPath.Slash=>new(2.5f*MathF.Cos(phase),1.4f*MathF.Sin(phase),.6f*MathF.Cos(phase*2)),
                FxPath.Spline=>e.AlongPath(birth),
                _=>Vector3.Zero
            };
            float t=age/e.Lifetime;
            float magnitude=.6f+Unit()*.6f;
            float blend=Curve.Sample(FxChannel.ColorMix,t,Unit());
            return new(layer,i,age,t,origin+new Vector3(e.X,e.Y,e.Z)+shape*e.Radius+path,
                direction*e.Speed*magnitude,Motion,Output.Scale*Curve.Sample(FxChannel.Size,t,Unit()),
                Curve.Sample(FxChannel.Opacity,t,Unit()),Color(blend),Output,Curve,e.Lifetime){SpeedPick=Unit()};
        }

        public int PathHash(float height)
        {
            var e=Source;
            var key=new HashCode();
            key.Add(height);key.Add(seedBase);key.Add(Motion.From);key.Add(Mesh);
            key.Add(e.Shape);key.Add(e.Path);key.Add(e.X);key.Add(e.Y);key.Add(e.Z);
            key.Add(e.PathSeconds);key.Add(e.PathLoop);
            if(e.PathPoints!=null)foreach(float f in e.PathPoints)key.Add(f);
            key.Add(Motion.Field);key.Add(Motion.FieldScale);key.Add(Motion.FieldStrength);key.Add(Motion.FieldData);
            key.Add(Motion.Targets);key.Add(Motion.TargetScale);key.Add(Motion.GatherTime);
            key.Add(e.Radius);key.Add(e.Spread);key.Add(e.Speed);key.Add(e.Lifetime);
            key.Add(e.Burst);key.Add(e.Duration);key.Add(e.Rate);
            foreach(var b in e.Bursts){key.Add(b.Time);key.Add(b.Count);}
            key.Add(Motion.Gravity);key.Add(Motion.Curl);key.Add(Motion.Drag);key.Add(Motion.Wind);
            foreach(var u in Motion.Updates)
            {
                key.Add(u.Kind);key.Add(u.Enabled);key.Add(u.Strength);key.Add(u.X);key.Add(u.Y);key.Add(u.Z);
            }
            key.Add(Curve.Easing);
            foreach(float value in Curve.Speed)key.Add(value);
            if(Curve.SpeedTimes!=null)foreach(float time in Curve.SpeedTimes)key.Add(time);
            if(Curve.Shapes.TryGetValue(FxChannel.Speed,out var envelope))
            {
                foreach(float v in envelope.Incoming)key.Add(v);
                foreach(float v in envelope.Outgoing)key.Add(v);
                if(envelope.InWeight!=null)foreach(float v in envelope.InWeight)key.Add(v);
                if(envelope.OutWeight!=null)foreach(float v in envelope.OutWeight)key.Add(v);
                if(envelope.Lower!=null)foreach(float v in envelope.Lower)key.Add(v);
            }
            return key.ToHashCode();
        }
    }

    readonly record struct Hit(int Id,float Time,Vector3 Position);
    sealed class PlaneEvents
    {
        readonly List<Hit> events=[];
        int processed,signature;
        public Hit[] At(Emitter parent,Schedule schedule,float now,FxEmitter child,FxStats? stats,int layer)
        {
            float height=parent.Motion.Updates.FirstOrDefault(u=>u.Enabled && u.Kind==FxUpdateKind.PlaneReflect)?.Y
                ??child.TriggerHeight;
            lock(events)
            {
                int hash=parent.PathHash(height);
                if(hash!=signature){events.Clear();processed=0;signature=hash;}
                int n=schedule.Count(now),previous=events.Count;
                float life=parent.Source.Lifetime;
                int steps=Math.Clamp((int)MathF.Ceiling(life*30),8,300);
                for(;processed<n;processed++)
                {
                    float birth=schedule.Birth(processed);
                    var particle=parent.Sample(processed,birth,life,default);
                    Vector3 AtAge(float age)=>particle.Position(life-age,true);
                    float above=AtAge(0).Y-height;
                    for(int i=1;i<=steps;i++)
                    {
                        float time=life*i/steps;
                        float next=AtAge(time).Y-height;
                        if(above>=0 && next<=0 && next<above)
                        {
                            float low=life*(i-1)/steps,high=time;
                            for(int k=0;k<10;k++)
                            {
                                float middle=(low+high)*.5f;
                                if(AtAge(middle).Y>height)low=middle;else high=middle;
                            }
                            var pos=AtAge(high);
                            events.Add(new(processed,birth+high,new(pos.X,height,pos.Z)));
                            break;
                        }
                        above=next;
                    }
                }
                if(events.Count!=previous)events.Sort(static (a,b)=>a.Time==b.Time?a.Id.CompareTo(b.Id):a.Time.CompareTo(b.Time));
                int After(float t)
                {
                    int a=0,b=events.Count;
                    while(a<b){int mid=(a+b)/2;if(events[mid].Time<=t)a=mid+1;else b=mid;}
                    return a;
                }
                int start=After(now-child.Lifetime),end=After(now);
                if(stats!=null)stats.Requested[layer]=(end-start)*child.Children;
                start=Math.Max(start,end-(PerOutputLimit+child.Children-1)/child.Children);
                return events.GetRange(start,end-start).ToArray();
            }
        }
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FxEmitter,PlaneEvents> planes=new();

    internal readonly struct Track(FxGraph graph,int index,float seconds)
    {
        readonly FxLayer layer=graph.Layers[index];
        readonly int seed=graph.Seed;
        readonly Vector3 shift=graph.Layers[index].Translation(seconds);
        readonly float scale=graph.Layers[index].At(FxTrackProperty.Scale,seconds);
        readonly float opacity=graph.Layers[index].At(FxTrackProperty.Opacity,seconds);
        readonly float glow=graph.Layers[index].At(FxTrackProperty.Emission,seconds);
        public FxParticle Apply(FxParticle particle)
        {
            var p=FxMaterialBinding.Modulate(particle,seed);
            return layer.Keys.Count==0?p:p with {Origin=p.Origin+shift, Radius=p.Radius*scale,
                Opacity=p.Opacity*opacity,EmissionScale=p.EmissionScale*glow};
        }
    }
    internal static FxParticle Animate(FxGraph graph,float seconds,FxParticle particle)=>
        new Track(graph,particle.Layer,seconds).Apply(particle);
    // Scene simulation can pull an output directly without allocating nested
    // iterator objects or copying the particle through an intermediate event record.
    internal struct LayerSamples
    {
        readonly Emitter output, parent;
        readonly FxLayer? parentLayer;
        readonly Track track;
        readonly Schedule schedule;
        readonly FxStats? stats;
        readonly int layer, batch, end;
        readonly float now, eventAge;
        readonly Hit[]? hits;
        int next, last;
        Vector3 origin;

        public LayerSamples(FxGraph graph,int layer,float seconds,FxStats? stats)
        {
            this.stats=stats;
            this.layer=layer;
            output=new Emitter(graph,layer);
            track=new Track(graph,layer,seconds);
            var e=output.Source;
            bool child=e.ParentOutput>=0;
            if(child && e.Trigger==FxTrigger.SceneHit)return;
            parent=child?new Emitter(graph,e.ParentOutput):output;
            parentLayer=child?graph.Layers[e.ParentOutput]:null;
            batch=child?e.Children:1;
            eventAge=child && e.Trigger==FxTrigger.Death?parent.Source.Lifetime:0;
            now=seconds-parent.Source.Delay-eventAge-(child?e.Delay:0);
            if(now<0)return;
            schedule=new Schedule(parent.Source);
            if(child && e.Trigger==FxTrigger.Plane)
                hits=planes.GetValue(e,static _=>new PlaneEvents()).At(parent,schedule,now,e,stats,layer);
            end=(hits?.Length??schedule.Count(now))*batch;
            next=Math.Max(0,end-PerOutputLimit);
            last=-1;
            if(stats!=null && hits==null)stats.Requested[layer]=end-schedule.Count(now-e.Lifetime)*batch;
        }

        public bool TryNext(out FxParticle particle)
        {
            while(next<end)
            {
                int i=next++;
                int index=i/batch;
                if(hits!=null)
                {
                    var hit=hits[index];
                    if(stats!=null)stats.Live[layer]++;
                    var offset=parentLayer!.Translation(parent.Source.Delay+hit.Time);
                    particle=track.Apply(output.Sample(hit.Id*batch+i%batch,hit.Time,now-hit.Time,hit.Position+offset)
                        with {AnchorTime=parent.Source.Delay+schedule.Birth(hit.Id)});
                    return true;
                }
                float birth=schedule.Birth(index);
                float age=now-birth;
                if(age<0 || age>=output.Source.Lifetime)continue;
                if(parentLayer!=null && last!=index)
                {
                    origin=parent.Sample(index,birth,eventAge,default).Position()+
                        parentLayer.Translation(parent.Source.Delay+birth+eventAge);
                    last=index;
                }
                if(stats!=null)stats.Live[layer]++;
                particle=track.Apply(output.Sample(i,birth,age,origin) with {AnchorTime=parent.Source.Delay+birth});
                return true;
            }
            if(stats!=null)stats.Requested[layer]=Math.Max(stats.Requested[layer],stats.Live[layer]);
            particle=default;
            return false;
        }
    }

    public static IEnumerable<FxParticle> At(FxGraph graph,float seconds)=>At(graph,seconds,null);
    public static IEnumerable<FxParticle> At(FxGraph graph,float seconds,FxStats? stats)
    {
        stats?.Reset();
        if(seconds<0 || seconds>graph.Duration || !float.IsFinite(seconds))yield break;
        for(int layer=0;layer<graph.Layers.Count;layer++)
        {
            if(!graph.Layers[layer].Draw.Enabled)continue;
            long started=stats==null?0:System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                var samples=new LayerSamples(graph,layer,seconds,stats);
                while(samples.TryNext(out var particle))yield return particle;
            }
            finally
            {
                if(stats!=null)stats.Milliseconds[layer]=System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            }
        }
    }
}

public static class FxPresets
{
    public static IReadOnlyList<string> Names { get; } = ["焰心与余烬","冲击爆破","月弧刀光","霜印法阵","晶体溶解","星尘环流","螺旋汇聚","流光喷泉",
        "雷暴晶核","雨落涟漪","三段烟花","彗星轨迹","星座聚形","极光束","雾中水幕"];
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
            case 8:
                var crystal=Flash("悬浮晶核",FxStyle.Mesh,"#D7FDFF","#779CFF",.68f,4);
                crystal.Emit.Y=1.6f;
                crystal.Life.Size=[.9f,1,.84f,1,.9f];crystal.Life.Opacity=[1,1,1,1,1];
                crystal.Move.Updates.Add(new(){Kind=FxUpdateKind.Sway,Y=.15f,Strength=.5f});
                var arcs=Make("电弧",FxStyle.Lightning,"#FFFFFF","#6C3FF1",22,.48f,.042f,6);
                arcs.Emit.Shape=FxShape.Sphere;arcs.Emit.Y=1.6f;arcs.Emit.Duration=4;
                arcs.Draw.Tail=.27f;arcs.Draw.Blend=FxBlend.Additive;
                arcs.Life.Gradient.Add(new(){Time=.43f,Color="#60D9FF"});
                arcs.Life.Opacity=[.2f,1,.3f,1,0];arcs.Life.OpacityTimes=[0,.04f,.19f,.27f,1];
                var lens=Flash("折射",FxStyle.Distortion,"#4F8FFF","#99D8FF",1.78f,2);
                lens.Emit.Y=1.6f;
                break;
            case 9:
                var rain=Make("雨滴",FxStyle.Streak,"#A3D8FF","#AACBE2",16,.95f,.025f,0);
                rain.Emit.Shape=FxShape.Box;rain.Emit.Y=3.8f;rain.Emit.Radius=2.2f;
                rain.Move.Gravity=-17;rain.Move.Curl=rain.Move.Drag=0;rain.Draw.Tail=.042f;
                rain.Move.Updates.Add(new(){Kind=FxUpdateKind.PlaneReflect,Strength=0});
                var ripple=Flash("触地波纹",FxStyle.Shockwave,"#CCF7FF","#57AFFF",.64f,.6f);
                ripple.Emit.ParentOutput=0;ripple.Emit.Trigger=FxTrigger.Plane;ripple.Emit.Children=1;
                break;
            case 10:
                var rockets=Make("三段升空",FxStyle.Streak,"#FFFEDD","#FFAC80",0,.68f,.045f,5.5f,1);
                rockets.Emit.Bursts=[new(){Time=.5f,Count=2},new(){Time=1.19f,Count=3}];
                rockets.Emit.Shape=FxShape.Point;rockets.Emit.Spread=29;rockets.Draw.Tail=.12f;
                var stars=Make("绽放",FxStyle.Streak,"#FFFAE8","#5835BC",0,1.3f,.037f,2.5f);
                stars.Emit.ParentOutput=0;stars.Emit.Children=48;stars.Emit.Shape=FxShape.Sphere;
                stars.Move.Gravity=-2;stars.Draw.Tail=.085f;stars.Draw.Blend=FxBlend.Additive;
                stars.Life.Gradient=[new(){Time=.15f,Color="#FFAC59"},new(){Time=.63f,Color="#FF69AD"}];
                stars.Life.Size=[.2f,1,.38f,0];stars.Life.SizeTimes=[0,.08f,.82f,1];
                break;
            case 11:
                var comet=Make("彗尾",FxStyle.Ribbon,"#FFF8D3","#FA5187",170,.88f,.24f,0);
                comet.Group="轨道";
                comet.Emit.Shape=FxShape.Point;comet.Emit.Path=FxPath.Spline;
                comet.Emit.PathLoop=true;comet.Emit.PathSeconds=2;comet.Emit.Duration=4;
                comet.Emit.PathPoints=[-2,.5f,0, -1.2f,1.7f,-.9f, .8f,1.9f,-1, 2,1,0, .6f,.45f,1, -1.3f,.95f,1];
                comet.Move.Gravity=comet.Move.Curl=0;
                comet.Draw.Blend=FxBlend.Additive;comet.Draw.TailWidth=.05f;comet.Draw.Flow=1.2f;
                comet.Life.Size=[1,.75f,.48f,.23f,0];comet.Life.Opacity=[1,1,.8f,.44f,0];
                comet.Keys=[new(){Property=FxTrackProperty.Scale,Time=0,Value=.48f},
                    new(){Property=FxTrackProperty.Scale,Time=1,Value=1.6f},new(){Property=FxTrackProperty.Scale,Time=2,Value=.48f}];
                var core=Make("星核",FxStyle.Glow,"#FFFFFF","#FFB052",32,.18f,.4f,0);
                core.Group="轨道";core.Move.From=0;core.Move.Gravity=core.Move.Curl=0;
                core.Draw.LightPower=3;core.Draw.LightRange=2;core.Draw.Blend=FxBlend.Additive;
                graph.Markers=[new(){Time=1,Label="星核增亮"},new(){Time=2,Label="环绕一周"}];
                break;
            case 12:
                var points=Make("星形吸附",FxStyle.Spark,"#A4FAFF","#C385FF",0,3.85f,.047f,1.6f,450);
                points.Emit.Shape=FxShape.Sphere;points.Emit.Radius=1.8f;points.Emit.Y=1.1f;
                points.Move.Gravity=0;points.Move.Field=FxField.Swirl;points.Move.FieldStrength=2;
                points.Move.TargetName="五角星";points.Move.GatherTime=.37f;
                var shape=new List<float>();
                Vector3 Star(int i)
                {
                    float a=MathF.Tau*i/10,r=i%2==0?1.35f:.57f;
                    return new(r*MathF.Sin(a),1.18f+r*MathF.Cos(a),0);
                }
                for(int n=0;n<160;n++)
                {
                    var pt=Vector3.Lerp(Star(n/16),Star(n/16+1),n%16/16f);
                    shape.AddRange([pt.X,pt.Y,pt.Z]);
                }
                points.Move.Targets=[..shape];points.Draw.Blend=FxBlend.Additive;
                points.Life.Opacity=[0,1,1,.9f,0];points.Life.Size=[.36f,.5f,1,1,.1f];
                graph.Markers=[new(){Time=1.425f,Label="聚合完成"}];
                break;
            case 13:
                var beam=Flash("脉冲光束",FxStyle.Beam,"#ECFFFF","#5D54FF",.13f,3.4f);
                beam.Emit.X=-1.8f;beam.Emit.Y=.6f;beam.Draw.BeamX=1.8f;beam.Draw.BeamY=2.1f;
                beam.Draw.Blend=FxBlend.Additive;beam.Draw.Tiling=3;beam.Draw.Flow=1;beam.Draw.Emission=1.8f;
                beam.Life.Size=[.05f,.7f,1,.32f,0];beam.Draw.LightPower=8;
                var halo=Make("端点",FxStyle.Glow,"#A2FFFF","#5A61F9",30,.56f,.45f,.3f);
                halo.Emit.X=1.8f;halo.Emit.Y=2.1f;halo.Emit.Shape=FxShape.Sphere;halo.Move.Gravity=0;
                halo.Draw.Blend=FxBlend.Additive;halo.Draw.CullDistance=28;
                var flare=Flash("屏幕闪光",FxStyle.Screen,"#A1B2FF","#3949FF",1,.31f);
                flare.Emit.Delay=1.3f;flare.Life.Opacity=[0,.24f,.07f,.025f,0];
                graph.Markers=[new(){Time=1.3f,Label="冲击"}];
                break;
            case 14:
                var water=Make("冷泉",FxStyle.Fluid,"#A9F1FF","#2882BE",92,1.58f,.115f,4.8f);
                water.Emit.Shape=FxShape.Cone;water.Emit.Spread=14;water.Emit.Y=.1f;
                water.Move.Gravity=-6.3f;water.Move.Drag=0;water.Move.Curl=.04f;
                water.Move.Interaction=FxInteraction.Fluid;water.Move.InteractionStrength=.65f;
                water.Move.NeighbourRadius=.24f;water.Move.Viscosity=.35f;
                var vapour=Make("水汽",FxStyle.VolumeSmoke,"#A8E8FF","#7183CA",14,2.3f,1.2f,.42f);
                vapour.Emit.Shape=FxShape.Ring;vapour.Emit.Radius=1.3f;vapour.Move.Gravity=.15f;
                vapour.Draw.Density=1.4f;vapour.Draw.Softness=.5f;vapour.Life.Opacity=[0,.44f,.27f,.12f,0];
                vapour.Draw.MinQuality=FxQuality.Medium;
                break;
            default: throw new ArgumentOutOfRangeException(nameof(index));
        }
        graph.Validate();
        return graph;
    }
}
