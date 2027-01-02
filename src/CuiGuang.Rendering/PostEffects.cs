using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public enum TemporalDebugView { None, Motion, History, Reactive }

[Flags]
public enum PostEffectBypass { None=0, ScreenReflections=1, DepthOfField=2, Bloom=4, LocalExposure=8, TemporalAA=16 }

public sealed partial class Renderer
{
    public TemporalDebugView TemporalDebug { get; set; }
    /// <summary>View-local A/B switches. Never modify a scene profile to isolate a pass.</summary>
    public PostEffectBypass BypassEffects { get; set; }
    public bool TemporalUpscaleActive { get; private set; }
    public int TemporalHistoryWidth => _temporal ? _history?.Width ?? 0 : 0;
    public bool HistoryRetainedOnResize { get; private set; }
    public bool ReflectionHistoryActive => _post.Local.W > 0;
    public bool ParticleCoverageActive => _post.Response.X > 0;
    // Mirrors b8 in Scene.hlsl and PostEffects.hlsl. No GPU readback is needed,
    // including for the adaptation state, which alternates between two 1×1 targets.
    [StructLayout(LayoutKind.Sequential)]
    struct PostSettings
    {
        public Vector4 Meter, Filter, Glow, Controls, Screen;
        public Matrix4x4 Reprojection;
        public Vector4 PreviousLook;
        public Vector4 LensFX, ShadowsTint, MidtonesTint, HighlightsTint;
        public Matrix4x4 CameraMotion;
        public Vector4 Percentile, Local;
        // Optional suffix consumed only by the standalone post shader.
        public Vector4 Shutter, Temporal, MotionBounds, RasterOffset, Response;
    }

    sealed record PostTarget(int Width, int Height, ID3D11RenderTargetView Target, ID3D11ShaderResourceView Input);
    readonly List<(PostProcessVolumeComponent Volume,float Weight)> _volumes = [];
    readonly List<PostTarget> _downsample = [], _upsample = [];
    PostTarget? _finishSource, _display10, _display16, _aoSource, _halfAoSource, _previousMeter, _nextMeter, _history, _nextHistory;
    PostTarget? _rangeAoSource, _localExposure;
    PostTarget? _oldHit, _newHit, _oldCoverage, _newCoverage;
    bool _wantReflection, _validReflection, _hadParticles, _wroteCoverage, _carryHistory;
    public int OcclusionWidth { get; private set; }
    public int OcclusionHeight { get; private set; }
    ID3D11Buffer? _postBuffer;
    ID3D11PixelShader? _meterShader, _bloomShader, _reduceShader, _upsampleShader, _finishShader, _taaShader, _aoShader;
    ID3D11PixelShader? _displayTaaShader, _displayFinishShader;
    ID3D11PixelShader? _histogramShader, _localExposureShader;
    readonly ID3D11RenderTargetView[] _displayTargets = new ID3D11RenderTargetView[2];
    ID3D11ShaderResourceView? _lookLut, _previousLut;
    PostSettings _post;
    bool _finishPost, _canUsePost, _temporal, _wasTemporal, _wasMetering;
    bool _fallbackFxaa;
    bool _displayTaa;
    int _historyAge, _stillFrames;
    public int BloomLevels { get; private set; }
    float _previousTime, _frameDelta;
    object? _viewKey;
    long _cameraIdentity;
    Matrix4x4 _previousVp, _lastProjection;
    Matrix4x4 _lastCamera;
    bool _cameraMoved, _lastPostEnabled;
    Vector3 _previousEye, _previousDirection;

