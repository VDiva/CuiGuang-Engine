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
            const string pixel = "Assets/green.png";
            File.WriteAllBytes(Path.Combine(folder.FullName, pixel), Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAANSURBVBhXY2D4z/AfAAQBAf9eLuGlAAAAAElFTkSuQmCC"));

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
            if (gpu.RenderStats.AtlasBytes != 8) throw new InvalidOperationException("Unexpected decoded atlas size");
            gpu.AtlasCacheBudgetBytes = 0;
            gpu.Render(new Scene(), frame);
            if (gpu.RenderStats.AtlasBytes != 0) throw new InvalidOperationException("Unused atlas retained after trim");
            Check(scene, false, "Synchronous draw after atlas eviction");
            gpu.AtlasCacheBudgetBytes = 256L * 1024 * 1024;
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

            var grid = World.Create(true);
            var env = grid.Objects[1].Add(new EnvironmentComponent());
            for (int i = 0; i < 1024; ++i)
            {
                var cell = new GameObject("cell") { Position = new((i % 32 - 15.5f) / 8, (i / 32 - 15.5f) / 8, 0) };
                cell.Add(new SpriteRendererComponent
                {
                    Texture = atlas, AtlasColumns = 2,
                    Width = i % 2 == 0 ? .125f : .0625f, Height = .125f
                });
                grid.AddObject(cell);
            }
            var batched = gpu.Render(grid, frame).ToArray();
            if (gpu.DrawCalls != 1 || gpu.InstancedObjects != 1024 || gpu.VisibleTriangleCount != 2048)
                throw new InvalidOperationException($"Sprite grid: {gpu.DrawCalls} draws, {gpu.InstancedObjects} instances");
            env.Instancing = false;
            if (!gpu.Render(grid, frame).AsSpan().SequenceEqual(batched) || gpu.DrawCalls != 1024)
                throw new InvalidOperationException("Sprite instancing changed grid pixels or ignored the off switch");

            // Different UVs must break a batch. The two red sprites sandwich the green layer.
            var layers = World.Create(true);
            for (int i = 0; i < 3; ++i)
            {
                var layer = new GameObject("layer");
                layer.Add(new SpriteRendererComponent
                {
                    Texture = atlas, AtlasColumns = 2, Frame = i % 2, SortingOrder = i,
                    Width = i == 2 ? .5f : 2, Height = 1
                });
                layers.AddObject(layer);
            }
            Check(layers, false, "Foreground over different frame");
            Check(layers, true, "Narrow foreground edge", 20);
            if (gpu.DrawCalls != 3) throw new InvalidOperationException("Sprite sorting crossed a batch boundary");

            var foreground = layers.Objects[^1].Get<SpriteRendererComponent>()!;
            foreground.AtlasColumns = 1;
            foreground.Width = 3;
            Check(layers, false, "Resized left edge", -40);
            Check(layers, true, "Resized right edge", 40);
            foreground.FlipX = true;
            Check(layers, true, "Flipped left edge", -40);
            Check(layers, false, "Flipped right edge", 40);

            // More than sixteen coplanar slots exercise the sorter's unstable partition case.
            var rig = Rig2D.Blank();
            rig.Bones[0].Rotation = 0;
            rig.Bones.Add(new() { Name = "tip", Parent = "root" });
            for (int i = 0; i < 24; ++i)
                rig.Slots.Add(new() { Name = "back" + i, Bone = "root", Width = 200, Height = 200, Color = "#FF0000" });
            rig.Slots.Add(new() { Name = "front", Bone = "tip", Width = 60, Height = 60, Shape = "ellipse", Color = "#00FF00" });
            rig.Slots.Add(new() { Name = "badge", Bone = "root", X = -70, Shape = "image", Texture = pixel });
            rig.Clips[0].Loop = false;
            rig.Clips[0].Keys = [new() { Bone = "tip" }, new() { Bone = "tip", Time = 1, X = 100 }];
            string path = Path.Combine(folder.FullName, "Assets", "hero.cgrig2d");
            rig.Save(path);
            var flat = World.Create(true);
            var hero = new GameObject("hero");
            flat.AddObject(hero);
            var skeleton = Skeleton2DComponent.Attach(hero, new(Guid.NewGuid().ToString("N"),path,false,0,0));
            Check(flat, true, "Skeleton slot order");
            Check(flat, true, "Skeleton image attachment", -22);
            snapshot.Capture(flat);
            skeleton.Update(hero, .5f);
            Check(flat, false, "Skeleton moved off center");
            Check(flat, true, "Skeleton sampled child transform", 16);
            Check(snapshot.Scene, true, "Snapshot holds skeleton pose");
            if (World.Pick(flat, new(0,0,4), -Vector3.UnitZ) != hero)
                throw new InvalidOperationException("Skeleton picking");
            skeleton.Pause();
            skeleton.Update(hero, 1);
            if (skeleton.CurrentTime != .5f) throw new InvalidOperationException("Skeleton pause");
            skeleton.Play(restart:false);
            skeleton.Update(hero, 1);
            if (skeleton.CurrentTime != 1 || skeleton.Playing) throw new InvalidOperationException("Skeleton clamp");
            Check(flat, true, "Skeleton final pose", 32);
            if (Math.Abs(hero.Bounds().Center.X - .15f) > .001f) throw new InvalidOperationException("Skeleton focus bounds");
            // Coincident bind segments give both bones exactly half of each vertex.
            rig.Bones[1].Length = rig.Bones[0].Length;
            rig.Clips[0].Keys[1].X = 200;
            rig.Slots = [rig.Slots[0], new() { Name = "mesh", Bone = "root", Shape = "image",
                Texture = pixel, Width = 40, Height = 50 }];
            rig.AutoBind(rig.Slots[1], ["root", "tip"], 3, 2);
            rig.Save(path);
            skeleton = Skeleton2DComponent.Attach(hero, new(Guid.NewGuid().ToString("N"),path,false,0,0));
            skeleton.Play();
            Check(flat, true, "Skinned image bind pose");
            snapshot.Capture(flat);
            skeleton.Update(hero, .5f);
            Check(flat, false, "Skinned image vacated center");
            Check(flat, true, "Half-weighted translation", 16);
            Check(snapshot.Scene, true, "Snapshot holds skinned vertices");
            int streams = gpu.CachedAnimatedMeshCount;
            for (int i = 1; i <= 16; i++)
            {
                skeleton.Update(hero, 1f / 32);
                Check(flat, true, "Streamed skinned image", 16 + i);
            }
            if (streams == 0 || gpu.CachedAnimatedMeshCount != streams)
                throw new InvalidOperationException("Skinned slots must reuse a GPU vertex stream");
            if (Math.Abs(hero.Bounds().Center.X - .1f) > .001f ||
                World.Pick(flat, new(1.1f, 0, 4), -Vector3.UnitZ) != hero)
                throw new InvalidOperationException("Skinned bounds or picking");
            Console.WriteLine("PASS WARP weighted PNG, streamed deformation, snapshot, bounds and picking");
            Console.WriteLine("PASS WARP skeleton draw order, animation, snapshot, playback controls and picking");
            Console.WriteLine("PASS WARP sprite batch, scaled and flipped quads, frame order and unbatched pixel parity");
            Console.WriteLine("PASS WARP sprite animation, immutable render snapshot, sorting, layered atlas and tile updates");
        }
        finally { folder.Delete(true); }
    }
}
