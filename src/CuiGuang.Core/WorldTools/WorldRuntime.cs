using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

public sealed class WorldKitComponent : GameComponent
{
    public WorldPlan Plan { get; set; } = new();
    public bool SupportBodies { get; set; } = true;
    public override Component Clone()
    {
        var copy = (WorldKitComponent)base.Clone();
        copy.Plan = Plan.Copy();
        return copy;
    }
    public override void Start(GameObject owner) => Plan.Validate();

    // Resolve vertical support for upright height fields only. Lateral contacts remain box/sphere based.
    internal static void SupportTerrain(Scene scene)
    {
        foreach (var owner in scene.Objects)
        {
            if (owner.Components.Count==0) continue;
            foreach (var c in owner.Components)
                if (c is WorldKitComponent { Enabled:true, SupportBodies:true, Plan.IncludeTerrain:true } surface && owner.ActiveInHierarchy)
                    surface.Resolve(scene,owner);
        }
    }
    void Resolve(Scene scene, GameObject owner)
    {
        var world = owner.World;
        if (world.M22 <= 0 || Math.Abs(world.M21) + Math.Abs(world.M23) + Math.Abs(world.M12) + Math.Abs(world.M32) > .0001f ||
            !Matrix4x4.Invert(world,out var inverse)) return;
        foreach (var item in scene.Objects)
        {
            if (item.Components.Count==0 || !item.ActiveInHierarchy || item.Get<RigidBodyComponent>() is not { } body ||
                item.Get<ColliderComponent>() is not { Static:false, Trigger:false } col || body.Velocity.Y > 0) continue;
            var bounds = Physics.Bounds.From(item,col);
            var p = Vector3.Transform(bounds.Center,inverse);
            if (Math.Max(Math.Abs(p.X),Math.Abs(p.Z)) > WorldPlan.Half) continue;
            var level = Plan.Height(new(p.X,p.Z))*world.M22 + world.M42;
            float depth = level-(bounds.Center.Y-bounds.Half.Y);
            if (depth < -.0002f || depth > Math.Max(1, -body.Velocity.Y*.12f)) continue;
            if (!item.TrySetWorldPosition(item.WorldPosition + Vector3.UnitY*depth)) continue;
            body.Velocity = new(body.Velocity.X,0,body.Velocity.Z);
            body.Grounded = true;
        }
    }
}

public sealed class RouteComponent : GameComponent
{
    public Vector3[] Samples { get; set; } = [];
    public float Speed { get; set; } = 3;
    public bool Turn { get; set; } = true;
    public bool PingPong { get; set; } = true;
    float[] distances = [];
    double travel;

    public override Component Clone() => new RouteComponent
    {
        Enabled=Enabled, Samples=[..Samples], Speed=Speed, Turn=Turn, PingPong=PingPong
    };
    public override void Start(GameObject owner)
    {
        travel=0; distances=new float[Samples.Length];
        for(int i=1; i<Samples.Length; i++) distances[i]=distances[i-1]+Vector3.Distance(Samples[i-1],Samples[i]);
        if (Samples.Length>0) owner.Position=Samples[0];
    }
    public override void Update(GameObject owner, float dt)
    {
        if (distances.Length<2 || distances[^1]<.0001f) return;
        float length = distances[^1];
        travel = (travel + Math.Max(0,Speed)*dt) % (PingPong ? length*2 : length);
        bool reverse = travel>length;
        float d = (float)(reverse ? 2*length-travel : travel);
        int i = Array.BinarySearch(distances,d);
        i = Math.Clamp(i<0 ? ~i : i,1,distances.Length-1);
        var v = Samples[i]-Samples[i-1];
        owner.Position = Samples[i-1]+v*((d-distances[i-1])/Math.Max(.00001f,distances[i]-distances[i-1]));
        if (Turn && v.X*v.X+v.Z*v.Z>.00001f)
            owner.Rotation = new(0,MathF.Atan2(v.X,v.Z)/GameObject.Rad+(reverse ? 180 : 0),0);
    }
}

public enum SkyWeather { Clear, Rain, Snow, Thunderstorm, Fog }

