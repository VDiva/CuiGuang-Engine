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

    private BatchKey SpriteKey(in DrawCommand draw)
    {
        var swell = draw.Data.Swell;
        // VSSpriteBatch reads the lighting mode from each instance.
        swell.Y = 0;
        if (_spriteMaskCount == 0) return KeyFor(draw, default, default, swell);

        // shadeSprite uses the order only to decide which masks to apply.
        // Compare that set for adjacent commands, leaving the actual order
        // intact in the first command sent to the shader. UV and RGBA are
        // both per-instance inputs to VSSpriteBatch.
        int masks = 0;
        for (int i = 0; i < _spriteMaskCount; ++i)
        {
            var range = _spriteMaskRanges[i];
            if (swell.X >= range.X && swell.X <= range.Y) masks |= 1 << i;
        }
        swell.X = masks;
        return KeyFor(draw, default, default, swell);
    }

    // Each length describes one draw in transparent order. Single draws use
    // the ordinary vertex shader and take no space in the instance buffer.
    // Never look past a non-sprite: it may overwrite the same dynamic buffer.
    private ushort[] _spriteRuns = [];
    private int PrepareSpritePage(ReadOnlySpan<DrawCommand> draws)
    {
        if (_spriteRuns.Length < Math.Min(draws.Length, BatchSize))
            _spriteRuns = new ushort[Math.Min(_transparent.Capacity, BatchSize)];
        int head = 0, runs = 0, used = 0;
        while (head < draws.Length && runs < BatchSize && used < BatchSize && IsAtlasSprite(draws[head]))
        {
            int count = 1;
            // Alternating illuminated normal maps make every sprite a singleton.
            // Compare the bound views first to avoid constructing two large
            // material keys for each pair. Never change transparent draw order.
            ref readonly var first = ref draws[head];
            if (head + 1 < draws.Length && first.Normal == draws[head+1].Normal &&
                first.Albedo == draws[head+1].Albedo)
            {
                var key = SpriteKey(first);
                while (count < BatchSize && head + count < draws.Length)
                {
                    ref readonly var next = ref draws[head + count];
                    if (!IsAtlasSprite(next) || SpriteKey(next) != key) break;
                    ++count;
                }
            }
            // Start the next page before this run rather than splitting a draw.
            if (count > 1)
            {
                if (used + count > BatchSize) break;
                used += count;
            }
            _spriteRuns[runs++] = (ushort)count;
            head += count;
        }
        if (used > 0) UploadConsecutiveInstances(draws, used, _spriteRuns.AsSpan(0, runs));
        return head;
    }

    private ID3D11VertexShader SpriteBatchShader() => _spriteBatchVS ??=
        Own(_device.CreateVertexShader(ShaderLibrary.Get("SpriteBatch","VSSpriteBatch",profile).Span));

    // Only the upper 3x3 contributes to transformed normals. Keep these
    // spare entries in sync with VSSpriteBatch, without growing Pose.
    private static void PackSpriteData(ref Matrix4x4 normal, Vector4 uv, float lightingMode)
    {
        normal.M14 = lightingMode;
        normal.M41 = uv.X;
        normal.M42 = uv.Y;
        normal.M43 = uv.Z;
        normal.M44 = uv.W;
    }
}
