using CuiGuang.Core;
using System.Numerics;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    long _focusOwner;
    float _focusDepth;
    bool _showReflection;
    float _fogDensityScale=1, _cloudScale=1, _windScale=1;
    public float FocusMetres => _focusDepth;

    void SetShot(Scene scene, RenderFrame input,RenderPipelineAsset pipeline,ref FrameData frame)
    {
        _fogDensityScale=_cloudScale=_windScale=1;
        frame.Shot=new(1,1,0,_showReflection?1:0);
        if (pipeline.Weather && WeatherDirectorComponent.Find(scene) is {} d)
        {
            float storm=d.Amount(scene,input.Time);
            frame.Shot.X=Bounded(d.Rain*storm,0,2);
            frame.Shot.Y=Bounded(d.SurfaceWetness*(.25f+.75f*storm),0,2);
            _windScale=Bounded(d.WindScale*(.5f+.5f*storm),0,4);
            _fogDensityScale=Bounded(d.FogScale*(.55f+.45f*storm),0,4);
            _cloudScale=.55f+.55f*storm;
            float transmittance=1-storm*Unit(d.SkyDimming);
            frame.SunColor*=new Vector4(transmittance,transmittance,transmittance,1);
            frame.Sky.Z*=transmittance;
            frame.Fog.W*=_fogDensityScale;
        }
        if(!_canUsePost || input.Projection.M44==1 || _frameCamera?.Get<CineCameraComponent>() is not {} cine ||
            input.CameraOverride==null && Vector3.DistanceSquared(_frameCamera.WorldPosition,input.CameraPosition)>.0001f)
        {
            _focusOwner=0;
            _focusDepth=0;
            return;
        }
        long id=_frameCamera.RenderIdentity;
        float z=cine.ResolveFocus(scene,input.View);
        float response=Bounded(cine.FocusResponse,0,100);
        if(id==_focusOwner && _focusDepth>0 && _frameDelta>0 && _frameDelta<=.25f && response>0)
            z=Mix(_focusDepth,z,1-MathF.Exp(-response*_frameDelta));
        _focusOwner=id;
        _focusDepth=z;
        frame.Lens.X=z;
        frame.Lens.Y=cine.BlurRadius(z,_height);
        frame.Shot.Z=cine.ShowFocusPlane?1:0;
        // EV 8 is the neutral indoor reference for legacy light units.
        float stops=Bounded(cine.ExposureCompensation,-12,12);
        if(cine.ManualExposure)
        {
            _post.Meter.W=0;
            stops+=8-cine.Ev100;
        }
        frame.Effects.X*=MathF.Pow(2,Math.Clamp(stops,-16,16));
        _post.Screen.Z=frame.Effects.X;
    }
}