/// <summary>Scene weather, optionally driving the primary light and the time of day.</summary>
[DisallowMultipleComponent]
public sealed class ClimateComponent : GameComponent
{
    public SkyWeather Weather { get; set; }
    public float Density { get; set; } = .72f;
    public float Wind { get; set; } = 1;
    public bool Clouds { get; set; } = true;
    // Older world sketches rely on the sun being animated automatically.
    public bool DriveSun { get; set; } = true;
    public float Hour { get; set; } = 8;
    public float DaySeconds { get; set; } = 180;
    [JsonIgnore] public float CurrentHour { get; private set; }
    [JsonIgnore] public float Flash { get; private set; }
    [JsonIgnore] public bool UsesWeatherMeshes { get; private set; }
    const float StrikePeriod=7.7f, StrikePeak=2.14f;
    float thunderAt;
    double elapsed;
    GameObject? camera, light, clouds, bolt;
    GameObject[] bands = [];
    EnvironmentComponent? environment;
    float yaw;
    (SkyWeather Kind, float Amount, bool Clouds)? built;

    /// <summary>Add weather to an existing scene without modifying authored daylight.</summary>
    public static ClimateComponent CreateWeather() => new()
    {
        DriveSun=false, DaySeconds=0, Weather=SkyWeather.Rain
    };

    internal static bool InActiveScene(Scene scene, GameObject owner) =>
        PlaySession.Current is not { } play || play.Scene != scene ||
        play.Scenes is not { LoadedScenes.Count: > 1 } scenes || scenes.Owner(owner) == scenes.Active;

    /// <summary>Resolve the first enabled weather controller in the active scene.</summary>
    public static ClimateComponent? Find(Scene scene)
    {
        foreach (var obj in scene.Objects)
            if (obj.Components.Count > 0 && obj.Get<ClimateComponent>() is { } climate &&
                obj.ActiveInHierarchy && InActiveScene(scene,obj)) return climate;
        return null;
    }

    /// <summary>Two smooth pulses per strike, shared between simulation and rendering.</summary>
    public static float Lightning(float seconds)
    {
        static float Pulse(float t, float start, float peak, float end)
        {
            if (t <= start || t >= end) return 0;
            float x = t < peak ? (t-start)/(peak-start) : (end-t)/(end-peak);
            return x*x*(3-2*x);
        }
        float phase = seconds % StrikePeriod;
        return Pulse(phase,2.10f,StrikePeak,2.24f) + .56f*Pulse(phase,2.31f,2.34f,2.42f);
    }

    // Schedule once per double flash, even if a slow frame skips the peak.
    // Game time naturally freezes while paused. Thinner storms sound farther away.
    void UpdateThunder(PlaySession? session, float seconds, float dt, float amount)
    {
        if (Weather!=SkyWeather.Thunderstorm || !(amount>0) || session?.PlayThunder is not { } play)
        {
            thunderAt=0;
            return;
        }
        float sincePeak = seconds % StrikePeriod - StrikePeak;
        bool strike = sincePeak >= 0 && sincePeak < dt;
        if (thunderAt==0 && !strike) return;
        if (Find(session.Scene)!=this) { thunderAt=0; return; }
        if (strike) thunderAt=seconds-sincePeak+1.5f-.75f*amount;
        if (seconds<thunderAt) return;
        thunderAt=0;
        play(.72f*amount);
    }