    long PostTargetBytes
    {
        get
        {
            long bytes = (_previousMeter != null ? 4L : 0L) + (long)_width*_height *
                ((_oldHit != null ? 8 : 0) + (_newHit != null ? 8 : 0) +
                 (_display16 != null ? 8 : 0) + (_display10 != null ? 4 : 0) +
                 (_aoSource != null ? 2 : 0));
            if (_oldCoverage != null) bytes += (long)_width*_height;
            if (_newCoverage != null) bytes += (long)_width*_height;
            if (_halfAoSource != null) bytes += 2L*_halfAoSource.Width*_halfAoSource.Height;
            if (_rangeAoSource != null) bytes += 4L*_rangeAoSource.Width*_rangeAoSource.Height;
            if (_localExposure != null) bytes += 2L*_localExposure.Width*_localExposure.Height;
            if (_history != null) bytes += 16L*_history.Width*_history.Height;
            foreach (var target in _downsample) bytes += 8L*target.Width*target.Height;
            foreach (var target in _upsample) bytes += 8L*target.Width*target.Height;
            foreach (var target in _passTargets) bytes += 8L*target.Width*target.Height;
            if (_rigidMotionTarget != null) bytes += 8L*_width*_height*Samples;
            return bytes;
        }
    }

    void ResetPostTargets()
    {
        _downsample.Clear();
        _passTargets.Clear();
        Array.Clear(_passInputs);
        _upsample.Clear();
        _finishSource = _display10 = _display16 = _aoSource = _halfAoSource = null;
        _rigidMotionTarget = null;
        _rangeAoSource = _localExposure = _oldHit = _newHit = _oldCoverage = _newCoverage = null;
        _validReflection = _hadParticles = _wroteCoverage = false;
        // A dynamic resize changes only the raster. Colour history is already
        // on the display grid and the 1×1 meter is resolution independent.
        _carryHistory = _dynamicTiming && !_resizeOutput && _displayTaa && _wasTemporal &&
            _history?.Width==_outputWidth && _history.Height==_outputHeight;
        if (!_carryHistory) { ReleaseHistory(); _viewKey = null; }
    }

    /// <summary>Begin an unrelated shot without changing the world, cloth or air simulation.</summary>
    public void ResetShotHistory()
    {
        foreach (var mist in _mistFields) if (mist!=null) mist.HistoryFrame=-1;
        _viewKey = null;
        _wasTemporal = _wasMetering = _validReflection = _hadParticles = _carryHistory = false;
        _lastPostEnabled = HistoryRetainedOnResize = false;
        _historyAge = _stillFrames = 0;
        _focusOwner = 0;
        _focusDepth = 0;
    }

