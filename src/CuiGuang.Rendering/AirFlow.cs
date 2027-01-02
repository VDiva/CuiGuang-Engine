using CuiGuang.Core;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Format=Vortice.DXGI.Format;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    ID3D11ShaderResourceView? _airView;
    Vector3 _airMin,_airSize;
    AirSolver? _airSolver;
    public int AirSteps { get; private set; }
    public int AirReadbacks { get; private set; }

    void PrepareAir(Scene scene,RenderFrame frame)
    {
        _airView=null;
        if (_captureOnly) return;
        foreach(var owner in scene.Objects)
        {
            if (owner.Get<AirFlowComponent>() is not {Enabled:true} flow || !owner.ActiveInHierarchy) continue;
            var size=flow.Extent;
            var min=owner.WorldPosition-.5f*size;
            if (!float.IsFinite(min.LengthSquared())) continue;
            _airSolver??=new(this);
            _airView=_airSolver.Tick(this,scene,flow,min,size,frame.Time);
            _airMin=min;
            _airSize=size;
            return;
        }
        _airSolver?.Detach();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AirSource { public Vector4 OriginRadius,AxisSpeed,Wave,Drive; }
    [InlineArray(8)] struct AirSources { AirSource first; }
    [InlineArray(16)] struct AirSolids { Matrix4x4 first; }
    [InlineArray(432)] struct AirCells { uint first; }
    [StructLayout(LayoutKind.Sequential)]
    struct AirConstants
    {
        public Vector4 MinimumStep,ExtentTime,Config,Parameters;
        public AirSources Sources;
        public AirSolids Solids;
        public AirCells MeshCells;
    }
    sealed class AirSolver
    {
        const int Side=AirExchange.Side;
        const uint Row=Side*16;
        const float Interval=1f/30;
        sealed record Grid(ID3D11Texture3D Texture,ID3D11ShaderResourceView Read,ID3D11UnorderedAccessView Write);
        readonly ID3D11ComputeShader advect,curl,divergence,relax,project;
        readonly ID3D11Buffer parameters;
        readonly VolumeObstacles obstacles=new();
        Grid state,work;
        readonly Grid pressureA,pressureB;
        readonly ID3D11Texture3D reaction;
        readonly ID3D11ShaderResourceView reactionView;
        readonly ID3D11Texture3D[] staging=new ID3D11Texture3D[3];
        readonly Vector4[] forces=new Vector4[AirExchange.Count];
        Vector4[] read=new Vector4[AirExchange.Count];
        AirExchange? exchange;
        Vector3 minimum,extent;
        int head,pending;
        bool dirty;
        float time,accumulator;

        public AirSolver(Renderer r)
        {
            ID3D11ComputeShader Kernel(string name) => r.Own(r._device.CreateComputeShader(ShaderLibrary.Get("AirFlow",name).Span));
            Grid Allocate(Format format)
            {
                var tex=r.Own(r._device.CreateTexture3D(new Texture3DDescription(format,Side,Side,Side,
                    mipLevels:1,bindFlags:BindFlags.ShaderResource|BindFlags.UnorderedAccess)));
                return new(tex,r.Own(r._device.CreateShaderResourceView(tex)),r.Own(r._device.CreateUnorderedAccessView(tex)));
            }
            advect=Kernel("CSAdvect"); curl=Kernel("CSCurl"); divergence=Kernel("CSDivergence");
            relax=Kernel("CSRelax"); project=Kernel("CSProject");
            parameters=r.Own(r._device.CreateBuffer((uint)Unsafe.SizeOf<AirConstants>(),BindFlags.ConstantBuffer));
            state=Allocate(Format.R32G32B32A32_Float);
            work=Allocate(Format.R32G32B32A32_Float);
            pressureA=Allocate(Format.R32G32_Float);
            pressureB=Allocate(Format.R32G32_Float);
            reaction=r.Own(r._device.CreateTexture3D(new Texture3DDescription(Format.R32G32B32A32_Float,
                Side,Side,Side,mipLevels:1,bindFlags:BindFlags.ShaderResource)));
            reactionView=r.Own(r._device.CreateShaderResourceView(reaction));
            for(int i=0;i<staging.Length;i++)
                staging[i]=r.Own(r._device.CreateTexture3D(new Texture3DDescription(Format.R32G32B32A32_Float,
                    Side,Side,Side,mipLevels:1,bindFlags:BindFlags.None,usage:ResourceUsage.Staging,cpuAccessFlags:CpuAccessFlags.Read)));
        }

        public void Detach()
        {
            exchange?.Reset();
            exchange=null;
            head=pending=0;
            dirty=false;
        }

        void QueueLatest(ID3D11DeviceContext context)
        {
            if (!dirty || pending==staging.Length) return;
            context.CopyResource(staging[(head+pending)%staging.Length],state.Texture);
            pending++;
            dirty=false;
        }

        unsafe void ReadLatest(Renderer r)
        {
            for(int i=pending-1;i>=0;i--)
            {
                int slot=(head+i)%staging.Length;
                var source=staging[slot];
                var result=r._context.Map(source,0,MapMode.Read,MapFlags.DoNotWait,out var mapped);
                if(result==Vortice.DXGI.ResultCode.WasStillDrawing) continue;
                result.CheckError();
                try
                {
                    for(int z=0;z<Side;z++)
                    for(int y=0;y<Side;y++)
                        new ReadOnlySpan<Vector4>((byte*)mapped.DataPointer+z*mapped.DepthPitch+y*mapped.RowPitch,Side)
                            .CopyTo(read.AsSpan((z*Side+y)*Side,Side));
                }
                finally { r._context.Unmap(source,0); }
                read=exchange!.Publish(read,minimum,extent);
                r.AirReadbacks++;
                head=(slot+1)%staging.Length;
                pending-=i+1;
                return;
            }
        }

        static void Gather(Scene scene,AirFlowComponent flow,Vector3 min,Vector3 size,ref AirConstants data)
        {
            var domain=Matrix4x4.CreateScale(size)*Matrix4x4.CreateTranslation(min+.5f*size);
            int count=0,solid=0;
            foreach(var owner in scene.Objects)
            {
                if (!owner.ActiveInHierarchy) continue;
                foreach(var c in owner.Components)
                {
                    if (!c.Enabled) continue;
                    if (count<8 && c is WindZoneComponent zone && WindField.Axis(owner,out var axis))
                    {
                        float radius=Bounded(zone.Radius,0,1e5f);
                        var p=owner.WorldPosition;
                        if (!float.IsFinite(p.LengthSquared()) || zone.Opening<=0 || zone.Strength==0 ||
                            radius>0 && Vector3.DistanceSquared(p,Vector3.Clamp(p,min,min+size))>=radius*radius) continue;
                        data.Sources[count++]=new()
                        {
                            OriginRadius=new(p,radius),AxisSpeed=new(axis,Bounded(zone.Speed,-50,50)),
                            Wave=new(Bounded(zone.Strength,-50,50),Bounded(zone.Turbulence,0,8),Bounded(zone.Crosswind,0,2),0),
                            Drive=new(Bounded(flow.Drive,0,32),Unit(zone.Opening),0,0)
                        };
                    }
                    if (flow.Collide && solid<16 &&
                        c is ColliderComponent {Trigger:false,Shape:CollisionShape.Box or CollisionShape.Sphere} col)
                    {
                        var world=Matrix4x4.CreateScale(Vector3.Abs(col.Size))*Matrix4x4.CreateTranslation(col.Center)*owner.World;
                        if(!Matrix4x4.Invert(world,out var inv) || !MistIntersects(domain*inv)) continue;
                        inv.M44=col.Shape==CollisionShape.Sphere ? 0 : 1;
                        data.Solids[solid++]=inv;
                    }
                }
            }
            data.Config=new(Bounded(flow.Dissipation,0,12),Bounded(flow.Vorticity,0,8),count,solid);
        }

        static void Dispatch(ID3D11DeviceContext ctx,ID3D11ComputeShader kernel,Grid velocity,Grid? pressure,Grid output,uint slot)
        {
            ctx.CSSetShader(kernel);
            ctx.CSSetShaderResource(0,velocity.Read);
            if(pressure!=null) ctx.CSSetShaderResource(1,pressure.Read);
            ctx.CSSetUnorderedAccessView(slot,output.Write,uint.MaxValue);
            ctx.Dispatch(Side/4,Side/4,Side/4);
            ctx.CSSetUnorderedAccessView(slot,null!,uint.MaxValue);
            ctx.CSSetShaderResource(0,null!);
            if(pressure!=null) ctx.CSSetShaderResource(1,null!);
        }

        public ID3D11ShaderResourceView Tick(Renderer r,Scene scene,AirFlowComponent flow,Vector3 min,Vector3 size,float now)
        {
            if(!float.IsFinite(now)) now=0;
            float dt=now-time;
            time=now;
            bool reset=exchange!=flow.Exchange || minimum!=min || extent!=size || dt<0 || dt>.5f;
            if(reset)
            {
                Detach();
                exchange=flow.Exchange;
                exchange.Reset();
                minimum=min; extent=size;
                accumulator=Interval;
            }
            else
            {
                if (pending>0 && r.EnableGpuProfiling && r._recording is {} slot)
                {
                    long start=System.Diagnostics.Stopwatch.GetTimestamp();
                    ReadLatest(r);
                    slot.AirReadCpu=System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                }
                else if(pending>0) ReadLatest(r);
                accumulator=Math.Min(.1f,accumulator+dt);
            }
            if (accumulator<Interval-1e-6f)
            {
                QueueLatest(r._context);
                return state.Read;
            }
            var ctx=r._context;
            AirConstants data=default;
            Gather(scene,flow,min,size,ref data);
            bool meshWalls=flow.Collide && obstacles.Fill(scene,Matrix4x4.CreateScale(size)*Matrix4x4.CreateTranslation(min+size*.5f),Side,data.MeshCells);
            if(r._windScale!=1)
                for(int i=0;i<(int)data.Config.Z;i++) data.Sources[i].Wave.X*=r._windScale;
            bool feedback=exchange!.Drain(forces) && flow.FabricFeedback>0;
            r.BeginDetail(GpuSection.Air);
            if(feedback) ctx.UpdateSubresource(forces,reaction,rowPitch:Row,depthPitch:Row*Side);
            ctx.CSSetConstantBuffer(11,parameters);
            ctx.CSSetSampler(2,r._clampSampler);
            if(feedback) ctx.CSSetShaderResource(2,reactionView);
            try
            {
                while(accumulator>=Interval-1e-6f)
                {
                    accumulator=Math.Max(0,accumulator-Interval);
                    data.MinimumStep=new(min,Interval);
                    data.ExtentTime=new(size,now-accumulator);
                    data.Parameters=new(reset?1:0,feedback?Bounded(flow.FabricFeedback,0,4):0,meshWalls?1:0,0);
                    ctx.UpdateSubresource(data,parameters);
                    Dispatch(ctx,advect,state,null,work,0);
                    if (data.Config.Y>0) Dispatch(ctx,curl,work,null,state,0);
                    else (work,state)=(state,work);
                    Dispatch(ctx,divergence,state,null,pressureA,1);
                    var p=pressureA;
                    var q=pressureB;
                    int iterations=Math.Clamp(flow.PressureIterations,2,20);
                    for(int i=0;i<iterations;i++)
                    {
                        Dispatch(ctx,relax,state,p,q,1);
                        (p,q)=(q,p);
                    }
                    Dispatch(ctx,project,state,p,work,0);
                    (state,work)=(work,state);
                    r.AirSteps++;
                    feedback=reset=false;
                }
                dirty=true;
                QueueLatest(ctx);
            }
            finally
            {
                ctx.CSSetShaderResource(2,null!);
                ctx.CSSetSampler(2,null!);
                ctx.CSSetConstantBuffer(11,null!);
                ctx.CSSetShader(null!);
                r.EndDetail(GpuSection.Air);
            }
            return state.Read;
        }
    }
}
