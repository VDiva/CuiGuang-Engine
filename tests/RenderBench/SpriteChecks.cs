using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class SpriteChecks
{
    public static void Run()
    {
        var folder = Directory.CreateTempSubdirectory("cg-atlas-");
        try
        {
            folder.CreateSubdirectory("Assets");
            // Two single-pixel frames. BGR24, padded to an 8-byte scanline.
            byte[] bitmap = new byte[62];
            bitmap[0] = 66; bitmap[1] = 77; bitmap[2] = 62; bitmap[10] = 54; bitmap[14] = 40;
            bitmap[18] = 2; bitmap[22] = 1; bitmap[26] = 1; bitmap[28] = 24;
            bitmap[56] = 255; bitmap[58] = 255;
            const string atlas = "Assets/atlas.bmp";
            File.WriteAllBytes(Path.Combine(folder.FullName, atlas), bitmap);

            using var gpu = new Renderer(forceSoftware: true);
            const int size = 128;
            var eye = new Vector3(0, 0, 6);
            var frame = new RenderFrame(size, size, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY),
                Matrix4x4.CreateOrthographic(4, 4, .1f, 20), eye, new(0,.8f,-.6f), 1, 0, false, false, false, null)
                { AssetRoot = folder.FullName };
            void Check(Scene current, bool green, string label, int offset = 0)
            {
                var image = gpu.Render(current, frame);
                int i = (size / 2 * size + size / 2 + offset) * 4;
                int r = image[i + 2], g = image[i + 1], b = image[i];
                if ((green ? g - Math.Max(r,b) : r - Math.Max(g,b)) < 45)
                    throw new InvalidOperationException($"{label} RGB({r},{g},{b})");
            }
            var scene = World.Create(true);
            var owner = new GameObject("sprite");
            var sprite = owner.Add(new SpriteRendererComponent { Texture = atlas, AtlasColumns = 2, FrameCount = 2 });
            scene.AddObject(owner);
            Check(scene, false, "First sprite frame");
            var snapshot = new RenderSnapshot();
            snapshot.Capture(scene);
            sprite.Update(owner, .1f);
            Check(scene, true, "Second sprite frame");
            Check(snapshot.Scene, false, "Snapshot holds old frame");
            var terrain = new GameObject("terrain") { Position = new(-.5f, -.5f, 0) };
            var map = terrain.Add(new TilemapComponent { Texture = atlas, AtlasColumns = 2, Tiles = "1|0", SortingOrder = 2 });
            scene.AddObject(terrain);
            Check(scene, false, "Tile overlay");
            Check(scene, false, "Tile atlas seam", 14);
            sprite.SortingOrder = 3;
            Check(scene, true, "Sprite overlay");
            sprite.Enabled = false;
            Check(scene, false, "Disabled sprite");
            map.SetTile(0, 0, -1, 1);
            Check(scene, true, "Tile removed");
            Console.WriteLine("PASS WARP sprite animation, immutable render snapshot, sorting, layered atlas and tile updates");
        }
        finally { folder.Delete(true); }
    }
}