    Matrix4x4 PreparePostVolumes(Scene scene, RenderFrame frame, RenderPipelineAsset asset, Matrix4x4 vp)
    {
        _volumes.Clear();
        BloomLevels = 0;
        OcclusionWidth = OcclusionHeight = 0;
        _canUsePost = asset.PostProcessing && frame.ViewMode == SceneViewMode.Lit && frame.Time >= -5 && !frame.Wireframe &&
            Array.Exists(_graph!.Steps, static step => step.Op == RenderGraph.Operation.PostProcess);
        float temporal = 0;
        if (_canUsePost)
        {
            foreach (var obj in _activeWorld.PostOwners)
            {
                if ((frame.CullingMask & (1 << obj.Layer)) == 0) continue;
                foreach (var component in obj.Components)
                {
                    if (component is not PostProcessVolumeComponent { Enabled: true, Profile: not null } volume ||
                        !obj.ActiveInHierarchy) continue;
                    float weight = volume.Influence(obj.World,frame.CameraPosition);
                    if (!(weight > 0)) continue;
                    // Equal priorities preserve object/component order.
                    int index = _volumes.Count;
                    while (index > 0 && _volumes[index-1].Volume.Priority > volume.Priority) index--;
                    _volumes.Insert(index,(volume,weight));
                }
            }
            foreach (var (volume,weight) in _volumes)
                temporal = Mix(temporal,volume.TemporalAA ? Math.Clamp(float.IsFinite(volume.TemporalHistory)
                    ? volume.TemporalHistory : 1,0,1) : 0,weight);
        }
        var direction = new Vector3(frame.View.M13, frame.View.M23, frame.View.M33);
        long identity = _frameCamera?.RenderIdentity ?? 0;
        _frameDelta = frame.Time - _previousTime;
        bool cut = identity != _cameraIdentity || !ReferenceEquals(_viewKey,scene.ViewHistoryKey) ||
            _frameDelta < 0 || _frameDelta > .5f ||
            Vector3.DistanceSquared(frame.CameraPosition,_previousEye) > 16 ||
            Vector3.Dot(direction,_previousDirection) < .85f;
        // A lens cut can leave the camera transform unchanged. Ignore
        // off-axis shifts here, since those are valid reprojectable pans.
        if (_displayTaa && (frame.Projection.M44 != _lastProjection.M44 ||
            MathF.Abs(frame.Projection.M11-_lastProjection.M11) > .25f*MathF.Abs(_lastProjection.M11) ||
            MathF.Abs(frame.Projection.M22-_lastProjection.M22) > .25f*MathF.Abs(_lastProjection.M22)))
            cut = true;
        _lastProjection = frame.Projection;
        _previousTime = frame.Time;
        _previousEye = frame.CameraPosition;
        _previousDirection = direction;
        _viewKey = scene.ViewHistoryKey;
        _cameraIdentity = identity;
        int pairs = asset.PerformanceMode switch
        {
            RenderPerformance.Performance => 2,
            RenderPerformance.Balanced or RenderPerformance.High60 => 3,
            _ => 4
        };
        _post = new()
        {
            Meter = new(-4,4,2,0), Filter = new(1,1,1,0), Glow = new(1,1,1,1),
            Percentile = new(0,1,0,2),
            Controls = new(.6f,0,0,0), Screen = new(1f/_width,1f/_height,1,0),
            ShadowsTint = Vector4.One, MidtonesTint = Vector4.One, HighlightsTint = Vector4.One,
            LensFX = new(0,0,0,MathF.Floor(frame.Time*60) % 4096), CameraMotion = Matrix4x4.Identity,
            Shutter = new(pairs, .5f / pairs,
                asset.Preset == RenderPipelinePreset.HDRP && asset.PerformanceMode is RenderPerformance.Quality or RenderPerformance.High60 &&
                _stillSample == 0 && !frame.TransparentBackground && !IsScaled ? 1 : 0, 0)
        };
        // Track camera motion before applying TAA jitter. A static camera may
        // still require shutter blur once moving instances are collected.
        _cameraMoved = false;
        if (_canUsePost && _lastPostEnabled && !cut && _lastCamera != vp &&
            Matrix4x4.Invert(vp,out var inverseCamera))
        {
            _cameraMoved = true;
            _post.CameraMotion = inverseCamera * _lastCamera;
        }
        _lastCamera = vp;
        _lastPostEnabled = _canUsePost;
        bool high60 = asset.PerformanceMode == RenderPerformance.High60;
        bool pixelCamera = _frameCamera?.Get<PixelPerfectCameraComponent>() != null;
        _temporal = temporal > .001f && !frame.TransparentBackground && _stillSample == 0 && !(high60 && pixelCamera) &&
            !BypassEffects.HasFlag(PostEffectBypass.TemporalAA);
        bool displayTaa = high60 && _temporal;
        // Custom passes and LDR particle layers consume the internal post image.
        // Lens passes that sample resolved neighbours also retain the two-pass path.
        bool upscale = displayTaa && IsScaled && asset.TemporalUpscale && asset.HdrParticles &&
            !Array.Exists(_graph!.Steps, static s => s.Op == RenderGraph.Operation.Custom) &&
            !_volumes.Exists(static v => v.Volume.Fxaa || v.Volume.MotionBlur > 0 || v.Volume.ChromaticAberration > 0);
        HistoryRetainedOnResize = _carryHistory && displayTaa && (upscale || !IsScaled) && !cut;
        _carryHistory = false;
        if (displayTaa != _displayTaa || (upscale != TemporalUpscaleActive && !HistoryRetainedOnResize)) _wasTemporal = false;
        TemporalUpscaleActive = upscale;
        _displayTaa = displayTaa;
        _wantReflection = displayTaa && asset.TemporalReflections;
        _wroteCoverage = false;
        if (!displayTaa || cut || !_wasTemporal) _validReflection = _hadParticles = false;
        // A cut has no coverage history yet. Keep the unjittered spatial
        // filter for that frame without feeding sharpening back into TAA.
        _fallbackFxaa = _canUsePost && asset.PerformanceMode != RenderPerformance.Quality &&
            (!_temporal || (displayTaa && (cut || !_wasTemporal))) && !frame.TransparentBackground && !pixelCamera;
        _resetRigidMotion = cut || !_canUsePost;
        _currentJitter = Vector2.Zero;
        if (cut) _wasTemporal = _wasMetering = false;
        if (!_canUsePost) _wasMetering = false;
        if (!_temporal) { _wasTemporal = false; return vp; }
        _post.Controls.W = _wasTemporal ? temporal : 0;
        _historyAge = _wasTemporal ? Math.Min(31,_historyAge+1) : 0;
        _stillFrames = !_wasTemporal || _cameraMoved ? 0 : Math.Min(24,_stillFrames+1);
        // Post-multiplication works for orthographic
        // and perspective projections. A camera cut gets an unjittered first frame.
        if (_wasTemporal)
        {
            // Symmetric pairs and one sample in each eighth of both axes
            // avoid a net displacement of narrow silhouettes over a cycle.
            ReadOnlySpan<Vector2> offsets = displayTaa ? [
                new(1,-3), new(-1,3), new(5,1), new(-5,-1),
                new(-3,-5), new(3,5), new(7,-7), new(-7,7)] : [
                new(.0f,-.16667f), new(-.25f,.16667f), new(.25f,-.38889f), new(-.375f,-.05556f),
                new(.125f,.27778f), new(-.125f,-.27778f), new(.375f,.05556f), new(-.4375f,.38889f)];
            var jitter = offsets[_frameNumber & 7] * (2 * temporal * (displayTaa ? 1f/16 : 1));
            _currentJitter = new(jitter.X*.5f/_width,-jitter.Y*.5f/_height);
            vp *= Matrix4x4.CreateTranslation(jitter.X/_width, jitter.Y/_height, 0);
        }
        return vp;
    }

