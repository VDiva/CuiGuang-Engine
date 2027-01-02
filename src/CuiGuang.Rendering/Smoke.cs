using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // The fixed-size atlas packs up to eight volumes along Z. Per-volume
    // simulation state is allocated only for animated smoke. Pressure and
    // advection scratch textures are shared across all dispatches.
    const uint SmokeSide = 32;
    sealed record MistGrid(ID3D11ShaderResourceView Read, ID3D11UnorderedAccessView Write);

    [StructLayout(LayoutKind.Sequential)]
    struct SmokeWind
    {
        public Vector4 OriginRadius, AxisSpeed, Wave, Lateral;
    }
    [InlineArray(4)] struct SmokeWindArray { SmokeWind first; }
    [InlineArray(8)] struct SmokeObstacles { Matrix4x4 first; }
    [InlineArray(1024)] struct SmokeCells { uint first; }

    [StructLayout(LayoutKind.Sequential)]
    struct SmokeData
    {
        public Matrix4x4 Domain;
        public Vector4 Tick;
        public Matrix4x4 InverseDomain;
        public Vector4 Source, Flow, Dynamics, AxisWeight;
        public SmokeWindArray Wind;
        public SmokeObstacles Solids;
        public Vector4 AirMinimum, AirScale;
        public SmokeCells MeshCells;
    }

    sealed class MistField
    {
        public SmokeData Data;
        public readonly VolumeObstacles Obstacles=new();
        public MistGrid? State;
        public bool Simulate;
        public bool WantsHistory, WasFineAtlas;
        public int HistoryFrame=-1;
        public Vector3 LastEye, LastAxis;
        public uint LightSide;
        public int LastFrame;
        public long Identity;
        public float LastTime;
    }
    readonly MistField?[] _mistFields = new MistField?[8];
    int _mistMask;
    ID3D11Buffer? _smokeBuffer;
    ID3D11ComputeShader? _fogLight, _smokeAdvect, _smokeDivergence, _smokeRelax, _smokeProject;
    MistGrid? _mistLighting, _fineMistLighting, _smokeScratch, _pressureA, _pressureB;
    bool _fineMist;
    MistGrid? _mistHistory, _fineMistHistory;
    public int FogHistoryVolumes { get; private set; }
    long _mistGridBytes;
    public int ActiveSmokeVolumes { get; private set; }
    public int SmokeSteps { get; private set; }

    // A cheap conservative early-out before the ray/box intersection.
    // Crossing the near plane requires full coverage to avoid a hard cut.
    static Vector4 MistBounds(Matrix4x4 m)
    {
        var lo=Vector2.One;
        var hi=Vector2.Zero;
        for (int i=0;i<8;i++)
        {
            var q=Vector4.Transform(new Vector4((i&1)-.5f,((i>>1)&1)-.5f,((i>>2)&1)-.5f,1),m);
            if (q.W<=1e-5f) return new(0,0,1,1);
            var uv=new Vector2(q.X,-q.Y)*(.5f/q.W)+new Vector2(.5f);
            lo=Vector2.Min(lo,uv);
            hi=Vector2.Max(hi,uv);
        }
        return new(lo.X,lo.Y,hi.X,hi.Y);
    }

    // Transform a unit box into another local space. The axes of its world
    // matrix already carry any scale inherited from its parents.
    static bool MistIntersects(Matrix4x4 m)
    {
        var c=Vector3.Abs(m.Translation);
        return 2*c.X<=1+MathF.Abs(m.M11)+MathF.Abs(m.M21)+MathF.Abs(m.M31) &&
               2*c.Y<=1+MathF.Abs(m.M12)+MathF.Abs(m.M22)+MathF.Abs(m.M32) &&
               2*c.Z<=1+MathF.Abs(m.M13)+MathF.Abs(m.M23)+MathF.Abs(m.M33);
    }

    void PrepareMist(Scene scene, RenderFrame input, int index, long identity,
        LocalFogVolumeComponent fog, Matrix4x4 box, Matrix4x4 inverse, Vector3 wind)
    {
        _mistMask|=1<<index;
        var field=_mistFields[index]??=new();
        ref var data=ref field.Data;
        float time=float.IsFinite(input.Time) ? input.Time : 0;
        float dt=time-field.LastTime;
        // RenderSnapshot clones components. RenderIdentity stays stable
        // across those copies. Rewind, skipped frames or a different owner
        // must never inherit somebody else's velocity field.
        bool reset=!field.Simulate || field.Identity!=identity || field.LastFrame!=_frameNumber-1 ||
                   dt<0 || dt>.5f || field.State==null;
        var viewAxis=new Vector3(input.View.M13,input.View.M23,input.View.M33);
        field.WantsHistory=!fog.SimulateSmoke && fog.LightingHistory>0 && !_captureOnly && _stillSample==0;
        bool reuse=field.WantsHistory && field.HistoryFrame==_frameNumber-1 && field.Identity==identity &&
            dt>=0 && dt<.12f && field.LightSide==(fog.FineLighting ? 64u : SmokeSide) &&
            Vector3.DistanceSquared(field.LastEye,input.CameraPosition)<1 && Vector3.Dot(viewAxis,field.LastAxis)>.975f;
        field.LastEye=input.CameraPosition;
        field.LastAxis=viewAxis;
        var previous=data.Domain;
        field.Identity=identity;
        field.LastTime=time;
        field.LastFrame=_frameNumber;
        field.Simulate=fog.SimulateSmoke;
        field.LightSide=fog.FineLighting ? 64u : SmokeSide;
        data.Domain=box;
        data.Tick=new(index,reset ? 1f/30 : Math.Min(.1f,dt),time,reset ? 1 : 0);
        if (!field.Simulate)
        {
            if (reuse && Matrix4x4.Invert(previous,out var oldInverse))
            {
                data.InverseDomain=oldInverse;
                data.Tick.Y=dt;
                data.Tick.W=-Bounded(fog.LightingHistory,0,.92f);
            }
            return;
        }
        ActiveSmokeVolumes++;
        if (data.Tick.Y<=0) return;

        var extent=new Vector3(Vector3.TransformNormal(Vector3.UnitX,box).Length(),
            Vector3.TransformNormal(Vector3.UnitY,box).Length(),Vector3.TransformNormal(Vector3.UnitZ,box).Length());
        extent=Vector3.Clamp(extent,new(.001f),new(100000));
        float radius=Math.Min(extent.X,Math.Min(extent.Y,extent.Z))*Bounded(fog.SourceRadius,.03f,.5f,.13f);
        var source=Vector3.Clamp(fog.SourcePosition,new(-.5f),new(.5f));
        data.InverseDomain=inverse;
        data.Source=new(float.IsFinite(source.LengthSquared()) ? source : Vector3.Zero,radius);
        data.Flow=new(wind,Bounded(fog.EmissionRate,0,50));
        data.Dynamics=new(Bounded(fog.Buoyancy,-15,15),Bounded(fog.Dissipation,0,20),Bounded(fog.Turbulence,0,15),0);
        Vector3 weight=Vector3.One/(extent*extent);
        data.AxisWeight=new(weight/Vector3.Dot(weight,Vector3.One),0);
        int windCount=0, solids=0;
        float response=Bounded(fog.WindInfluence,0,8);
        data.AirMinimum.W=response;
        if (response<=0 && !fog.Collide) return;
        foreach(var owner in scene.Objects)
        {
            if (!owner.ActiveInHierarchy) continue;
            if (response>0 && windCount<4 && owner.Get<WindZoneComponent>() is
                {Enabled:true,AirOnly:false,Opening:>0} zone && WindField.Axis(owner,out var axis))
            {
                float reach=Bounded(zone.Radius,0,1e5f);
                if (reach==0 || Vector3.Distance(owner.WorldPosition,box.Translation)<reach+extent.Length()*.5f)
                {
                    float speed=response*Bounded(zone.Strength,-50,50)*Unit(zone.Opening);
                    var right=Vector3.Normalize(Vector3.Cross(Math.Abs(axis.Y)<.97f ? Vector3.UnitY : Vector3.UnitX,axis));
                    data.Wind[windCount++]=new SmokeWind
                    {
                        OriginRadius=new(owner.WorldPosition,reach),
                        AxisSpeed=new(axis*speed,Bounded(zone.Speed,-50,50)),
                        Wave=new(axis,Bounded(zone.Turbulence,0,8)),
                        Lateral=new(right,speed*Bounded(zone.Crosswind,0,2))
                    };
                }
            }
            if (fog.Collide && solids<8 && owner.Get<ColliderComponent>() is
                {Enabled:true,Trigger:false,Shape:CollisionShape.Box or CollisionShape.Sphere} c)
            {
                var world=Matrix4x4.CreateScale(Vector3.Abs(c.Size))*Matrix4x4.CreateTranslation(c.Center)*owner.World;
                if (MistIntersects(world*inverse) && Matrix4x4.Invert(world,out var inv))
                {
                    var transform=box*inv;
                    // Affine position only uses xyz. Tag spheres in the unused w column.
                    transform.M44=c.Shape==CollisionShape.Sphere ? 0 : 1;
                    data.Solids[solids++]=transform;
                }
            }
        }
        data.Dynamics.W=windCount;
        data.AxisWeight.W=solids;
        if(fog.Collide)field.Obstacles.Fill(scene,box,(int)SmokeSide,data.MeshCells);
        else ((Span<uint>)data.MeshCells).Clear();
    }

    MistGrid CreateMistGrid(Format format=Format.R16G16B16A16_Float, uint count=1, uint side=SmokeSide)
    {
        using var volume=_device.CreateTexture3D(new Texture3DDescription(format,side,side,SmokeSide*count,
            mipLevels:1,bindFlags:BindFlags.ShaderResource|BindFlags.UnorderedAccess));
        var grid=new MistGrid(Own(_device.CreateShaderResourceView(volume)),Own(_device.CreateUnorderedAccessView(volume)));
        _mistGridBytes+=(long)side*side*SmokeSide*count*(format==Format.R16G16_Float ? 4 : 8);
        return grid;
    }

    void RunSmokeKernel(ID3D11ComputeShader kernel, MistGrid state, MistGrid? pressure, MistGrid target,uint output)
    {
        _context.CSSetShader(kernel);
        _context.CSSetShaderResource(0,state.Read);
        if (pressure!=null) _context.CSSetShaderResource(1,pressure.Read);
        _context.CSSetUnorderedAccessView(output,target.Write,uint.MaxValue);
        _context.Dispatch(SmokeSide/4,SmokeSide/4,SmokeSide/4);
        _context.CSSetUnorderedAccessView(output,null!,uint.MaxValue);
        _context.CSSetShaderResource(0,null!);
        if (pressure!=null) _context.CSSetShaderResource(1,null!);
    }

    void AdvanceSmoke(MistField field)
    {
        // The air solve may run after visibility preparation. Bind this frame's
        // world-space domain immediately before advecting smoke.
        ref var data=ref field.Data;
        data.AirMinimum=new(_airMin,data.AirMinimum.W);
        data.AirScale=_airView!=null && data.AirMinimum.W>0 ? new(Vector3.One/_airSize,AirExchange.Side) : default;
        var state=field.State??=CreateMistGrid();
        _smokeScratch??=CreateMistGrid();
        _pressureA??=CreateMistGrid(Format.R16G16_Float);
        _pressureB??=CreateMistGrid(Format.R16G16_Float);
        _smokeAdvect??=Own(_device.CreateComputeShader(ShaderLibrary.Get("Smoke","CSAdvect").Span));
        _smokeDivergence??=Own(_device.CreateComputeShader(ShaderLibrary.Get("Smoke","CSDivergence").Span));
        _smokeRelax??=Own(_device.CreateComputeShader(ShaderLibrary.Get("Smoke","CSRelax").Span));
        _smokeProject??=Own(_device.CreateComputeShader(ShaderLibrary.Get("Smoke","CSProject").Span));
        // Substep long frames rather than making the plume jump through a collider.
        int steps=Math.Clamp((int)Math.Ceiling(field.Data.Tick.Y*30-.0001f),1,3);
        field.Data.Tick.Y/=steps;
        if (data.AirScale.W>0) _context.CSSetShaderResource(3,_airView!);
        for(int s=0;s<steps;s++)
        {
            _context.UpdateSubresource(field.Data,_smokeBuffer!);
            RunSmokeKernel(_smokeAdvect,state,null,_smokeScratch,0);
            RunSmokeKernel(_smokeDivergence,_smokeScratch,null,_pressureA,1);
            for(int i=0;i<2;i++)
            {
                RunSmokeKernel(_smokeRelax,_smokeScratch,_pressureA,_pressureB,1);
                RunSmokeKernel(_smokeRelax,_smokeScratch,_pressureB,_pressureA,1);
            }
            RunSmokeKernel(_smokeProject,_smokeScratch,_pressureA,state,0);
            field.Data.Tick.W=0;
            SmokeSteps++;
        }
        if (data.AirScale.W>0) _context.CSSetShaderResource(3,null!);
    }

    void DrawMistFields()
    {
        BeginDetail(GpuSection.Fog);
        var lighting = _fineMist ? (_fineMistLighting??=CreateMistGrid(count:8,side:64)) :
            (_mistLighting??=CreateMistGrid(count:8));
        _smokeBuffer??=Own(_device.CreateBuffer((uint)Unsafe.SizeOf<SmokeData>(),BindFlags.ConstantBuffer));
        _fogLight??=Own(_device.CreateComputeShader(ShaderLibrary.Get("SmokeLighting","CSFogLight").Span));
        _context.PSSetShaderResource(77,null!);
        bool accumulate=false;
        for(int i=0;i<8;i++) if ((_mistMask & (1<<i))!=0) accumulate|=_mistFields[i]!.WantsHistory;
        if (accumulate)
        {
            var history=_fineMist ? (_fineMistHistory??=CreateMistGrid(count:8,side:64)) :
                (_mistHistory??=CreateMistGrid(count:8));
            _context.CSSetShaderResource(79,history.Read);
        }
        _context.CSSetConstantBuffer(0,_frameBuffer);
        if (_lightQualityBuffer!=null) _context.CSSetConstantBuffer(5,_lightQualityBuffer);
        _context.CSSetConstantBuffer(9,_qualityBuffer!);
        _context.CSSetConstantBuffer(10,_smokeBuffer);
        _context.CSSetSampler(0,_shadowSampler);
        _context.CSSetSampler(2,_clampSampler);
        if (_cloudSunEnabled) _context.CSSetShaderResource(76,_cloudSunView!);
        if (LocalShadowFaces>0) _context.CSSetShaderResource(14,_localShadowView!);
        _context.CSSetShaderResource(7,_far.Resource);
        for (int i=0;i<_boundCookies;i++)
            _context.CSSetShaderResource((uint)(42+i),_cookieViews[i]!);
        try
        {
            for(int i=0;i<8;i++)
            {
                if ((_mistMask & (1<<i))==0) continue;
                var field=_mistFields[i]!;
                if (field.Data.Tick.W<0)
                {
                    if (field.WasFineAtlas!=_fineMist) field.Data.Tick.W=1;
                    else FogHistoryVolumes++;
                }
                if (field.Simulate && field.Data.Tick.Y>0)
                {
                    var section=(GpuSection)((int)GpuSection.Smoke0+i);
                    BeginDetail(section);
                    AdvanceSmoke(field);
                    EndDetail(section);
                }
                else _context.UpdateSubresource(field.Data,_smokeBuffer);
                _context.CSSetShader(_fogLight);
                _context.CSSetShaderResource(0,_near.Resource);
                if (field.Simulate) _context.CSSetShaderResource(78,field.State!.Read);
                _context.CSSetUnorderedAccessView(0,lighting.Write,uint.MaxValue);
                _context.Dispatch(field.LightSide/4,field.LightSide/4,SmokeSide/4);
                field.HistoryFrame=field.WantsHistory?_frameNumber:-1;
                field.WasFineAtlas=_fineMist;
                _context.CSSetUnorderedAccessView(0,null!,uint.MaxValue);
                if (field.Simulate) _context.CSSetShaderResource(78,null!);
            }
        }
        finally
        {
            _context.CSSetUnorderedAccessView(0,null!,uint.MaxValue);
            _context.CSSetUnorderedAccessView(1,null!,uint.MaxValue);
            _context.CSSetShaderResource(0,null!);
            _context.CSSetShaderResource(1,null!);
            _context.CSSetShaderResource(3,null!);
            _context.CSSetShaderResource(7,null!);
            _context.CSSetShaderResource(14,null!);
            for (int i=0;i<_boundCookies;i++) _context.CSSetShaderResource((uint)(42+i),null!);
            _context.CSSetShaderResource(76,null!);
            _context.CSSetShaderResource(78,null!);
            if (accumulate) _context.CSSetShaderResource(79,null!);
            _context.CSSetConstantBuffer(0,null!);
            if (_lightQualityBuffer!=null) _context.CSSetConstantBuffer(5,null!);
            _context.CSSetConstantBuffer(9,null!);
            _context.CSSetConstantBuffer(10,null!);
            _context.CSSetSampler(0,null!);
            _context.CSSetSampler(2,null!);
            _context.CSSetShader(null!);
        }
        if (accumulate)
        {
            if (_fineMist) (_fineMistLighting,_fineMistHistory)=(_fineMistHistory,_fineMistLighting);
            else (_mistLighting,_mistHistory)=(_mistHistory,_mistLighting);
        }
        _context.PSSetShaderResource(77,lighting.Read);
        EndDetail(GpuSection.Fog);
    }
}
