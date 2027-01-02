using CuiGuang.Core;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Format = Vortice.DXGI.Format;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    const int MaxFluidFields = 4, MaxFluidSources = 32;
    readonly List<FluidDomain> _fluidDomains = new(MaxFluidFields);
    FluidPrograms? _fluidPrograms;
    public int ActiveFluidFields => _fluidDomains.Count;
    public int FluidSteps { get; private set; }
    public int FluidEmitterCount { get; private set; }
    public int FluidReadbacks { get; private set; }

    internal bool TryGetFluid(int channel, out FluidTexture texture)
    {
        foreach (var domain in _fluidDomains)
        {
            if (Math.Clamp(domain.Field.Channel, 0, 255) != channel) continue;
            texture = new(domain.View, domain.Center, domain.Size, domain.Side, domain.Field.Vertical);
            return true;
        }
        texture = default;
        return false;
    }

    void PrepareFluids(Scene scene, RenderFrame frame)
    {
        FluidSteps = FluidEmitterCount = FluidReadbacks = 0;
        if (_captureOnly) return;
        foreach (var domain in _fluidDomains) domain.Active = false;
        int count = 0;
        foreach (var owner in scene.Objects)
        {
            if (owner.Get<FluidFieldComponent>() is not { Enabled:true } field || !owner.ActiveInHierarchy) continue;
            var center = owner.WorldPosition;
            if (field.FollowCamera)
                center = field.Vertical ? new(frame.CameraPosition.X, frame.CameraPosition.Y, center.Z)
                                        : new(frame.CameraPosition.X, center.Y, frame.CameraPosition.Z);
            if (!float.IsFinite(center.LengthSquared())) continue;
            int side = field.Resolution < 96 ? 64 : field.Resolution < 192 ? 128 : 256;
            FluidDomain? current = null;
            foreach (var candidate in _fluidDomains)
                if (candidate.Exchange == field.Exchange) { current = candidate; break; }
            if (current != null && current.Side != side)
            {
                current.Dispose();
                _fluidDomains.Remove(current);
                current = null;
            }
            _fluidPrograms ??= new(this);
            if (current == null)
            {
                current = new(this, side, field.Exchange);
                _fluidDomains.Add(current);
            }
            current.Active = true;
            if (count == 0) BeginDetail(GpuSection.Fluid);
            current.Tick(this, scene, field, center, frame.Time, _fluidPrograms);
            FluidEmitterCount += current.Sources;
            if (++count == MaxFluidFields) break;
        }
        if (count > 0) EndDetail(GpuSection.Fluid);
        for (int i = _fluidDomains.Count - 1; i >= 0; --i)
        {
            if (_fluidDomains[i].Active) continue;
            _fluidDomains[i].Dispose();
            _fluidDomains.RemoveAt(i);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FluidSource { public Vector4 Segment, Force, Brush; }
    [InlineArray(MaxFluidSources)] struct FluidSources { FluidSource first; }
    [StructLayout(LayoutKind.Sequential)]
    struct FluidParameters
    {
        public Vector4 Grid, Origin, Dynamics, Flow, KeepCoordinates;
        public FluidSources Sources;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FluidSurface
    {
        public Matrix4x4 ViewProjection;
        public Vector4 CenterSize, Shape, Color, Accent, EyeTime, Sun, FlowBlend;
    }

    sealed class FluidPrograms
    {
        public readonly ID3D11ComputeShader Advect, Tracks, Divergence, Relax, Project, Coordinates, Ripple;
        public readonly ID3D11Buffer Parameters, Surface;
        public readonly ID3D11VertexShader Vertex;
        public readonly ID3D11PixelShader Pixel;
        public FluidPrograms(Renderer r)
        {
            ID3D11ComputeShader Load(string entry) =>
                r.Own(r._device.CreateComputeShader(ShaderLibrary.Get("FluidField", entry).Span));
            Advect = Load("CSAdvect");
            Tracks = Load("CSTracks");
            Divergence = Load("CSDivergence");
            Ripple = Load("CSRipple");
            Relax = Load("CSRelax");
            Project = Load("CSProject");
            Coordinates = Load("CSCoordinates");
            Parameters = r.Own(r._device.CreateBuffer((uint)Unsafe.SizeOf<FluidParameters>(), BindFlags.ConstantBuffer));
            Surface = r.Own(r._device.CreateBuffer((uint)Unsafe.SizeOf<FluidSurface>(), BindFlags.ConstantBuffer));
            Vertex = r.Own(r._device.CreateVertexShader(ShaderLibrary.Get("FluidDisplay", "VSFluid").Span));
            Pixel = r.Own(r._device.CreatePixelShader(ShaderLibrary.Get("FluidDisplay", "PSFluid").Span));
        }
    }

    static float FluidClamp(float value, float min, float max) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : Math.Max(0, min);

    sealed class FluidDomain : IDisposable
    {
        record Grid(ID3D11Texture2D Texture, ID3D11ShaderResourceView Read, ID3D11UnorderedAccessView Write) : IDisposable
        {
            public void Dispose() { Write.Dispose(); Read.Dispose(); Texture.Dispose(); }
        }
        readonly record struct Stamp(long Id, Vector2 Position);
        readonly record struct Region(Vector3 Center, float Size, float Thickness, bool Vertical);
        Grid? pressureA, pressureB, waves;
        bool waveReady;
        public bool RequestWaves, RequestFoam;
        public ID3D11ShaderResourceView? Waves => waveReady ? waves?.Read : null;
        Grid state, work;
        Grid? coordinates;
        float phase;
        bool advectDetail;
        Stamp[] history = new Stamp[MaxFluidSources], next = new Stamp[MaxFluidSources];
        readonly ID3D11Texture2D[] staging = new ID3D11Texture2D[3];
        readonly Region[] regions = new Region[3];
        Vector4[]? decoded;
        int head, pending, channel;
        float time, accumulated;
        bool initialized, trails, dirty;
        Region region;
        public readonly FluidExchange Exchange;
        public readonly int Side;
        public FluidFieldComponent Field { get; private set; } = null!;
        public Vector3 Center => region.Center;
        public float Size => region.Size;
        public ID3D11ShaderResourceView View => state.Read;
        public ID3D11ShaderResourceView? Detail => advectDetail ? coordinates?.Read : null;
        public float Blend => .5f - .5f * MathF.Cos(phase * MathF.Tau);
        public bool Active;
        public int Sources { get; private set; }

        public FluidDomain(Renderer r, int side, FluidExchange exchange)
        {
            Side = side;
            Exchange = exchange;
            state = Create(r, Format.R16G16B16A16_Float);
            work = Create(r, Format.R16G16B16A16_Float);
        }

        Grid Create(Renderer r, Format format)
        {
            var t = r._device.CreateTexture2D(new Texture2DDescription(format, (uint)Side, (uint)Side,
                mipLevels:1, bindFlags:BindFlags.ShaderResource | BindFlags.UnorderedAccess));
            return new(t, r._device.CreateShaderResourceView(t), r._device.CreateUnorderedAccessView(t));
        }

        public void Dispose()
        {
            state.Dispose();
            work.Dispose();
            pressureA?.Dispose();
            pressureB?.Dispose();
            waves?.Dispose();
            coordinates?.Dispose();
            ReleaseReadback();
        }

        void ReleaseReadback()
        {
            Exchange.Reset();
            head = pending = 0;
            decoded = null;
            foreach (var t in staging) t?.Dispose();
            Array.Clear(staging);
        }

        unsafe void Poll(Renderer r)
        {
            for (int i = pending - 1; i >= 0; --i)
            {
                int slot = (head + i) % staging.Length;
                var t = staging[slot];
                var result = r._context.Map(t, 0, MapMode.Read, MapFlags.DoNotWait, out var mapped);
                if (result == Vortice.DXGI.ResultCode.WasStillDrawing) continue;
                result.CheckError();
                try
                {
                    for (int y = 0; y < Side; ++y)
                    {
                        var row = (Half*)((byte*)mapped.DataPointer + y * mapped.RowPitch);
                        for (int x = 0; x < Side; ++x, row += 4)
                            decoded![y * Side + x] = new((float)row[0], (float)row[1], (float)row[2], (float)row[3]);
                    }
                }
                finally { r._context.Unmap(t, 0); }
                var a = regions[slot];
                decoded = Exchange.Publish(decoded!, Side, a.Center, a.Size, a.Thickness, a.Vertical);
                head = (slot + 1) % staging.Length;
                pending -= i + 1;
                ++r.FluidReadbacks;
                break;
            }
        }

        void Queue(Renderer r)
        {
            if (!Field.Readback || pending == staging.Length || !dirty) return;
            decoded ??= new Vector4[Side * Side];
            int slot = (head + pending) % staging.Length;
            staging[slot] ??= r._device.CreateTexture2D(new Texture2DDescription(Format.R16G16B16A16_Float,
                (uint)Side, (uint)Side, mipLevels:1, bindFlags:BindFlags.None, usage:ResourceUsage.Staging,
                cpuAccessFlags:CpuAccessFlags.Read));
            regions[slot] = region;
            r._context.CopyResource(staging[slot], state.Texture);
            ++pending;
            dirty = false;
        }

        static Vector2 Plane(Vector3 p, bool xy) => new(p.X, xy ? p.Y : p.Z);
        static float Depth(Vector3 p, bool xy) => xy ? p.Z : p.Y;
        static Vector2 Speed(Vector2 v) => new(FluidClamp(v.X, -256, 256), FluidClamp(v.Y, -256, 256));

        void Gather(Scene scene, float elapsed, ref FluidParameters data)
        {
            bool xy = region.Vertical;
            int n = 0;
            foreach (var owner in scene.Objects)
            {
                if (owner.Get<FluidEmitterComponent>() is not { Enabled:true } e ||
                    Math.Clamp(e.Channel, 0, 255) != channel || !owner.ActiveInHierarchy) continue;
                var offset = owner.WorldPosition - Center;
                if (!float.IsFinite(offset.LengthSquared()) || MathF.Abs(Depth(offset, xy)) > .5f * region.Thickness) continue;
                float radius = FluidClamp(e.Radius, .005f, 512);
                float height = e.Brush == FluidBrush.Box ? FluidClamp(e.RadiusY, .005f, 512) : radius;
                var d = Vector2.Abs(Plane(offset, xy)) - new Vector2(radius, height);
                if (Math.Max(d.X, d.Y) > Size * .5f + 2 * data.Grid.Y) continue;
                var pos = Plane(owner.WorldPosition, xy);
                var old = pos;
                for (int j = 0; j < Sources; ++j)
                    if (history[j].Id == owner.RenderIdentity) { old = history[j].Position; break; }
                if (Vector2.DistanceSquared(old, pos) > Size * Size * .25f) old = pos;
                var velocity = (pos - old) * (FluidClamp(e.Motion, -4, 4) / elapsed);
                if (e.Brush == FluidBrush.Source) velocity += Speed(Plane(e.Velocity, xy));
                next[n] = new(owner.RenderIdentity, pos);
                data.Sources[n++] = new FluidSource
                {
                    Segment = new(old.X, old.Y, pos.X, pos.Y),
                    Force = new(Speed(velocity), FluidClamp(e.Density, 0, 30), FluidClamp(e.Force, 0, 80)),
                    Brush = new(radius, height, Math.Clamp((int)e.Brush, 0, 2), FluidClamp(e.Swirl, -20, 20))
                };
                if (n == MaxFluidSources) break;
            }
            (history, next) = (next, history);
            Sources = n;
            data.Grid.W = n;
        }

        void Dispatch(ID3D11DeviceContext context, ID3D11ComputeShader kernel, Grid? source, Grid? pressure, Grid output, uint slot)
        {
            context.CSSetShader(kernel);
            if (source != null) context.CSSetShaderResource(0, source.Read);
            if (pressure != null) context.CSSetShaderResource(1, pressure.Read);
            context.CSSetUnorderedAccessView(slot, output.Write, uint.MaxValue);
            context.Dispatch((uint)Side / 8, (uint)Side / 8, 1);
            context.CSSetUnorderedAccessView(slot, null!, uint.MaxValue);
            if (source != null) context.CSSetShaderResource(0, null!);
            if (pressure != null) context.CSSetShaderResource(1, null!);
        }

        public void Tick(Renderer r, Scene scene, FluidFieldComponent f, Vector3 center, float now, FluidPrograms program)
        {
            Field = f;
            float size = FluidClamp(f.Size, .5f, 1024), cell = size / Side;
            float interval = 1f / Math.Clamp(f.UpdateRate, 15, 60);
            if (!float.IsFinite(now)) now = 0;
            float elapsed = now - time;
            time = now;
            int nextChannel = Math.Clamp(f.Channel, 0, 255);
            bool reset = !initialized || trails != f.TrailsOnly || channel != nextChannel ||
                size != Size || f.Vertical != region.Vertical || elapsed < 0 || elapsed > .5f ||
                MathF.Abs(Depth(center - Center, f.Vertical)) > .5f * region.Thickness;
            var move = (Plane(center, f.Vertical) - Plane(Center, f.Vertical)) / cell;
            var shift = new Vector2(MathF.Round(move.X), MathF.Round(move.Y));
            if (MathF.Max(MathF.Abs(shift.X), MathF.Abs(shift.Y)) >= Side) reset = true;
            if (reset)
            {
                waveReady = false;
                Sources = head = pending = 0;
                Exchange.Reset();
                shift = new(Side);
                accumulated = interval;
                trails = f.TrailsOnly;
                channel = nextChannel;
            }
            else
            {
                accumulated = Math.Min(3 * interval, accumulated + elapsed);
                if (f.Readback && pending > 0) Poll(r);
                // Rebase history on full cells. Sub-cell camera jitter must never smear a trail.
                var p = Plane(Center, f.Vertical) + shift * cell;
                center = f.Vertical ? new(p, center.Z) : new(p.X, center.Y, p.Y);
            }
            if (!f.Readback && decoded != null) ReleaseReadback();
            int steps = (int)((accumulated + .000001f) / interval);
            if (steps == 0) { Queue(r); return; }
            accumulated = Math.Max(0, accumulated - steps * interval);
            region = new(center, size, FluidClamp(f.Thickness, .01f, 1024), f.Vertical);
            var min = Plane(center, f.Vertical) - new Vector2(.5f * size);
            var data = new FluidParameters
            {
                Grid = new(Side, cell, interval, 0),
                Origin = new(min.X, min.Y, shift.X, shift.Y),
                Dynamics = new(FluidClamp(f.VelocityDecay, 0, 30), FluidClamp(f.DensityDecay, 0, 30),
                    FluidClamp(f.Vorticity, 0, 8), FluidClamp(f.Lift, -50, 50)),
                Flow = new(Speed(Plane(f.Current, f.Vertical)), FluidClamp(f.Drive, 0, 30), FluidClamp(f.FoamDecay, 0, 30))
            };
            Gather(scene, steps * interval, ref data);
            bool ripple = RequestWaves && !trails && !f.Vertical;
            // A hidden field can supply the material coordinates of a clear sea.
            bool detail = (ripple && RequestFoam) || (!trails &&
                f.Display is (FluidDisplay.Dye or FluidDisplay.Water or FluidDisplay.Smoke or FluidDisplay.Fire));
            RequestWaves = RequestFoam = false;
            if (!ripple) waveReady = false;
            if (detail) coordinates ??= Create(r, Format.R16G16B16A16_Float);
            if (reset || !detail) { phase = 0; advectDetail = false; }
            var ctx = r._context;
            ctx.CSSetConstantBuffer(11, program.Parameters);
            ctx.CSSetSampler(2, r._clampSampler);
            try
            {
                var paths = data.Sources;
                for (int n = 0; n < steps; ++n)
                {
                    for (int j = 0; steps > 1 && j < Sources; ++j)
                    {
                        var s = paths[j].Segment;
                        var a = new Vector2(s.X, s.Y);
                        var delta = (new Vector2(s.Z, s.W) - a) / steps;
                        var start = a + n * delta;
                        data.Sources[j].Segment = new(start, start.X + delta.X, start.Y + delta.Y);
                    }
                    if (detail)
                    {
                        float nextPhase = phase + interval * (ripple && f.Display == FluidDisplay.Hidden ? 1.92f : 1.1f);
                        float a = advectDetail && nextPhase < 1 ? 1 : 0;
                        float b = advectDetail && (phase >= .5f || nextPhase < .5f) ? 1 : 0;
                        phase = nextPhase % 1;
                        data.KeepCoordinates = new(a, a, b, b);
                    }
                    ctx.UpdateSubresource(data, program.Parameters);
                    if (trails)
                    {
                        Dispatch(ctx, program.Tracks, state, null, work, 0);
                        (state, work) = (work, state);
                    }
                    else
                    {
                        pressureA ??= Create(r, Format.R16G16_Float);
                        pressureB ??= Create(r, Format.R16G16_Float);
                        Dispatch(ctx, program.Advect, state, null, work, 0);
                        Dispatch(ctx, program.Divergence, work, null, pressureA, 1);
                        if (ripple)
                        {
                            // Couple the pre-projection compression to a free surface.
                            // Borrow the unused Jacobi scratch grid for the next wave state.
                            waves ??= Create(r, Format.R16G16_Float);
                            ctx.CSSetShaderResource(0, waveReady ? waves.Read : null!);
                            Dispatch(ctx, program.Ripple, null, pressureA, pressureB, 1);
                            ctx.CSSetShaderResource(0, null!);
                            (waves, pressureB) = (pressureB, waves);
                            waveReady = true;
                        }
                        var a = pressureA;
                        var b = pressureB;
                        int iterations = Math.Clamp(f.PressureIterations, 2, 20);
                        for (int i = 0; i < iterations; ++i)
                        {
                            Dispatch(ctx, program.Relax, null, a, b, 1);
                            (a, b) = (b, a);
                        }
                        Dispatch(ctx, program.Project, work, a, state, 0);
                        if (detail)
                        {
                            ctx.CSSetShaderResource(2, advectDetail ? coordinates!.Read : state.Read);
                            Dispatch(ctx, program.Coordinates, state, null, work, 0);
                            ctx.CSSetShaderResource(2, null!);
                            (coordinates, work) = (work, coordinates!);
                            advectDetail = true;
                        }
                    }
                    data.Origin.Z = data.Origin.W = 0;
                    ++r.FluidSteps;
                }
                initialized = dirty = true;
                Queue(r);
            }
            finally
            {
                ctx.CSSetConstantBuffer(11, null!);
                ctx.CSSetSampler(2, null!);
                ctx.CSSetShader(null!);
            }
        }
    }

    void DrawFluids(RenderFrame frame, in FrameData constants)
    {
        if (_captureOnly || _fluidDomains.Count == 0 || _fluidPrograms == null) return;
        var p = _fluidPrograms;
        bool bound = false;
        foreach (var domain in _fluidDomains)
        {
            var f = domain.Field;
            if (f.Display == FluidDisplay.Hidden || !(f.Opacity > 0)) continue;
            if (!bound)
            {
                _context.IASetInputLayout(null);
                _context.IASetPrimitiveTopology(Vortice.Direct3D.PrimitiveTopology.TriangleList);
                _context.RSSetState(frame.Wireframe ? _wireframe : _doubleSided);
                _context.OMSetDepthStencilState(_transparentDepth);
                _context.OMSetBlendState(_alphaBlend);
                _context.VSSetShader(p.Vertex);
                _context.PSSetShader(p.Pixel);
                _context.VSSetConstantBuffer(11, p.Surface);
                _context.PSSetConstantBuffer(11, p.Surface);
                _context.VSSetSampler(10, _clampSampler);
                _context.PSSetSampler(10, _clampSampler);
                _context.PSSetSampler(11, _wrapSampler);
                bound = true;
            }
            int subdivisions = f.Display == FluidDisplay.Water && f.Displacement > 0 ? Math.Min(128, domain.Side) : 1;
            var surface = new FluidSurface
            {
                ViewProjection = constants.ViewProjection,
                CenterSize = new(domain.Center, domain.Size),
                Shape = new(domain.Side, subdivisions, f.Vertical ? 1 : 0, (int)f.Display),
                Color = new(f.Color, FluidClamp(f.Opacity, 0, 1)),
                Accent = new(f.Accent, FluidClamp(f.Displacement, 0, 2)),
                EyeTime = constants.CameraTime,
                Sun = constants.SunIntensity,
                FlowBlend = new(domain.Blend, 0, 0, 0)
            };
            _context.UpdateSubresource(surface, p.Surface);
            _context.VSSetShaderResource(48, domain.View);
            _context.PSSetShaderResource(48, domain.View);
            if ((int)f.Display <= 3) BindCloudNoise();
            _context.PSSetShaderResource(49, domain.Detail!);
            _context.Draw((uint)(6 * subdivisions * subdivisions), 0);
            ++DrawCalls;
        }
        if (!bound) return;
        _context.VSSetShaderResource(48, null!);
        _context.PSSetShaderResource(48, null!);
        _context.PSSetShaderResource(49, null!);
        if (!_cloudsEnabled) _context.PSSetShaderResource(74, null!);
        _context.VSSetSampler(10, null!);
        _context.PSSetSampler(10, null!);
        _context.PSSetSampler(11, null!);
        _context.VSSetConstantBuffer(11, null!);
        _context.PSSetConstantBuffer(11, null!);
        _context.OMSetBlendState(null!);
    }
}