    static float Mix(float a, float b, float w) => float.IsFinite(b) ? a+(b-a)*w : a;
    static Vector3 Rgb(Vector3 v) => float.IsFinite(v.X+v.Y+v.Z) ? Vector3.Clamp(v,Vector3.Zero,new(8)) : Vector3.One;

    void BlendPostVolumes(ref FrameData frame)
    {
        _lookLut = _previousLut = null;
        float ev = MathF.Log2(frame.Effects.X);
        foreach (var (volume,weight) in _volumes)
        {
            var p = volume.Profile;
            float Blend(float a,float b,float lo,float hi) => Mix(a,Math.Clamp(b,lo,hi),weight);
            ev = Blend(ev,p.Exposure,-10,10);
            frame.Effects.X = MathF.Pow(2,ev);
            frame.Effects.Y = Blend(frame.Effects.Y,p.Bloom,0,5);
            frame.Effects.Z = Blend(frame.Effects.Z,p.AmbientOcclusion,0,3);
            frame.Effects.W = Blend(frame.Effects.W,p.Vignette,0,3);
            frame.Grade.X = Blend(frame.Grade.X,p.Saturation,0,3);
            frame.Grade.Y = Blend(frame.Grade.Y,p.Contrast,.05f,3);
            frame.Grade.Z = Blend(frame.Grade.Z,p.Temperature,-1,1);
            frame.Grade.W = Blend(frame.Grade.W,p.Reflections,0,1);
            frame.Lens.X = Blend(frame.Lens.X,p.FocusDistance,.05f,1000);
            frame.Lens.Y = Blend(frame.Lens.Y,p.Aperture,0,16);
            frame.Fog = Vector4.Lerp(frame.Fog,new Vector4(Rgb(p.FogTint),frame.Fog.W),weight);
            frame.Fog.W = Blend(frame.Fog.W,p.FogDensity,0,10);
            _post.Meter.X = Blend(_post.Meter.X,Math.Min(p.MinExposure,p.MaxExposure),-10,10);
            _post.Meter.Y = Blend(_post.Meter.Y,Math.Max(p.MinExposure,p.MaxExposure),-10,10);
            _post.Meter.Z = Blend(_post.Meter.Z,p.AdaptationSpeed,.01f,20);
            _post.Percentile.X = Blend(_post.Percentile.X,p.ExposureLowPercent*.01f,0,.99f);
            _post.Percentile.Y = Blend(_post.Percentile.Y,p.ExposureHighPercent*.01f,.01f,1);
            _post.Percentile.Z = Blend(_post.Percentile.Z,p.MeterCenterWeight,0,1);
            _post.Percentile.W = Blend(_post.Percentile.W,p.AdaptationDownSpeed > 0 ? p.AdaptationDownSpeed : p.AdaptationSpeed,.01f,20);
            _post.Local.X = Blend(_post.Local.X,p.LocalExposure,0,1);
            _post.Meter.W = Mix(_post.Meter.W,p.AutoExposure ? 1 : 0,weight);
            _post.Filter = Vector4.Lerp(_post.Filter,new Vector4(Rgb(p.ColorFilter),0),weight);
            _post.PreviousLook.X *= 1 - weight;
            if (volume.ColorLut is { Valid:true } lut && lut.Height is >= 2 and <= 64 && lut.Width == lut.Height*lut.Height &&
                p.LutStrength > 0 && float.IsFinite(p.LutStrength))
            {
                // Only two textures need sampling for a global/local transition.
                // If more overlap, retain the stronger of the two lower layers.
                if (_post.Filter.W >= _post.PreviousLook.X)
                {
                    _previousLut = _lookLut;
                    _post.PreviousLook.X = _post.Filter.W;
                }
                _lookLut = MapTexture(lut);
                _post.Filter.W = Blend(0,p.LutStrength,0,1);
            }
            _post.Glow = Vector4.Lerp(_post.Glow,new Vector4(Rgb(p.BloomTint),_post.Glow.W),weight);
            _post.Glow.W = Blend(_post.Glow.W,p.BloomThreshold,0,32);
            _post.Controls.X = Blend(_post.Controls.X,p.BloomScatter,0,1);
            _post.Controls.Y = Mix(_post.Controls.Y,p.Fxaa ? 1 : 0,weight);
            _post.Controls.Z = Blend(_post.Controls.Z,p.Sharpen,0,1);
            _post.LensFX.X = Blend(_post.LensFX.X,p.MotionBlur,0,1);
            _post.LensFX.Y = Blend(_post.LensFX.Y,p.FilmGrain,0,1);
            _post.LensFX.Z = Blend(_post.LensFX.Z,p.ChromaticAberration,0,1);
            _post.ShadowsTint = Vector4.Lerp(_post.ShadowsTint,new Vector4(Rgb(p.ShadowsTint),1),weight);
            _post.MidtonesTint = Vector4.Lerp(_post.MidtonesTint,new Vector4(Rgb(p.MidtonesTint),1),weight);
            _post.HighlightsTint = Vector4.Lerp(_post.HighlightsTint,new Vector4(Rgb(p.HighlightsTint),1),weight);
        }
        _volumes.Clear();
        if (_fallbackFxaa)
        {
            if (_performanceMode == RenderPerformance.High60 && _post.Controls.Y == 0)
                _post.Shutter.W = 1;
            else if (_performanceMode != RenderPerformance.High60)
                _post.Controls.Y = Math.Max(_post.Controls.Y,.85f);
        }
        if (_stillSample != 0) _post.LensFX.X = 0;
        BeginRigidMotion();
        _post.Screen.Z = frame.Effects.X;
        _post.Percentile.Y = Math.Min(1, Math.Max(_post.Percentile.X+.01f,_post.Percentile.Y));
        _post.Percentile.W = _wasMetering ? 1-MathF.Exp(-Math.Max(0,_frameDelta)*_post.Percentile.W) : 1;
        if (BypassEffects.HasFlag(PostEffectBypass.LocalExposure)) _post.Local.X = 0;
        if (_post.Local.X>0)
        {
            _localExposure ??= NewPostTarget((_width+15)/16,(_height+15)/16,Format.R16_Float);
            _post.Local.Y = 1f/_localExposure.Width;
            _post.Local.Z = 1f/_localExposure.Height;
        }
        _post.Meter.Z = _wasMetering ? 1-MathF.Exp(-Math.Max(0,_frameDelta)*_post.Meter.Z) : 1;
        _post.Screen.W = _wasMetering ? 1 : 0;
    }

