using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

/// <summary>Vertical gate fit. All distances in world metres except filmback and focal length in mm.</summary>
[ComponentDiscriminator("cineCamera")]
public sealed class CineCameraComponent : VisualComponent
{
    public float SensorHeight { get; set; }=24;
    public float FocalLength { get; set; }=35;
    public float FStop { get; set; }=2.8f;
    public float FocusDistance { get; set; }=6;
    public string FocusTarget { get; set; }="";
    public float FocusOffset { get; set; }
    public float FocusResponse { get; set; }=8;
    public float Iso { get; set; }=200;
    public float ShutterDenominator { get; set; }=60;
    public float ExposureCompensation { get; set; }
    public bool ManualExposure { get; set; }
    public bool ShowFocusPlane { get; set; }

    static float Safe(float value,float min,float max,float fallback) =>
        float.IsFinite(value)?Math.Clamp(value,min,max):fallback;
    [JsonIgnore] public float Gate => Safe(SensorHeight,1,100,24);
    [JsonIgnore] public float Focal => Safe(FocalLength,1,2000,35);
    [JsonIgnore] public float Aperture => Safe(FStop,.5f,64,2.8f);
    [JsonIgnore] public float VerticalAngle => 2*MathF.Atan(Gate/(2*Focal));
    [JsonIgnore] public float Ev100 => MathF.Log2(Aperture*Aperture*
        Safe(ShutterDenominator,.01f,8000,60)*100/Safe(Iso,6,204800,200));

    public float ResolveFocus(Scene scene, Matrix4x4 view)
    {
        float depth=Safe(FocusDistance,.05f,10000,6);
        // A plane perpendicular to the lens axis, not a sphere about the camera.
        if(!string.IsNullOrWhiteSpace(FocusTarget))
        {
            GameObject? target=null;
            foreach(var o in scene.Objects)
                if(o.Name==FocusTarget && o.ActiveInHierarchy)
                {
                    if(target!=null) { target=null;break; }
                    target=o;
                }
            if(target!=null)
            {
                float z=-Vector3.Transform(target.WorldPosition,view).Z;
                if(z>.01f && float.IsFinite(z)) depth=z;
            }
        }
        return Math.Clamp(depth+Safe(FocusOffset,-1000,1000,0),.001f*Focal+.01f,10000);
    }
    public float BlurRadius(float focusMetres,int height) =>
        Math.Clamp(.5f*height*Focal*Focal/(Aperture*Gate*Math.Max(10,focusMetres*1000-Focal)),0,16);
}

/// <summary>Links the existing sky, wind, rain film and authored wet surfaces without modifying their source settings.</summary>
[ComponentDiscriminator("weatherDirector")]
public sealed class WeatherDirectorComponent : VisualComponent
{
    public float Storm { get; set; }=.5f;
    public float GustStrength { get; set; }=.1f;
    public float CycleSeconds { get; set; }=24;
    public float Rain { get; set; }=1;
    public float SurfaceWetness { get; set; }=1;
    public float FogScale { get; set; }=1;
    public float WindScale { get; set; }=1;
    public float SkyDimming { get; set; }=.24f;
    public bool FollowClimate { get; set; }

    public float Amount(Scene scene,float seconds)
    {
        float level=float.IsFinite(Storm)?Storm:0;
        if(FollowClimate && ClimateComponent.Find(scene) is {} c)
            level=c.Weather==SkyWeather.Clear?0:float.IsFinite(c.Density)?c.Density:0;
        if(CycleSeconds>0 && float.IsFinite(seconds+GustStrength+CycleSeconds))
            level+=Math.Clamp(GustStrength,0,1)*MathF.Sin(2*MathF.PI*(seconds%Math.Max(.25f,CycleSeconds))/Math.Max(.25f,CycleSeconds));
        return Math.Clamp(level,0,1);
    }

    public static WeatherDirectorComponent? Find(Scene scene)
    {
        foreach(var o in scene.Objects)
            if(o.Get<WeatherDirectorComponent>() is {Enabled:true} d && o.ActiveInHierarchy && ClimateComponent.InActiveScene(scene,o))
                return d;
        return null;
    }
}