    public override Component Clone() => new ClimateComponent
    {
        Hour=Hour, DaySeconds=DaySeconds, Weather=Weather, Wind=Wind, Enabled=Enabled,
        Density=Density, Clouds=Clouds, DriveSun=DriveSun, ScriptId=ScriptId
    };
    internal ClimateComponent RenderCopy()
    {
        var copy = (ClimateComponent)Clone();
        copy.UsesWeatherMeshes = UsesWeatherMeshes;
        copy.CurrentHour = CurrentHour;
        copy.Flash = Flash;
        return copy;
    }
    public override void Start(GameObject owner)
    {
        elapsed = 0;
        thunderAt = 0;
        if (PlaySession.Current?.Scene is not { } world) return;
        camera = light = null;
        environment = null;
        bands = world.ChildrenOf(owner).Where(o=>o.Source==WorldBuilder.Rain).Take(3).ToArray();
        clouds = world.ChildrenOf(owner).FirstOrDefault(o=>o.Source==WorldBuilder.Cloud);
        bolt = world.ChildrenOf(owner).FirstOrDefault(o=>o.Source==WorldBuilder.Bolt);
        built=null;
        Update(owner,0);
    }
    public override void Update(GameObject owner, float dt)
    {
        elapsed += dt;
        CurrentHour = (float)(((Hour + (DaySeconds>0 ? 24*elapsed/Math.Max(1,DaySeconds) : 0))%24 + 24)%24);
        float amount = Math.Clamp(Density,0,1);
        var session = PlaySession.Current;
        float seconds = DriveSun && bands.Length>0 ? (float)elapsed : session?.Elapsed ?? (float)elapsed;
        Flash = Weather==SkyWeather.Thunderstorm ? amount*Lightning(seconds) : 0;
        UpdateThunder(session,seconds,dt,amount);
        if (!DriveSun || PlaySession.Current is not { } game || Find(game.Scene) != this)
        {
            if (UsesWeatherMeshes)
            {
                foreach (var band in bands) band.Meshes.Clear();
                clouds?.Meshes.Clear();
                bolt?.Meshes.Clear();
                built=null;
                UsesWeatherMeshes=false;
            }
            return;
        }
        // Ordinary objects have no generated weather children. Their storm
        // lighting, fog and precipitation are all applied by the renderer.
        UsesWeatherMeshes = bands.Length > 0;
        float sun = MathF.Sin((CurrentHour-6)*MathF.Tau/24);
        float day = Math.Clamp(.12f + sun*1.3f,0,1);
        float storm = UsesWeatherMeshes && Weather!=SkyWeather.Clear ? amount : 0;
        float flash = UsesWeatherMeshes ? Flash : 0;
        camera = World.FindMainCamera(game.Scene);
        var primary = World.FindPrimaryLight(game.Scene);
        if (light != primary)
        {
            light = primary;
            environment = light?.Get<EnvironmentComponent>();
            yaw = environment?.SkyRotation ?? 0;
        }
        if (light == null || camera == null) return;
        light.Rotation = new(68*sun,CurrentHour*15-180,0);
        game.Scene.SunIntensity = .045f+.97f*day*(1-.52f*storm)+flash*1.8f;
        if (environment!=null)
        {
            environment.SkyRotation = yaw + (float)(elapsed*Wind*.65 % 360);
            environment.SkyBrightness = .16f + day*(1-.38f*storm)+flash;
            environment.FogDensity = .7f+(Weather==SkyWeather.Fog ? 9.3f : 2.1f)*storm;
            environment.FogTint = Vector3.Lerp(new(.34f,.46f,.74f),new(1,.98f,.95f),day);
            environment.Ambient = .32f+.68f*day+flash;
            environment.Temperature = - .38f + .54f*day - .25f*storm;
        }
        if (!UsesWeatherMeshes) return;
        if (built != (Weather,amount,Clouds))
        {
            for(int i=0; i<bands.Length; i++)
            {
                bands[i].Meshes.Clear();
                if (amount>0 && Weather is SkyWeather.Rain or SkyWeather.Snow or SkyWeather.Thunderstorm)
                    bands[i].Meshes.Add(WeatherGeometry.Precipitation(Weather==SkyWeather.Snow,amount,100+i));
            }
            if (clouds!=null)
            {
                clouds.Meshes.Clear();
                if (Clouds) clouds.Meshes.Add(WeatherGeometry.Clouds(storm));
            }
            if (bolt!=null)
            {
                bolt.Meshes.Clear();
                if (Weather==SkyWeather.Thunderstorm && amount>0) bolt.Meshes.Add(WeatherGeometry.Lightning());
            }
            built=(Weather,amount,Clouds);
        }
        var origin = camera.WorldPosition;
        for(int i=0; i<bands.Length; i++)
        {
            var speed = (Weather==SkyWeather.Snow ? 1.45f : 11f)*(1+i*.16f);
            float fall=(float)(elapsed*speed%12);
            bands[i].TrySetWorldPosition(origin+new Vector3(Math.Clamp(Wind,-5,5)*fall*.09f,-fall,0));
        }
        if (clouds!=null)
            clouds.TrySetWorldPosition(origin + Vector3.UnitX*(30*MathF.Sin((float)(elapsed*Wind*.024))));
        if (bolt!=null)
        {
            bolt.Enabled = Flash>0;
            var forward = Vector3.Transform(-Vector3.UnitZ, World.ViewRotation(camera));
            forward.Y = 0;
            if (forward.LengthSquared() > 1e-8f) forward = Vector3.Normalize(forward);
            bolt.TrySetWorldPosition(origin+forward*22);
        }
    }
}