    PostTarget NewPostTarget(int width, int height, Format format = SceneColorFormat, bool sizeDependent = true)
    {
        using var texture = _device.CreateTexture2D(new Texture2DDescription(format,(uint)width,(uint)height,
            mipLevels:1,bindFlags:BindFlags.RenderTarget | BindFlags.ShaderResource));
        return new(width,height,Own(_device.CreateRenderTargetView(texture),sizeDependent),
            Own(_device.CreateShaderResourceView(texture),sizeDependent));
    }

    ID3D11PixelShader PostShader(string name, string asset = "PostEffects") =>
        Own(_device.CreatePixelShader(ShaderLibrary.Get(asset,name).Span));

    void RunPost(PostTarget destination, ID3D11PixelShader shader, ID3D11ShaderResourceView source,
        ID3D11ShaderResourceView? secondary = null)
    {
        _context.OMSetRenderTargets(destination.Target);
        _context.RSSetViewport(0,0,destination.Width,destination.Height);
        _context.PSSetShaderResource(31,source);
        if (secondary != null) _context.PSSetShaderResource(32,secondary);
        _context.PSSetShader(shader);
        _context.Draw(3,0);
        _context.PSSetShaderResource(31,null!);
        if (secondary != null) _context.PSSetShaderResource(32,null!);
        _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
    }

