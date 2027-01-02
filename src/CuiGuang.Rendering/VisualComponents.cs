using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core;
using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public const int MaxDecals = 8, MaxLights2D = 16, MaxCasters2D = 24, MaxMasks2D = 4;
    struct Projector { public Matrix4x4 ToBox; public Vector4 Tint, Surface, Axis; }
    struct SpriteLight { public Vector4 Position, Power; }
    struct SpriteBox { public Vector4 U, V, Shape; }
    [InlineArray(MaxDecals)] struct ProjectorArray { Projector first; }
    [InlineArray(MaxLights2D)] struct SpriteLightArray { SpriteLight first; }
    [InlineArray(MaxCasters2D)] struct BlockerArray { SpriteBox first; }
    [InlineArray(MaxMasks2D)] struct MaskArray { SpriteBox first; }
    struct VisualFrame
    {
        public Vector4 Count, Ambient;
        public ProjectorArray Decals;
        public SpriteLightArray Lights;
        public BlockerArray Blockers;
        public MaskArray Masks;
    }

    ID3D11Buffer? _visualBuffer;
    ID3D11SamplerState? _spriteSampler;
    bool _hasGroups;
    enum SpriteNormals { None, WhenLit, Always }
    SpriteNormals _spriteNormals;
    readonly Vector3[] _spriteLights = new Vector3[MaxLights2D];
    int _directLights;
    bool _mixSpriteNormals;
    int _spriteMaskCount;
    readonly Vector2[] _spriteMaskRanges = new Vector2[MaxMasks2D];
    readonly List<(GameObject Owner, VisualComponent Visual, int Index)> _visuals = [];
    readonly List<(GameObject Owner, DecalProjectorComponent Decal, int Order)> _decals = [];
    readonly List<(Vector3 Position, Vector3 Direction, WindZoneComponent Zone)> _winds = [];
    uint _visualViews;

    void BindVisualMap(int index, ID3D11ShaderResourceView resource)
    {
        _context.PSSetShaderResource(50u + (uint)index, resource);
        _visualViews |= 1u << index;
    }

    void UnbindVisualMaps()
    {
        while (_visualViews != 0)
        {
            _context.PSSetShaderResource(50u + (uint)BitOperations.TrailingZeroCount(_visualViews), null!);
            _visualViews &= _visualViews - 1;
        }
    }

    static bool Box2D(Matrix4x4 world, float width, float height, out SpriteBox box)
    {
        box = default;
        float det = world.M11*world.M22 - world.M12*world.M21;
        if (!(Math.Abs(det) > 1e-8f) || !(width > 0 && height > 0)) return false;
        box.U = new Vector4(world.M22,-world.M21, world.M42*world.M21-world.M41*world.M22,0)/(det*width);
        box.V = new Vector4(-world.M12,world.M11, world.M41*world.M12-world.M42*world.M11,0)/(det*height);
        return true;
    }

    void PrepareVisuals(Scene scene, RenderFrame frame, Matrix4x4 vp, uint passes)
    {
        // Release any residual maps after an aborted frame. Without a bound buffer
        // D3D11 reads zeros, preserving the usual fast path for legacy scenes.
        UnbindVisualMaps();
        _spriteMaskCount = 0;
        _hasGroups = false;
        // A view with no visual components can return early. Diagnostic modes
        // such as WorldNormal and ProbeInfluence still need the mapped normal.
        _spriteNormals = frame.ViewMode is SceneViewMode.Lit or SceneViewMode.Unlit
            ? SpriteNormals.None : SpriteNormals.Always;
        _directLights = 0;
        _mixSpriteNormals = false;
        _decals.Clear();
        _winds.Clear();
        if (_visuals.Count == 0 && !_pointSprites)
        {
            if (_visualBuffer != null) _context.PSSetConstantBuffer(6,null!);
            return;
        }
        VisualFrame data = default;
        var view = new Frustum(vp);
        bool hasFoliage=false;
        int lightCount = 0, blockerCount = 0, maskCount = 0;
        foreach (var (owner,visual,_) in _visuals)
        {
            var world = owner.World;
            switch (visual)
            {
                case SortingGroup2DComponent:
                    _hasGroups = true;
                    break;
                case FoliagePatchComponent:
                    hasFoliage=true;
                    break;
                case DecalProjectorComponent decal when decal.Tint.W > 0 &&
                    decal.Size.X > 0 && decal.Size.Y > 0 && decal.Size.Z > 0 &&
                    view.Intersects(default,decal.Size*.5f,world):
                    _decals.Add((owner, decal, _decals.Count));
                    break;
                case WindZoneComponent { AirOnly:false, Opening:>0 } wind:
                    var direction = Vector3.TransformNormal(Vector3.UnitX,world);
                    if (direction.LengthSquared() > 1e-10f)
                        _winds.Add((world.Translation, Vector3.Normalize(direction), wind));
                    break;
                case Light2DComponent light when lightCount < MaxLights2D && light.Radius > 0:
                    var power = FromSrgb(light.Color)*Math.Clamp(light.Intensity,0,1000);
                    // Even a dark lamp contributes ambient and occupies a slot.
                    if (power != Vector3.Zero) _spriteLights[_directLights++] = new(world.M41,world.M42,light.Radius);
                    data.Lights[lightCount++] = new()
                    {
                        Position = new(world.M41,world.M42,Math.Max(.001f,light.Height),light.Radius),
                        Power = new(power,light.CastShadows ? 1 : 0)
                    };
                    data.Ambient = Vector4.Max(data.Ambient,new(new Vector3(Math.Clamp(light.Ambient,0,10)),0));
                    break;
                case ShadowCaster2DComponent blocker when blockerCount < MaxCasters2D &&
                    Box2D(world,blocker.Width,blocker.Height,out var occluder):
                    occluder.Shape.X = Math.Clamp(blocker.Opacity,0,1);
                    data.Blockers[blockerCount++] = occluder;
                    break;
                case SpriteMaskComponent mask when maskCount < MaxMasks2D &&
                    Box2D(world,mask.Width,mask.Height,out var bounds):
                    var image = MapTexture(Atlas(frame.AssetRoot,mask.Texture));
                    if (image != null) BindVisualMap(16+maskCount,image);
                    bounds.U.W = Math.Min(mask.MinOrder,mask.MaxOrder);
                    bounds.V.W = Math.Max(mask.MinOrder,mask.MaxOrder);
                    // Use exactly the inclusive float bounds uploaded to shadeSprite.
                    _spriteMaskRanges[maskCount] = new(bounds.U.W,bounds.V.W);
                    bounds.Shape = new(mask.Ellipse ? 1 : 0, mask.Invert ? 1 : 0, Math.Clamp(mask.Feather,0,.5f), image != null ? 1 : 0);
                    data.Masks[maskCount++] = bounds;
                    break;
            }
        }
        _spriteMaskCount = maskCount;
        if (_directLights != 0 && frame.ViewMode == SceneViewMode.Lit) _spriteNormals = SpriteNormals.WhenLit;
        // High priority and later scene entries paint last. Clip excess projectors from the low end.
        _decals.Sort(static (a,b) => a.Decal.Priority == b.Decal.Priority ?
            a.Order.CompareTo(b.Order) : a.Decal.Priority.CompareTo(b.Decal.Priority));
        int count = 0;
        for (int i = Math.Max(0,_decals.Count-MaxDecals); i < _decals.Count; ++i)
        {
            var (owner,d,_) = _decals[i];
            if (!Matrix4x4.Invert(Matrix4x4.CreateScale(d.Size)*owner.World,out var box)) continue;
            var axis = Vector3.Normalize(new(box.M12,box.M22,box.M32));
            var texture = MapTexture(Atlas(frame.AssetRoot,d.Texture),srgb:true);
            if (!string.IsNullOrEmpty(d.Texture) && texture == null) continue;
            var normal = MapTexture(Atlas(frame.AssetRoot,d.NormalTexture));
            BindVisualMap(count,texture ?? _white);
            if (normal != null) BindVisualMap(8+count,normal);
            data.Decals[count++] = new()
            {
                ToBox = box,
                Tint = new(FromSrgb(new(d.Tint.X,d.Tint.Y,d.Tint.Z)),Math.Clamp(d.Tint.W,0,1)),
                Surface = new(Math.Clamp(d.ColorStrength,0,1), normal == null ? 0 : Math.Clamp(d.NormalStrength,0,4),
                    Math.Clamp(d.Roughness,-1,1), Math.Clamp(d.EdgeFade,0,.5f)),
                Axis = new(axis,MathF.Cos(Math.Clamp(d.MaxAngle,1,90)*GameObject.Rad))
            };
        }
        data.Count = new(count,lightCount,blockerCount,maskCount);
        if (_pointSprites)
        {
            _spriteSampler ??= Own(_device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipPoint,TextureAddressMode.Clamp)));
            _context.PSSetSampler(6,_spriteSampler);
            data.Ambient.W = 1;
        }
        _visualBuffer ??= Own(_device.CreateBuffer((uint)Unsafe.SizeOf<VisualFrame>(), BindFlags.ConstantBuffer));
        _context.UpdateSubresource(data,_visualBuffer);
        _context.PSSetConstantBuffer(6,_visualBuffer);
        // Resolve the active simulation once, even if the volume's owner is on
        // a layer excluded by this camera. A patch may have 16K blades.
        AirFlowComponent? air=null;
        if (hasFoliage && _airView!=null)
            foreach (var owner in scene.Objects)
                if (owner.ActiveInHierarchy && owner.Get<AirFlowComponent>() is { Enabled:true } flow)
                {
                    if (flow.HasVelocity) air=flow;
                    break;
                }
        foreach (var (owner,visual,index) in _visuals)
            if (visual is LineRendererComponent or TrailRendererComponent or BillboardComponent or FoliagePatchComponent or TerrainRendererComponent)
                QueueVisual(air,owner,visual,index,frame,passes);
    }
}
