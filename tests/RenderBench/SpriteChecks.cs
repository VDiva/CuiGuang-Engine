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

            // Two asymmetric 2x2 frames exercise both flip axes within an atlas.
            const string frames = "Assets/frames.bmp";
            byte[] detail = new byte[78];
            bitmap.AsSpan(0,54).CopyTo(detail);
            detail[2] = 78; detail[18] = 4; detail[22] = 2;
            for (int i=0; i<8; ++i)
            {
                detail[54+i*3] = (byte)(i*31);
                detail[55+i*3] = (byte)(255-i*19);
                detail[56+i*3] = (byte)(i*23);
            }
            File.WriteAllBytes(Path.Combine(folder.FullName, frames),detail);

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
            owner.Position = new(100, 0, 0);
            gpu.Render(scene, frame);
            var offscreenBytes = gpu.RenderStats.AtlasBytes;
            if (offscreenBytes != 0 || gpu.GetAtlasStats().Length != 0 || gpu.DrawCalls != 0)
                throw new InvalidOperationException("A culled sprite loaded its atlas.");
            owner.Position = Vector3.Zero;
            Check(scene, false, "First sprite frame");
            var visibleTextureBytes = gpu.GetResourceStats().TextureBytes;
            var visibleBytes = gpu.RenderStats.AtlasBytes;
            if (visibleBytes != 8 || gpu.GetAtlasStats() is not
                [{ Address: atlas, Width: 2, Height: 1, Bytes: 8, Visible: true, Pending: false, Error: null }])
                throw new InvalidOperationException("Unexpected decoded atlas size or diagnostics");
            owner.Position = new(100, 0, 0);
            gpu.Render(scene, frame);
            if (gpu.GetAtlasStats() is not [{ Visible: false, Bytes: 8 }])
                throw new InvalidOperationException("Culled atlas should be eligible for eviction.");
            owner.Position = Vector3.Zero;
            // Exercise the real modification-time poll and retries. No renderer
            // reset between writes: the first failed decode must keep the red frame.
            string file = Path.Combine(folder.FullName, atlas);
            File.WriteAllBytes(file, bitmap[..8]);
            Thread.Sleep(1050);
            Check(scene, false, "Partial file retained the last good frame");
            bool retained = gpu.GetAtlasStats() is [{ Error: not null, Bytes: 8 }];
            if (!retained) throw new InvalidOperationException("Missing failed hot-reload diagnostic.");
            var replacement = bitmap.ToArray();
            replacement[56] = 0;
            replacement[55] = 255;
            File.WriteAllBytes(file, replacement);
            Thread.Sleep(1050);
            Check(scene, true, "Repaired sprite refreshed");
            if (gpu.GetResourceStats().TextureBytes != visibleTextureBytes)
                throw new InvalidOperationException("Replaced atlas retained GPU views.");
            File.Delete(file);
            Thread.Sleep(1050);
            gpu.Render(scene, frame);
            long deletedBytes = gpu.RenderStats.AtlasBytes;
            if (deletedBytes != 0 || gpu.GetResourceStats().TextureBytes >= visibleTextureBytes ||
                gpu.GetAtlasStats() is not [{ Error: not null, Width: 0, Height: 0 }])
                throw new InvalidOperationException("Deleted atlas still bound.");
            File.WriteAllBytes(file, bitmap);
            Thread.Sleep(1050);
            Check(scene, false, "Recreated atlas loaded");
            Console.WriteLine($"atlas offscreenBytes={offscreenBytes} visibleBytes={visibleBytes} " +
                $"hotReloadRetained={(retained ? 1 : 0)} deletedBytes={deletedBytes}");
            gpu.AtlasCacheBudgetBytes = 0;
            gpu.Render(new Scene(), frame);
            if (gpu.RenderStats.AtlasBytes != 0) throw new InvalidOperationException("Unused atlas retained after trim");
            // Only the auxiliary view sees this sprite. Its atlas is part of
            // the active set even when the primary camera has a zero budget.
            owner.Position = new(100, 0, 0);
            var monitor = World.Primitive("立方体");
            monitor.Add(new CaptureDisplayComponent());
            var camera = new GameObject("monitor camera") { Position = new(100, 0, 6) };
            camera.Add(new SceneCaptureComponent { Width = 32, Height = 32, CullingMask = -1 });
            scene.Objects.AddRange([monitor, camera]);
            gpu.Render(scene, frame);
            if (gpu.LastCaptureUpdates != 1 || gpu.GetAtlasStats() is not [{ Visible: true, Bytes: 8 }])
                throw new InvalidOperationException("Secondary view lost its offscreen atlas.");
            scene.Objects.Remove(camera);
            scene.Objects.Remove(monitor);
            gpu.Render(scene, frame);
            if (gpu.RenderStats.AtlasBytes != 0) throw new InvalidOperationException("Retired capture pinned its atlas.");
            owner.Position = Vector3.Zero;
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
            // Every cell looks up a cached albedo and an empty normal address.
            // Neither path should construct a background decode closure.
            long warmBytes = long.MaxValue;
            for (int sample = 0; sample < 4; sample++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                var current = gpu.Render(grid, frame);
                warmBytes = Math.Min(warmBytes, GC.GetAllocatedBytesForCurrentThread() - before);
                if (!current.AsSpan().SequenceEqual(batched))
                    throw new InvalidOperationException("Cached sprite grid pixels changed");
            }
            Console.WriteLine($"spriteGrid objects=1024 minWarmAllocBytes={warmBytes}");
            if (warmBytes > 256) throw new InvalidOperationException($"Warm sprite grid allocated {warmBytes} bytes");
            env.Instancing = false;
            if (!gpu.Render(grid, frame).AsSpan().SequenceEqual(batched) || gpu.DrawCalls != 1024)
                throw new InvalidOperationException("Sprite instancing changed grid pixels or ignored the off switch");

            // The atlas for these culled rows has never been requested. The first
            // render may grow visibility arrays, but must not create 4096 proxies.
            var hidden = World.Create(true);
            for (int i = 0; i < 4096; i++)
            {
                var cell = new GameObject("hidden") { Position = new(100 + i, 0, 0) };
                cell.Add(new SpriteRendererComponent { Texture = pixel });
                hidden.Objects.Add(cell);
            }
            long startBytes = GC.GetAllocatedBytesForCurrentThread();
            gpu.Render(hidden, frame);
            long hiddenBytes = GC.GetAllocatedBytesForCurrentThread() - startBytes;
            if (hiddenBytes > 6 * 1024 * 1024 || gpu.TriangleCount != 8192 || gpu.DrawCalls != 0 ||
                gpu.GetAtlasStats().Any(a => a.Address == pixel))
                throw new InvalidOperationException($"Culled sprite preparation: {hiddenBytes} bytes, {gpu.DrawCalls} draws");
            Console.WriteLine($"spriteCulling objects=4096 coldAllocBytes={hiddenBytes} draws={gpu.DrawCalls}");
            var row = hidden.Objects[^1];
            row.MaterialSlots[0] = new() { Tint = new Vector4(0,0,1,1), AlphaMode = MaterialAlphaMode.Opaque };
            row.Position = Vector3.Zero;
            Check(hidden, true, "First visible row ignores owner mesh overrides");
            if (gpu.VisibleTriangleCount != 2 || gpu.DrawCalls != 1)
                throw new InvalidOperationException("A single visible sprite should draw two triangles");
            row.Position = new(100, 0, 0);
            row.Components[0] = new SpriteRendererComponent { Texture = atlas, AtlasColumns = 2, NormalTexture = pixel };
            gpu.Render(hidden, frame);
            if (gpu.GetAtlasStats().Any(a => a.Visible)) throw new InvalidOperationException("Hidden replacement loaded maps");
            row.Position = Vector3.Zero;
            Check(hidden, false, "Culled replacement has new albedo");
            if (gpu.GetAtlasStats().Count(a => a.Visible) != 2)
                throw new InvalidOperationException("Visible replacement lost its normal map");
            row.Components[0] = new SpriteRendererComponent { Tint = new(0,1,0,1), Width = .5f };
            Check(hidden, true, "Visible replacement clears both maps and uses component tint");
            if (gpu.GetAtlasStats().Any(a => a.Visible)) throw new InvalidOperationException("Replacement inherited old maps");
            row.Scale = Vector3.Zero;
            gpu.Render(hidden, frame);
            if (gpu.DrawCalls != 0 || gpu.TriangleCount != 8190)
                throw new InvalidOperationException("Singular sprite should not be submitted");

            // The reflected frustum sees above the main camera. A blended
            // sprite there must never be treated as an opaque owner mesh.
            var mirror = World.Create(true);
            var water = SceneObjectFactory.Create(mirror, "water");
            water.Scale = new(10,1,10);
            var mirrorEye = new Vector3(0, 2.6f, 6);
            var mirrorFrame = frame with { CameraPosition = mirrorEye,
                View = Matrix4x4.CreateLookAt(mirrorEye, Vector3.Zero, Vector3.UnitY),
                Projection = Matrix4x4.CreatePerspectiveFieldOfView(.95f,1,.05f,100) };
            var waterOnly = gpu.Render(mirror, mirrorFrame).ToArray();
            var high = new GameObject("above") { Position = new(0,4.5f,-3) };
            high.Add(new SpriteRendererComponent { Texture = pixel });
            mirror.AddObject(high);
            if (!gpu.Render(mirror, mirrorFrame).AsSpan().SequenceEqual(waterOnly) || gpu.GetAtlasStats().Any(a => a.Visible))
                throw new InvalidOperationException("A hidden sprite entered the water reflection");

            // The red sprites sandwich the green layer. UV batching must keep this order.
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
            if (gpu.DrawCalls != 1 || gpu.InstancedObjects != 3)
                throw new InvalidOperationException("Consecutive sprite frames should share one draw");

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
            CheckAtlasBatches(gpu,frame,frames,pixel);
            using var hardware = new Renderer(forceSoftware:false);
            if (!hardware.IsSoftware) CheckAtlasBatches(hardware,frame,frames,pixel);
        }
        finally { folder.Delete(true); }
    }

    static void CheckAtlasBatches(Renderer gpu, RenderFrame frame, string atlas, string other)
    {
        var scene = World.Create(true);
        var env = scene.Objects[1].Add(new EnvironmentComponent { Bloom=0, AmbientOcclusion=0, FogDensity=0 });
        frame = frame with { Pipeline = new() { PostProcessing=false } };
        var sprites = new SpriteRendererComponent[4];
        for (int i=0; i<4; ++i)
        {
            var owner = new GameObject("layer") { Position=new((i-1.5f)*.34f,0,0), Rotation=new(0,0,7*i) };
            sprites[i] = owner.Add(new SpriteRendererComponent { Texture=atlas, AtlasColumns=2, Frame=i%2,
                SortingOrder=i*2, Width=1.5f, FlipX=(i&1)!=0, FlipY=i>=2, Tint=new(1,1,1,.63f) });
            scene.AddObject(owner);
        }
        byte[] Compare(string label, int draws)
        {
            env.Instancing = false;
            var expected = gpu.Render(scene,frame).ToArray();
            env.Instancing = true;
            var actual = gpu.Render(scene,frame);
            if (gpu.DrawCalls != draws || !actual.AsSpan().SequenceEqual(expected))
                throw new InvalidOperationException($"{label} on {gpu.DeviceName}: draws {gpu.DrawCalls}/{draws}, " +
                    $"pixel mismatch at byte {actual.AsSpan().CommonPrefixLength(expected)}");
            return expected;
        }
        var original = Compare("overlapping frame UVs and flips",1);
        if (!gpu.GetAtlasStats().Any(a => a.Address == atlas && a.Visible && a.Width == 4 && a.Height == 2))
            throw new InvalidOperationException("Atlas for the instance check failed to load");
        sprites[1].Frame = 0;
        if (original.AsSpan().SequenceEqual(Compare("changed UV",1)))
            throw new InvalidOperationException("Changing one atlas frame had no effect");
        sprites[1].Frame = 1;
        sprites[1].Texture = other;
        Compare("different albedo",3);
        sprites[1].Texture = atlas;
        sprites[1].NormalTexture = other;
        Compare("different normal",3);
        foreach (var sprite in sprites) sprite.NormalTexture = atlas;
        var light = new GameObject("light") { Position=new(-1,0,0) };
        light.Add(new Light2DComponent { Ambient=.2f });
        scene.AddObject(light);
        Compare("lit normal map",1);
        var mask = light.Add(new SpriteMaskComponent { Width=2, Height=2, MinOrder=0, MaxOrder=2 });
        Compare("mask order",4);
        mask.Enabled = false;
        sprites[2].Unlit = true;
        Compare("unlit override",3);
        sprites[2].Unlit = false;
        for (int i=0; i<2; i++)
        {
            var node = new GameObject("billboard") { Position=new(i-.5f,0,0) };
            node.Add(new BillboardComponent { Texture=atlas, SortingOrder=3 });
            scene.AddObject(node);
        }
        Compare("sprite, billboard, sprite shader switches",3);
        scene = World.Create(true);
        env = scene.Objects[1].Add(new EnvironmentComponent { Bloom=0, AmbientOcclusion=0, FogDensity=0 });
        for (int i=0; i<4097; i++)
        {
            var node = new GameObject("page") { Position=new((i%64-31.5f)*.06f,((i/64)%64-31.5f)*.06f,0) };
            node.Add(new SpriteRendererComponent { Texture=atlas, AtlasColumns=2, Frame=i%2,
                Width=.054f, Height=.054f, FlipX=(i&2)!=0, FlipY=(i&4)!=0 });
            scene.Objects.Add(node);
        }
        Compare("4097 sprites across the instance limit",2);
        if (gpu.InstancedObjects != 4096 || gpu.RenderStats.InstanceUploadBytes != 4096*144)
            throw new InvalidOperationException("Unexpected sprite instance layout or split");
        Console.WriteLine($"PASS {gpu.DeviceName} atlas frames, blend order, flips, normals, masks, billboards and 4097 boundary");
    }
}