    ID3D11ShaderResourceView BloomPyramid(ID3D11ShaderResourceView source)
    {
        // Keep the first 2x2 extraction and threshold identical in every mode.
        // Trim only the widest halo levels. A mode change can reuse the same
        // viewport size, so grow the targets lazily and run just the active prefix.
        int limit = _graph!.Asset.PerformanceMode switch
        {
            RenderPerformance.Performance => 3,
            RenderPerformance.Balanced or RenderPerformance.High60 => 4,
            _ => 5
        };
        if (_post.Controls.X == 0) limit = 1;
        int w = _width, h = _height;
        for (int i=0; i<limit; i++)
        {
            w = (w+1)/2;
            h = (h+1)/2;
            if (_downsample.Count <= i) _downsample.Add(NewPostTarget(w,h));
            BloomLevels = i+1;
            if (w <= 2 || h <= 2 || BloomLevels == limit) break;
            if (_upsample.Count <= i) _upsample.Add(NewPostTarget(w,h));
        }
        RunPost(_downsample[0],_bloomShader ??= PostShader("PSBloom"),source);
        for (int i=1; i<BloomLevels; i++)
            RunPost(_downsample[i],_reduceShader ??= PostShader("PSReduce"),_downsample[i-1].Input);
        var result = _downsample[BloomLevels-1].Input;
        for (int i=BloomLevels-2; i>=0; i--)
        {
            RunPost(_upsample[i],_upsampleShader ??= PostShader("PSUpsample"),_downsample[i].Input,result);
            result = _upsample[i].Input;
        }
        return result;
    }

    // AO reads depth alone. Compute it once, either before deferred lighting
    // or after the final depth resolve for paths that still change depth.
    void DrawOcclusion()
    {
        var ao = _performanceMode switch
        {
            RenderPerformance.Quality => _aoSource ??= NewPostTarget(_width,_height,Format.R16_Float),
            RenderPerformance.High60 => _rangeAoSource ??= NewPostTarget((_width+1)/2,(_height+1)/2,Format.R16G16_Float),
            _ => _halfAoSource ??= NewPostTarget((_width+1)/2,(_height+1)/2,Format.R16_Float)
        };
        OcclusionWidth = ao.Width;
        OcclusionHeight = ao.Height;
        _context.OMSetRenderTargets(ao.Target);
        _context.RSSetViewport(0,0,ao.Width,ao.Height);
        _context.PSSetShader(_aoShader ??= PostShader("PSAmbientOcclusion","Scene"));
        _context.Draw(3,0);
        _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
        _context.PSSetShaderResource(34,ao.Input);
    }

