using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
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
        // Optional suffix consumed only by the standalone post shader.
        public Vector4 Shutter;
    }

    sealed record PostTarget(int Width, int Height, ID3D11RenderTargetView Target, ID3D11ShaderResourceView Input);
    readonly List<(PostProcessVolumeComponent Volume,float Weight)> _volumes = [];
    readonly List<PostTarget> _downsample = [], _upsample = [];
    PostTarget? _finishSource, _aoSource, _previousMeter, _nextMeter, _history, _nextHistory;
    ID3D11Buffer? _postBuffer;
    ID3D11PixelShader? _meterShader, _bloomShader, _reduceShader, _upsampleShader, _finishShader, _taaShader, _aoShader;
    ID3D11ShaderResourceView? _lookLut, _previousLut;
    PostSettings _post;
    bool _finishPost, _canUsePost, _temporal, _wasTemporal, _wasMetering;
    bool _fallbackFxaa;
    public int BloomLevels { get; private set; }
    float _previousTime, _frameDelta;
    object? _viewKey;
    long _cameraIdentity;
    Matrix4x4 _previousVp;
    Matrix4x4 _lastCamera;
    bool _cameraMoved, _lastPostEnabled;
    Vector3 _previousEye, _previousDirection;

    long PostTargetBytes
    {
        get
        {
            long bytes = (_previousMeter != null ? 4L : 0L) + (long)_width*_height *
                ((_history != null ? 16 : 0) + (_finishSource != null ? 8 : 0) + (_aoSource != null ? 2 : 0));
            foreach (var target in _downsample) bytes += 8L*target.Width*target.Height;
            foreach (var target in _upsample) bytes += 8L*target.Width*target.Height;
            if (_rigidMotionTarget != null) bytes += 8L*_width*_height*Samples;
            return bytes;
        }
    }

    void ResetPostTargets()
    {
        _downsample.Clear();
        _upsample.Clear();
        _finishSource = _aoSource = _previousMeter = _nextMeter = _history = _nextHistory = null;
        _rigidMotionTarget = null;
        _viewKey = null;
    }

    Matrix4x4 PreparePostVolumes(Scene scene, RenderFrame frame, RenderPipelineAsset asset, Matrix4x4 vp)
    {
        _volumes.Clear();
        BloomLevels = 0;
        _canUsePost = asset.PostProcessing && frame.ViewMode == SceneViewMode.Lit && frame.Time >= -5 && !frame.Wireframe &&
            Array.Exists(_graph!.Steps, static step => step.Op == RenderGraph.Operation.PostProcess);
        float temporal = 0;
        if (_canUsePost)
        {
            foreach (var obj in scene.Objects)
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
                temporal = Mix(temporal,volume.TemporalAA ? 1 : 0,weight);
        }
        var direction = new Vector3(frame.View.M13, frame.View.M23, frame.View.M33);
        long identity = _frameCamera?.RenderIdentity ?? 0;
        _frameDelta = frame.Time - _previousTime;
        bool cut = identity != _cameraIdentity || !ReferenceEquals(_viewKey,scene.ViewHistoryKey) ||
            _frameDelta < 0 || _frameDelta > .5f ||
            Vector3.DistanceSquared(frame.CameraPosition,_previousEye) > 16 ||
            Vector3.Dot(direction,_previousDirection) < .85f;
        _previousTime = frame.Time;
        _previousEye = frame.CameraPosition;
        _previousDirection = direction;
        _viewKey = scene.ViewHistoryKey;
        _cameraIdentity = identity;
        int pairs = asset.PerformanceMode switch
        {
            RenderPerformance.Performance => 2,
            RenderPerformance.Balanced => 3,
            _ => 4
        };
        _post = new()
        {
            Meter = new(-4,4,2,0), Filter = new(1,1,1,0), Glow = new(1,1,1,1),
            Controls = new(.6f,0,0,0), Screen = new(1f/_width,1f/_height,1,0),
            ShadowsTint = Vector4.One, MidtonesTint = Vector4.One, HighlightsTint = Vector4.One,
            LensFX = new(0,0,0,MathF.Floor(frame.Time*60) % 4096), CameraMotion = Matrix4x4.Identity,
            Shutter = new(pairs, .5f / pairs, 0, 0)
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
        _temporal = temporal > .001f && !frame.TransparentBackground && _stillSample == 0;
        _fallbackFxaa = _canUsePost && asset.PerformanceMode != RenderPerformance.Quality && !_temporal &&
            !frame.TransparentBackground && _frameCamera?.Get<PixelPerfectCameraComponent>() == null;
        _resetRigidMotion = cut || !_canUsePost;
        _currentJitter = Vector2.Zero;
        if (cut) _wasTemporal = _wasMetering = false;
        if (!_canUsePost) _wasMetering = false;
        if (!_temporal) { _wasTemporal = false; return vp; }
        _post.Controls.W = _wasTemporal ? temporal : 0;
        // Halton(2,3), zero-centred. Post-multiplication works for orthographic
        // and perspective projections. A camera cut gets an unjittered first frame.
        if (_wasTemporal)
        {
            ReadOnlySpan<Vector2> offsets = [
                new(.0f,-.16667f), new(-.25f,.16667f), new(.25f,-.38889f), new(-.375f,-.05556f),
                new(.125f,.27778f), new(-.125f,-.27778f), new(.375f,.05556f), new(-.4375f,.38889f)];
            var jitter = offsets[_frameNumber & 7] * (2 * temporal);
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
        if (_fallbackFxaa) _post.Controls.Y = Math.Max(_post.Controls.Y,.85f);
        if (_stillSample != 0) _post.LensFX.X = 0;
        BeginRigidMotion();
        _post.Screen.Z = frame.Effects.X;
        _post.Meter.Z = _wasMetering ? 1-MathF.Exp(-Math.Max(0,_frameDelta)*_post.Meter.Z) : 1;
        _post.Screen.W = _wasMetering ? 1 : 0;
    }

    PostTarget NewPostTarget(int width, int height, Format format = SceneColorFormat)
    {
        using var texture = _device.CreateTexture2D(new Texture2DDescription(format,(uint)width,(uint)height,
            mipLevels:1,bindFlags:BindFlags.RenderTarget | BindFlags.ShaderResource));
        return new(width,height,Own(_device.CreateRenderTargetView(texture),true),
            Own(_device.CreateShaderResourceView(texture),true));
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
            RenderPerformance.Balanced => 4,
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

    ID3D11ShaderResourceView PreparePostEffects(in FrameData constants, bool effects)
    {
        _finishPost = false;
        var source = _colorView;
        if (!_canUsePost || !effects) return source;
        DrawRigidMotion(constants.ViewProjection);
        _postBuffer ??= Own(_device.CreateBuffer((uint)Unsafe.SizeOf<PostSettings>(), BindFlags.ConstantBuffer));
        _post.Reprojection = constants.InverseViewProjection * _previousVp;
        _context.UpdateSubresource(_post,_postBuffer);
        _context.PSSetConstantBuffer(8,_postBuffer);
        _context.PSSetShaderResource(3,_postDepthView);
        if (_temporal)
        {
            _history ??= NewPostTarget(_width,_height);
            _nextHistory ??= NewPostTarget(_width,_height);
            RunPost(_nextHistory,_taaShader ??= PostShader("PSTemporal"),source,_history.Input);
            (_history,_nextHistory) = (_nextHistory,_history);
            source = _history.Input;
            _previousVp = constants.ViewProjection;
        }
        _wasTemporal = _temporal;
        _wasMetering = _post.Meter.W > 0;
        if (_wasMetering)
        {
            _previousMeter ??= NewPostTarget(1,1,Format.R16_Float);
            _nextMeter ??= NewPostTarget(1,1,Format.R16_Float);
            RunPost(_nextMeter,_meterShader ??= PostShader("PSMeter"),source,_previousMeter.Input);
            (_previousMeter,_nextMeter) = (_nextMeter,_previousMeter);
            _context.PSSetShaderResource(30,_previousMeter.Input);
        }
        if (constants.Effects.Z > 0)
        {
            _aoSource ??= NewPostTarget(_width,_height,Format.R16_Float);
            RunPost(_aoSource,_aoShader ??= PostShader("PSAmbientOcclusion","Scene"),source);
            _context.PSSetShaderResource(34,_aoSource.Input);
        }
        if (constants.Effects.Y > 0) _context.PSSetShaderResource(33,BloomPyramid(source));
        if (_lookLut != null) _context.PSSetShaderResource(35,_lookLut);
        if (_previousLut != null) _context.PSSetShaderResource(36,_previousLut);
        _finishPost = _post.Controls.Y > 0 || _post.Controls.Z > 0 ||
            _post.LensFX.X > 0 || _post.LensFX.Y > 0 || _post.LensFX.Z > 0 ||
            _post.ShadowsTint != Vector4.One || _post.MidtonesTint != Vector4.One || _post.HighlightsTint != Vector4.One;
        if (_finishPost) _finishSource ??= NewPostTarget(_width,_height);
        _context.RSSetViewport(0,0,_width,_height);
        return source;
    }

    void FinishPostEffects()
    {
        if (!_canUsePost) return;
        if (_finishPost)
        {
            _context.OMSetRenderTargets(_postTarget);
            if (_post.LensFX.X > 0) _context.PSSetShaderResource(3,_postDepthView);
            _context.PSSetShaderResource(31,_finishSource!.Input);
            _context.PSSetShader(_finishShader ??= PostShader("PSFinish"));
            _context.Draw(3,0);
            if (_post.LensFX.X > 0) _context.PSSetShaderResource(3,null!);
            _context.PSSetShaderResource(31,null!);
        }
        _context.PSSetShaderResource(30,null!);
        _context.PSSetShaderResource(33,null!);
        _context.PSSetShaderResource(34,null!);
        _context.PSSetShaderResource(35,null!);
        _context.PSSetShaderResource(36,null!);
        if (_post.PreviousLook.Y > 0) _context.PSSetShaderResource(Samples > 1 ? 38u : 37u,null!);
        _context.PSSetConstantBuffer(8,null!);
    }
}
