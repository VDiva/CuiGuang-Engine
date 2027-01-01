using System.Numerics;
using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public int PartialShadowUpdates { get; private set; }
    private ID3D11RasterizerState? _shadowClip;

    private readonly record struct ShadowRegion(int Left, int Top, int Right, int Bottom)
    {
        public bool Valid => Left < Right && Top < Bottom;
        public bool Large(uint size) => (Right-Left)*(Bottom-Top) > size*size/3;
        public bool Intersects(ShadowRegion b) =>
            Left < b.Right && Right > b.Left && Top < b.Bottom && Bottom > b.Top;
        public ShadowRegion Union(ShadowRegion b) => !Valid ? b : !b.Valid ? this :
            new(Math.Min(Left,b.Left),Math.Min(Top,b.Top),Math.Max(Right,b.Right),Math.Max(Bottom,b.Bottom));
    }

    private sealed partial class ShadowCascade
    {
        private bool _trackRegion;
        private ShadowRegion _region;
        public ShadowRegion Region => _region;

        // Reuse only the orthographic sun projection. A rigid move can alter
        // both the old and the new footprint, including any revealed casters.
        private void TrackMove(in ShadowCaster old, in Matrix4x4 world)
        {
            if (old.Revision != 0 || old.Mesh.Revision != 0 || old.Mesh.Skin != null ||
                old.Geometry.PageVertices != null)
            {
                _trackRegion = false;
                return;
            }
            _region = _region.Union(Project(old.Mesh,old.World)).Union(Project(old.Mesh,world));
            if (_region.Large(Size)) _trackRegion = false;
        }

        public bool Intersects(in ShadowCaster caster) =>
            caster.Revision != 0 || caster.Mesh.Skin != null || caster.Geometry.PageVertices != null ||
            _region.Intersects(Project(caster.Mesh,caster.World));

        private ShadowRegion Project(GpuMesh mesh, in Matrix4x4 world)
        {
            var m = world * _previous;
            var c = Vector3.Transform(mesh.Center,m);
            var e = mesh.Extents;
            float x = e.X*Math.Abs(m.M11) + e.Y*Math.Abs(m.M21) + e.Z*Math.Abs(m.M31);
            float y = e.X*Math.Abs(m.M12) + e.Y*Math.Abs(m.M22) + e.Z*Math.Abs(m.M32);
            if (!float.IsFinite(c.X+c.Y+x+y)) return new(0,0,(int)Size,(int)Size);
            // Round outwards, with two guard texels for projection roundoff.
            float half = Size*.5f;
            int Min(float v) => (int)Math.Clamp(MathF.Floor(v*half)-2,0,Size);
            int Max(float v) => (int)Math.Clamp(MathF.Ceiling(v*half)+2,0,Size);
            return new(Min(1+c.X-x),Min(1-c.Y-y),Max(1+c.X+x),Max(1-c.Y+y));
        }
    }

    private void ClearShadowRegion(ShadowCascade cascade)
    {
        PartialShadowUpdates++;
        var r = cascade.Region;
        _shadowClip ??= Own(_device.CreateRasterizerState(_shadowRasterizer.Description with { ScissorEnable=true }));
        _markInterior ??= Own(_device.CreateDepthStencilState(
            new DepthStencilDescription(true,DepthWriteMask.All,ComparisonFunction.Always)));
        // D3D11 ClearDepthStencilView ignores scissoring. VSSky covers the
        // viewport at z=1. Reflector data is valid only where depth < 1.
        _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>(),cascade.Depth);
        _context.OMSetDepthStencilState(_markInterior);
        _context.RSSetViewport(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top);
        _context.RSSetState(_doubleSided);
        _context.IASetInputLayout(null);
        _context.VSSetShader(_skyVS);
        _context.PSSetShader(null);
        _context.Draw(3,0);
        _context.IASetInputLayout(_layout);
        _context.OMSetDepthStencilState(_normalDepth);
        _context.RSSetScissorRect(new Vortice.RawRect(r.Left,r.Top,r.Right,r.Bottom));
    }
}