    ID3D11ShaderResourceView PreparePostEffects(in FrameData constants, bool effects)
    {
        _finishPost = false;
        var source = _colorView;
        if (!_canUsePost || !effects) return source;
        // RGB in the High60 history is on the unjittered display grid.
        // Alpha still stores the depth at the actual raster sample.
        if (_displayTaa)
        {
            // Refresh detail over a jitter cycle after motion stops, then
            // accumulate longer on a fixed view without resetting depth.
            int age = _cameraMoved ? _historyAge : Math.Min(_historyAge,5+_stillFrames);
            _post.Temporal = new(_currentJitter-_lastJitter, age/(1f+age), _cameraMoved ? 1 : 2);
            bool changingMedia = ActiveFogVolumes>0 || constants.WaterMirror.Y>0 || _transparent.Count>0 ||
                constants.Grade.W>.08f || LastSubmittedParticles>0;
            _post.RasterOffset = new(_currentJitter.X*_width, _currentJitter.Y*_height, changingMedia ? 1 : 0, (float)TemporalDebug);
            _post.Response = new(_wroteCoverage ? 1 : 0,_hadParticles ? 1 : 0,HistoryRetainedOnResize ? 1 : 0,0);
            if (_wantReflection && constants.Grade.W>.08f && constants.Shot.W<.5f)
                _post.Local.W = _validReflection ? 2 : 1;
        }
        DrawRigidMotion(constants.ViewProjection);
        _postBuffer ??= Own(_device.CreateBuffer((uint)Unsafe.SizeOf<PostSettings>(), BindFlags.ConstantBuffer));
        _post.Reprojection = constants.InverseViewProjection * _previousVp;
        _context.UpdateSubresource(_post,_postBuffer);
        _context.PSSetConstantBuffer(8,_postBuffer);
        _context.PSSetShaderResource(3,_postDepthView);
        if (_temporal)
        {
            EnsureHistory(TemporalUpscaleActive ? _outputWidth : _width,TemporalUpscaleActive ? _outputHeight : _height);
            if (!_displayTaa)
            {
                BeginDetail(GpuSection.Temporal);
                RunPost(_nextHistory!,_taaShader ??= PostShader("PSTemporal"),source,_history!.Input);
                EndDetail(GpuSection.Temporal);
                (_history,_nextHistory) = (_nextHistory,_history);
                source = _history!.Input;
            }
            _previousVp = constants.ViewProjection;
        }
        _wasTemporal = _temporal;
        _wasMetering = _post.Meter.W > 0;
        bool meter = _wasMetering || _post.Local.X>0;
        if (meter) BeginDetail(GpuSection.Meter);
        if (_wasMetering)
        {
            _previousMeter ??= NewPostTarget(1,1,Format.R16_Float,false);
            _nextMeter ??= NewPostTarget(1,1,Format.R16_Float,false);
            bool histogram = _post.Percentile.X>0 || _post.Percentile.Y<1 || _post.Percentile.Z>0;
            var shader = histogram ? _histogramShader ??= PostShader("PSMeterHistogram") : _meterShader ??= PostShader("PSMeter");
            RunPost(_nextMeter,shader,source,_previousMeter.Input);
            (_previousMeter,_nextMeter) = (_nextMeter,_previousMeter);
            _context.PSSetShaderResource(30,_previousMeter.Input);
        }
        if (_post.Local.X>0)
        {
            RunPost(_localExposure!,_localExposureShader ??= PostShader("PSLocalExposure"),source);
            _context.PSSetShaderResource(39,_localExposure!.Input);
        }
        if (meter) EndDetail(GpuSection.Meter);
        if (constants.Effects.Z > 0)
        {
            if (constants.MaterialOptions.Z == DeferredOcclusion)
            {
                if (_hasForwardSurfaces) _context.PSSetShaderResource(34,_rangeAoSource!.Input);
            }
            else DrawOcclusion();
        }
        if (constants.Effects.Y > 0) _context.PSSetShaderResource(33,BloomPyramid(source));
        if (_lookLut != null) _context.PSSetShaderResource(35,_lookLut);
        if (_previousLut != null) _context.PSSetShaderResource(36,_previousLut);
        _finishPost = _displayTaa || _post.Shutter.W > 0 || _post.Controls.Y > 0 || _post.Controls.Z > 0 ||
            _post.LensFX.X > 0 || _post.LensFX.Y > 0 || _post.LensFX.Z > 0 ||
            _post.ShadowsTint != Vector4.One || _post.MidtonesTint != Vector4.One || _post.HighlightsTint != Vector4.One;
        // PSPost has already tone-mapped opaque frames to display RGB. Keep
        // linear HDR, history and fractional alpha in their original formats.
        if (_finishPost)
            _finishSource = _performanceMode == RenderPerformance.High60 && constants.ViewMode.Y == 0
                ? _display10 ??= NewPostTarget(_width,_height,Format.R10G10B10A2_UNorm)
                : _display16 ??= NewPostTarget(_width,_height);
        _context.RSSetViewport(0,0,_width,_height);
        return source;
    }

