using System.Numerics;
using CuiGuang.Core;
using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    ID3D11VertexShader? _spriteBatchVS;

    // Billboards share the quad but use world-graphic shading (Swell.Z).
    // Tilemaps and rig meshes keep their own sampling and geometry paths.
    private static bool IsAtlasSprite(in DrawCommand draw) =>
        draw.Data.RenderFlags.Z == 1 && draw.Data.Swell.Z == 0 &&
        ReferenceEquals(draw.Mesh.Source, SpriteRendererComponent.UnitQuad) &&
        draw.Graph == null && draw.SecondaryUV == null && draw.Data.Motion == Vector4.Zero;

    private static BatchKey TransparentKey(in DrawCommand draw, bool sprite)
    {
        var key = KeyFor(draw);
        // Preserve every other boundary, including mask order and normal maps.
        return sprite ? key with { Uv = default } : key;
    }

    private ID3D11VertexShader SpriteBatchShader() => _spriteBatchVS ??=
        Own(_device.CreateVertexShader(ShaderLibrary.Get("SpriteBatch","VSSpriteBatch",profile).Span));

    // The vertex shader transforms normals as directions (w=0). Only this
    // shader reads the unused fourth row as two UV scales and two offsets.
    private static void PackSpriteUV(ref Matrix4x4 normal, Vector4 uv)
    {
        normal.M41 = uv.X;
        normal.M42 = uv.Y;
        normal.M43 = uv.Z;
        normal.M44 = uv.W;
    }
}