    void FinishPostEffects(ID3D11RenderTargetView output)
    {
        if (!_canUsePost) return;
        if (_finishPost && !TemporalUpscaleActive)
        {
            var source = _finishSource!.Input;
            // Neighbourhood effects on the resolved image need the two-pass
            // path. Cut frames also retain the native spatial AA fallback.
            bool combined = _displayTaa && _post.Controls.W > 0 && _post.Controls.Y == 0 &&
                _post.LensFX.X == 0 && _post.LensFX.Z == 0 && _post.Shutter.W == 0 &&
                (_post.Controls.Z == 0 || _post.Shutter.Z > 0);
            combined |= _displayTaa && TemporalDebug!=TemporalDebugView.None;
            if (_displayTaa)
            {
                BeginDetail(GpuSection.Temporal);
                // Include contact shadows, AO, fog and reflections in the
                // resolve. Grain, shutter blur and sharpening stay outside.
                BindReactiveCoverage();
                _context.PSSetShaderResource(3,_postDepthView);
                if (combined)
                {
                    _displayTargets[0] = _nextHistory!.Target;
                    _displayTargets[1] = output;
                    _context.OMSetRenderTargets(_displayTargets, null);
                    Array.Clear(_displayTargets);
                    _context.PSSetShaderResource(31,source);
                    _context.PSSetShaderResource(32,_history!.Input);
                    _context.PSSetShader(_displayFinishShader ??= PostShader("PSDisplayFinish"));
                    _context.Draw(3,0);
                    _context.PSSetShaderResource(32,null!);
                }
                else
                    RunPost(_nextHistory!,_displayTaaShader ??= PostShader("PSDisplayTemporal"),source,_history!.Input);
                (_history,_nextHistory) = (_nextHistory,_history);
                source = _history!.Input;
                EndReactiveCoverage();
                EndDetail(GpuSection.Temporal);
                _context.PSSetShaderResource(3,null!);
            }
            if (!combined)
            {
                _context.OMSetRenderTargets(output);
                if (_post.LensFX.X > 0) _context.PSSetShaderResource(3,_postDepthView);
                _context.PSSetShaderResource(31,source);
                _context.PSSetShader(_finishShader ??= PostShader("PSFinish"));
                _context.Draw(3,0);
                if (_post.LensFX.X > 0) _context.PSSetShaderResource(3,null!);
            }
            _context.PSSetShaderResource(31,null!);
        }
        _context.PSSetShaderResource(30,null!);
        _context.PSSetShaderResource(33,null!);
        _context.PSSetShaderResource(34,null!);
        _context.PSSetShaderResource(35,null!);
        _context.PSSetShaderResource(36,null!);
        if (_post.Local.X>0) _context.PSSetShaderResource(39,null!);
        if (_post.PreviousLook.Y > 0) _context.PSSetShaderResource(Samples > 1 ? 38u : 37u,null!);
        _context.PSSetConstantBuffer(8,null!);
    }
}
