using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;
using CuiGuang.Runtime;

internal static class SpriteChecks
{
    static void CheckAtlasPng()
    {
        // Call the narrow path directly so falling back to a general codec
        // cannot hide a broken decoder or an accepted corrupt input.
        var decode = typeof(Renderer).Assembly.GetType("CuiGuang.Rendering.AtlasPng",true)!
            .GetMethod("TryDecode")!.CreateDelegate<Func<byte[],string,TextureMap?>>();
        // 5x2 RGBA with two IDATs. First row 1..20, Up residuals 255..236
        // reconstruct an all-zero row. The fifth pixel exercises the SIMD tail.
        var encoded = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAUAAAACCAYAAACQahZdAAAABElEQVR4nAEqcgHWdwAAADFJREFUANX/AAECAwQFBgcICQoLDA0ODxAREhMUAv/+/fz7+vn49/b19PPy8fDv7u3s444UA7g8sUAAAAAASUVORK5CYII=");
        var pixels = decode(encoded,"test");
        byte[] expected = [3,2,1,4,7,6,5,8,11,10,9,12,15,14,13,16,19,18,17,20];
        if (pixels is not { Width:5, Height:2, Name:"test" } ||
            !pixels.Bgra.AsSpan(0,20).SequenceEqual(expected) || pixels.Bgra.AsSpan(20).ContainsAnyExcept((byte)0))
            throw new InvalidDataException("Atlas PNG channels or predictor");
        encoded[43] ^= 1;
        // Second image has valid chunk CRCs but is missing the zlib trailer.
        var truncated = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAUAAAACCAYAAACQahZdAAAABElEQVR4nAEqcgHWdwAAAC5JREFUANX/AAECAwQFBgcICQoLDA0ODxAREhMUAv/+/fz7+vn49/b19PPy8fDv7u3s4w9kRp4AAAAASUVORK5CYII=");
        if (decode(encoded,"bad CRC") != null || decode(truncated,"short data") != null)
            throw new InvalidDataException("Atlas PNG accepted damaged data");
        Console.WriteLine("PASS atlas PNG channels, alpha, split chunks, Up, CRC and truncation");
    }

    public static void Run()
    {
        CheckAtlasPng();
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
            const string alias = @"Assets\atlas.bmp";
            var sprite = owner.Add(new SpriteRendererComponent { Texture = alias, AtlasColumns = 2, FrameCount = 2 });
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
            sprite.Texture = atlas;
            File.WriteAllBytes(file, bitmap[..8]);
            Thread.Sleep(1050);
            Check(scene, false, "Partial file retained the last good frame");
            bool retained = gpu.GetAtlasStats() is [{ Error: not null, Bytes: 8 }];
            if (!retained) throw new InvalidOperationException("Missing failed hot-reload diagnostic.");
            var replacement = bitmap.ToArray();
            replacement[56] = 0;
            replacement[55] = 255;
            File.WriteAllBytes(file, replacement);
            sprite.Texture = alias;
            Thread.Sleep(1050);
            Check(scene, true, "Repaired sprite refreshed");
            if (gpu.GetResourceStats().TextureBytes != visibleTextureBytes)
                throw new InvalidOperationException("Replaced atlas retained GPU views.");
            File.Delete(file);
            sprite.Texture = atlas;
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
                    Texture = (i & 1) == 0 ? atlas : alias, AtlasColumns = 2,
                    Width = i % 2 == 0 ? .125f : .0625f, Height = .125f
                });
                grid.AddObject(cell);
            }
            var batched = gpu.Render(grid, frame).ToArray();
            if (gpu.GetAtlasStats() is not [{ Address: atlas, Bytes: 8, Visible: true }])
                throw new InvalidOperationException("Slash aliases retained separate atlases");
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
            if (gpu.GetAtlasStats().Any(a => a.Address == pixel && a.Visible))
                throw new InvalidOperationException("A view without lights requested the replacement normal");
            gpu.Render(hidden,frame with { ViewMode=SceneViewMode.WorldNormal });
            if (gpu.GetAtlasStats().Count(a => a.Visible) != 2)
                throw new InvalidOperationException("Normal preview lost the replacement normal map");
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
            CheckAliases(gpu,frame,bitmap);
            CheckAtlasBatches(gpu,frame,frames,pixel);
            using var hardware = new Renderer(forceSoftware:false);
            if (!hardware.IsSoftware) CheckAtlasBatches(hardware,frame,frames,pixel);
        }
        finally { folder.Delete(true); }
    }

    static void CheckAliases(Renderer gpu, RenderFrame frame, byte[] red)
    {
        var project = Directory.CreateTempSubdirectory("cg-alias-");
        var output = Directory.CreateTempSubdirectory("cg-mounted-");
        try
        {
            var path = Path.Combine(project.CreateSubdirectory("Assets/one").FullName,"tile.bmp");
            File.WriteAllBytes(path,red);
            string id = Guid.NewGuid().ToString("N");
            File.WriteAllText(path+".meta",System.Text.Json.JsonSerializer.Serialize(new { Guid=id }));
            var scene = World.Create(true);
            var top = new SpriteRendererComponent { Texture="tile.bmp", AtlasColumns=2, SortingOrder=1 };
            foreach (var item in new[]{top,new SpriteRendererComponent { Texture=@"Assets\one\tile.bmp", AtlasColumns=2 }})
            {
                var owner = new GameObject("tile");
                owner.Add(item);
                scene.AddObject(owner);
            }
            frame = frame with { AssetRoot=project.FullName };
            byte[] Shared()
            {
                var pixels = gpu.Render(scene,frame).ToArray();
                if (gpu.DrawCalls!=1 || gpu.GetAtlasStats().Where(s => s.Visible).ToArray() is not
                    [{ Address:"Assets/one/tile.bmp", Bytes:8, Error:null, Aliases: {} names }] ||
                    !names.Contains(top.Texture)) throw new InvalidOperationException("Atlas aliases did not share a cache entry");
                return pixels;
            }
            var original = Shared();
            // Same value, different string objects on subsequent frames. The
            // recent-address cache must follow eviction and project changes.
            long previousBudget = gpu.AtlasCacheBudgetBytes;
            gpu.AtlasCacheBudgetBytes = 0;
            gpu.Render(new Scene(),frame);
            if (gpu.GetAtlasStats().Length != 0) throw new InvalidOperationException("Idle alias was not evicted");
            top.Texture = new string(top.Texture.AsSpan());
            if (!original.AsSpan().SequenceEqual(Shared())) throw new InvalidOperationException("Alias after eviction");
            gpu.AtlasCacheBudgetBytes = previousBudget;
            top.Texture = "tile";
            if (!original.AsSpan().SequenceEqual(Shared())) throw new InvalidOperationException("Extensionless alias changed pixels");
            top.Texture = "Assets/one/tile";
            Shared();
            top.Texture = id;
            if (!original.AsSpan().SequenceEqual(Shared())) throw new InvalidOperationException("Asset ID changed pixels");
            top.Texture = "tile.bmp";
            var duplicate = Path.Combine(project.CreateSubdirectory("Assets/two").FullName,"tile.bmp");
            File.WriteAllBytes(duplicate,red);
            bool Ambiguous()
            {
                gpu.Render(scene,frame);
                return gpu.GetAtlasStats().Any(s => s.Visible && s.Address=="tile.bmp" && s.Error!=null);
            }
            if (!SpinWait.SpinUntil(Ambiguous,3000)) throw new InvalidOperationException("Ambiguous alias still bound");
            File.Delete(duplicate);
            if (!SpinWait.SpinUntil(() => !Ambiguous(),3000)) throw new InvalidOperationException("Alias did not recover");
            Shared();
            var green = red.ToArray();
            green[56]=0;
            green[55]=255;
            File.WriteAllBytes(path,green);
            Thread.Sleep(1050);
            var updated = Shared();
            if (original.AsSpan().SequenceEqual(updated)) throw new InvalidOperationException("Alias reload kept stale pixels");
            GameFiles.Build(scene,project.FullName,output.FullName,null);
            File.WriteAllBytes(Path.Combine(output.CreateSubdirectory("Assets/one").FullName,"tile.bmp"),red);
            frame = frame with { AssetRoot=output.FullName };
            if (!original.AsSpan().SequenceEqual(Shared())) throw new InvalidOperationException("Project switch");
            using (GameFiles.Mount(output.FullName) ?? throw new InvalidOperationException("Mount failed"))
                if (!updated.AsSpan().SequenceEqual(Shared())) throw new InvalidOperationException("Mount reused loose pixels");
            if (!original.AsSpan().SequenceEqual(Shared())) throw new InvalidOperationException("Unmount retained packed pixels");
            // A real Assets/tile.bmp and a nested namesake must stay ambiguous.
            File.WriteAllBytes(Path.Combine(project.FullName,"Assets","tile.bmp"),red);
            frame = frame with { AssetRoot=project.FullName };
            if (!Ambiguous()) throw new InvalidOperationException("Root file masked a short-name conflict");
            top.Texture = "one/tile.bmp";
            if (!updated.AsSpan().SequenceEqual(Shared()))
                throw new InvalidOperationException("Relative path did not select the nested file");
            top.Texture = "Assets/tile.bmp";
            if (!original.AsSpan().SequenceEqual(gpu.Render(scene,frame)))
                throw new InvalidOperationException("Explicit root address after short-name conflict");
            // Exercise the overflow cache with alternating equal-length aliases,
            // then switch them in place to their canonical addresses.
            var aliases = World.Create(true);
            var repeated = new List<SpriteRendererComponent>();
            for (int i=0; i<6; ++i)
                File.WriteAllBytes(Path.Combine(project.FullName,"Assets",$"icon{i}.bmp"),(i&1)==0 ? red : green);
            for (int i=0; i<24; ++i)
            {
                var tile = new GameObject("equal length") { Position=new((i%6-2.5f)*.54f,(i/6-1.5f)*.54f,0) };
                repeated.Add(tile.Add(new SpriteRendererComponent {
                    Texture=$"icon{i%6}.bmp", AtlasColumns=2, Width=.5f, Height=.5f }));
                aliases.AddObject(tile);
            }
            gpu.Render(aliases,frame);
            var hot = gpu.Render(aliases,frame).ToArray();
            if (gpu.GetAtlasStats().Count(a => a.Visible && a.Error==null && a.Aliases?.Length>0)!=6)
                throw new InvalidOperationException("Lost equal-length aliases");
            foreach (var item in repeated) item.Texture = "Assets/"+item.Texture;
            if (!hot.AsSpan().SequenceEqual(gpu.Render(aliases,frame)))
                throw new InvalidOperationException("Equal-length alias cache changed pixels");
            // More unique names than read slots. Repeated short names, bare
            // stems and explicit paths must converge on the first frame, even
            // across roots with the same addresses but different pixels.
            for (int i=0; i<6; ++i)
                File.WriteAllBytes(Path.Combine(output.FullName,"Assets",$"icon{i}.bmp"),(i&1)==0 ? green : red);
            var otherFrame = frame with { AssetRoot=output.FullName };
            var other = gpu.Render(aliases,otherFrame).ToArray();
            if (hot.AsSpan().SequenceEqual(other)) throw new InvalidOperationException("Identical project fixtures");
            for (int i=0; i<repeated.Count; ++i)
            {
                string name = $"icon{i%6}";
                repeated[i].Texture = (i/6) switch
                {
                    0 => name+".bmp", 1 => name, 2 => "Assets/"+name+".bmp", _ => name+".bmp"
                };
            }
            for (int i=0; i<4; ++i)
            {
                bool second = (i&1)!=0;
                var image = gpu.Render(aliases,second ? otherFrame : frame);
                var stats = gpu.GetAtlasStats();
                if (!image.AsSpan().SequenceEqual(second ? other : hot) || stats.Length!=6 ||
                    stats.Any(a => !a.Visible || a.Pending || a.Error!=null || a.Aliases?.Length!=2))
                    throw new InvalidOperationException("Cold alias queue lost or reused a project texture");
            }
            Console.WriteLine("PASS WARP first-frame atlas alias batches across alternating projects");
            Console.WriteLine("PASS WARP root ambiguity, nested relative path and six equal-length aliases");
            Console.WriteLine("PASS WARP short, extensionless and project atlas paths, asset ID, ambiguity, reload, mount and unmount");
        }
        finally
        {
            gpu.Render(new Scene(),frame with { AssetRoot=null });
            project.Delete(true);
            output.Delete(true);
        }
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
            sprites[i] = owner.Add(new SpriteRendererComponent { Texture=(i&1)==0 ? atlas.Replace('/','\\') : atlas,
                AtlasColumns=2, Frame=i%2,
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
        if (gpu.GetAtlasStats().Where(a => a.Visible).ToArray() is not
            [{ Address: var address, Width: 4, Height: 2, Bytes: 32, Pending: false }] || address != atlas)
            throw new InvalidOperationException("Slash aliases did not share a decoded atlas");
        sprites[1].Frame = 0;
        if (original.AsSpan().SequenceEqual(Compare("changed UV",1)))
            throw new InvalidOperationException("Changing one atlas frame had no effect");
        sprites[1].Frame = 1;
        sprites[0].Tint = new(1,.4f,.2f,.21f);
        sprites[1].Tint = new(.5f,1,.1f,1);
        sprites[2].Tint = new(1,.3f,.9f,0);
        scene.Objects[^1].Tint = new(.8f,.6f,1,.41f);
        if (original.AsSpan().SequenceEqual(Compare("per-instance sprite and owner RGBA",1)))
            throw new InvalidOperationException("Different sprite tints had no effect");
        sprites[2].Tint = new(.33f,.6f,.95f,.78f);
        var baseImage = Compare("changed alpha",1);
        sprites[1].Texture = other;
        Compare("different albedo",3);
        sprites[1].Texture = atlas;
        sprites[1].NormalTexture = other;
        bool UsingNormal() => gpu.GetAtlasStats().Any(a => a.Address == other && a.Visible);
        if (!baseImage.AsSpan().SequenceEqual(Compare("unused normal",1)) || UsingNormal())
            throw new InvalidOperationException("Unused sprite normal was read or changed the base image");
        var regular = frame;
        foreach (var preset in Enum.GetValues<RenderPipelinePreset>())
        {
            var pipeline = new RenderPipelineAsset(preset) { PostProcessing=false };
            frame = regular with { Pipeline=pipeline };
            Compare("no lights in "+preset,1);
            frame = frame with { ViewMode=SceneViewMode.WorldNormal };
            var mapped = Compare("normal preview in "+preset,3);
            sprites[1].NormalTexture = null;
            if (mapped.AsSpan().SequenceEqual(Compare("flat normal in "+preset,1)))
                throw new InvalidOperationException("World normal preview ignored the sprite normal map");
            sprites[1].NormalTexture = other;
        }
        frame = regular with { ViewMode=SceneViewMode.ProbeInfluence };
        Compare("probe preview without 2D lights",3);
        frame = regular;
        var light = new GameObject("light") { Position=new(-1,0,0) };
        var lamp = light.Add(new Light2DComponent { Ambient=.2f });
        scene.AddObject(light);
        var withLight = Compare("different normal under 2D light",1);
        var intensity = lamp.Intensity;
        lamp.Intensity = 0;
        var ambient = Compare("ambient-only light",1);
        if (UsingNormal() || ambient.AsSpan().SequenceEqual(baseImage))
            throw new InvalidOperationException("Zero-power lamp requested a normal or lost its ambient light");
        lamp.Intensity = intensity;
        light.Position = new(40,0,0);
        if (!ambient.AsSpan().SequenceEqual(Compare("lamp out of range",1)) || UsingNormal())
            throw new InvalidOperationException("Distant direct light requested the normal or lost ambient");
        frame = regular with { ViewMode=SceneViewMode.WorldNormal };
        Compare("normal preview outside light radius",3);
        if (!UsingNormal()) throw new InvalidOperationException("Distant light disabled normal preview");
        frame = regular;
        light.Position = new(.8f,0,0);
        lamp.Radius = .45f;
        Compare("lamp touching the side of a rotated sprite",1);
        if (!UsingNormal()) throw new InvalidOperationException("Intersecting light was excluded by sprite center");
        // Alternate near/far receivers in draw order. They share one map,
        // so crossing the radius must not create additional batches.
        foreach (var sprite in sprites) sprite.NormalTexture = other;
        sprites[0].SortingOrder = 3;
        light.Position = new(1.15f,0,0);
        lamp.Radius = .2f;
        Compare("shared normal across the light radius",1);
        if (!UsingNormal()) throw new InvalidOperationException("Dropped a map shared across the light radius");
        sprites[0].SortingOrder = 0;
        sprites[0].NormalTexture = sprites[2].NormalTexture = sprites[3].NormalTexture = null;
        lamp.Radius = 4;
        light.Position = new(-1,0,0);
        if (!withLight.AsSpan().SequenceEqual(Compare("direct light restored",1)))
            throw new InvalidOperationException("Restored light lost its normal");
        foreach (var sprite in sprites) sprite.Unlit = sprite != sprites[1];
        var sparse = Compare("one mapped receiver among unlit sprites",1);
        if (!UsingNormal()) throw new InvalidOperationException("Only lit sprite lost its normal");
        sprites[0].NormalTexture = atlas;
        if (!sparse.AsSpan().SequenceEqual(Compare("unused normal next to a receiver",1)))
            throw new InvalidOperationException("Unlit sprite affected its lit neighbor");
        sprites[0].NormalTexture = null;
        foreach (var sprite in sprites) sprite.Unlit = true;
        if (!baseImage.AsSpan().SequenceEqual(Compare("no lit sprite needs a normal",1)) || UsingNormal())
            throw new InvalidOperationException("Unlit sprites requested an unused normal or changed color");
        frame = regular with { ViewMode=SceneViewMode.WorldNormal };
        Compare("world normals of unlit sprites",3);
        if (!UsingNormal()) throw new InvalidOperationException("World normal preview skipped Unlit sprites");
        frame = regular;
        sprites[0].Unlit = false;
        Compare("the lit sprite has no normal map",1);
        if (UsingNormal()) throw new InvalidOperationException("Unlit neighbors requested a normal map");
        sprites[1].Unlit = false;
        Compare("flat receiver, mapped receiver and unlit neighbors",1);
        if (!UsingNormal()) throw new InvalidOperationException("Changed lighting did not restore the normal");
        sprites[1].SortingOrder = 8;
        Compare("unlit run follows a flat receiver after sorting",1);
        sprites[1].SortingOrder = 2;
        sprites[0].NormalTexture = Path.GetFileName(other);
        Compare("two aliases of the same normal before unlit sprites",1);
        sprites[0].NormalTexture = null;
        foreach (var sprite in sprites) sprite.Unlit = false;
        sprites[1].NormalTexture = null;
        if (withLight.AsSpan().SequenceEqual(Compare("remove normal under 2D light",1)))
            throw new InvalidOperationException("Active 2D light ignored the normal map");
        sprites[1].NormalTexture = other;
        frame = regular with { ViewMode=SceneViewMode.Unlit };
        Compare("unlit preview with a light",1);
        if (UsingNormal()) throw new InvalidOperationException("Unlit preview requested a sprite normal");
        frame = regular;
        foreach (var sprite in sprites) sprite.NormalTexture = atlas;
        var allLit = Compare("lit normal map",1);
        sprites[1].NormalTexture = atlas.Replace('/','\\');
        if (!allLit.AsSpan().SequenceEqual(Compare("normal path alias",1)))
            throw new InvalidOperationException("Normal path alias changed lighting");
        sprites[1].Unlit = sprites[3].Unlit = true;
        var lit = Compare("alternating lit and unlit",1);
        CheckUploads(gpu,1,4);
        if (allLit.AsSpan().SequenceEqual(lit)) throw new InvalidOperationException("Unlit had no visible effect");
        CheckMaskBatches(light, sprites, atlas, Compare);
        // The first draw supplies the batch's default. Force both signs of
        // the per-instance difference, including after a transparent reorder.
        foreach (var sprite in sprites) sprite.Unlit = !sprite.Unlit;
        var inverted = Compare("unlit first sprite",1);
        if (inverted.AsSpan().SequenceEqual(lit)) throw new InvalidOperationException("Lighting edit had no effect");
        sprites[0].SortingOrder = 7;
        Compare("lighting after reorder",1);
        sprites[0].SortingOrder = 0;
        foreach (var sprite in sprites) sprite.Unlit = !sprite.Unlit;
        sprites[1].NormalTexture = other;
        lamp.Enabled = false;
        var noLamp = Compare("disabled 2D light",1);
        CheckUploads(gpu,1,4);
        if (lit.AsSpan().SequenceEqual(noLamp)) throw new InvalidOperationException("2D light had no effect");
        lamp.Enabled = true;
        lamp.Radius = 0;
        Compare("zero-radius light",1);
        lamp.Radius = 4;
        light.Layer = 3;
        var originalFrame = frame;
        frame = frame with { CullingMask = ~(1 << 3) };
        Compare("filtered light",1);
        if (UsingNormal()) throw new InvalidOperationException("Filtered light kept sprite normal active");
        frame = originalFrame;
        sprites[1].Unlit = false;
        sprites[2].Unlit = true;
        Compare("visible light restores different normal",2);
        sprites[1].NormalTexture = atlas;
        Compare("two adjacent lighting runs",1);
        CheckUploads(gpu,1,4);
        // The secondary view sees a different light set. Its receiver
        // covers the center so the main pixels include the captured sprites.
        var screen = World.Primitive("立方体");
        screen.Add(new CaptureDisplayComponent());
        screen.Layer = 4;
        screen.Position = new(0,0,2);
        screen.Scale = new(2,2,1);
        var camera = new GameObject("sprite camera") { Position = new(0,0,6) };
        var capture = camera.Add(new SceneCaptureComponent { Width=64, Height=64,
            UpdateInterval=1, Orthographic=true, OrthoHeight=4, CullingMask=1 });
        scene.Objects.AddRange([screen,camera]);
        var dark = Compare("capture filters light",2);
        capture.CullingMask |= 1 << 3;
        if (dark.AsSpan().SequenceEqual(Compare("capture enables light",2)) || gpu.LastCaptureUpdates != 1)
            throw new InvalidOperationException("Capture did not respond to its own light filter");
        frame = frame with { CullingMask = ~(1 << 3) };
        Compare("capture only light",2);
        sprites[1].NormalTexture = other;
        var captureLit = Compare("capture alone needs the normal",2);
        if (!UsingNormal()) throw new InvalidOperationException("The secondary view lost the sprite normal");
        capture.CullingMask = 1;
        if (captureLit.AsSpan().SequenceEqual(Compare("both views filter the light",2)) || UsingNormal())
            throw new InvalidOperationException("Capture did not retire the inactive sprite normal");
        frame = originalFrame;
        Compare("only the main view needs the normal",3);
        if (!UsingNormal()) throw new InvalidOperationException("Main view lost the sprite normal");
        sprites[0].Unlit = true;
        var litOwner = scene.Objects.Single(o => o.Get<SpriteRendererComponent>() == sprites[1]);
        litOwner.Layer = 5;
        frame = originalFrame with { CullingMask = ~(1 << 5) };
        capture.CullingMask |= 1 << 3;
        var filtered = Compare("lit sprite filtered in both views",2);
        if (UsingNormal()) throw new InvalidOperationException("Filtered lit sprite enabled normal maps");
        capture.CullingMask |= 1 << 5;
        if (filtered.AsSpan().SequenceEqual(Compare("lit sprite in capture only",2)) || !UsingNormal())
            throw new InvalidOperationException("Capture did not restore its own lit sprite");
        litOwner.Layer = 0;
        frame = originalFrame;
        sprites[0].Unlit = false;
        sprites[1].NormalTexture = atlas;
        scene.Objects.RemoveRange(scene.Objects.Count-2,2);
        sprites[3].Unlit = false;
        Compare("unlit override",1);
        sprites[1].Unlit = true;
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
            node.Add(new SpriteRendererComponent { Texture=atlas, AtlasColumns=2, Frame=i%2, Unlit=(i&1)==0,
                SortingOrder=i, Tint=new(1,.1f+.8f*i/4096,.5f,.3f+.6f*(i%3)/2),
                Width=.054f, Height=.054f, FlipX=(i&2)!=0, FlipY=(i&4)!=0 });
            scene.Objects.Add(node);
        }
        var box = new GameObject("range");
        scene.Objects.Add(box);
        var pageLight = box.Add(new Light2DComponent { Radius=4, Ambient=.15f });
        var mask = box.Add(new SpriteMaskComponent { MinOrder=-5, MaxOrder=-1, Width=2.4f, Height=3 });
        Compare("4097 sprites across the instance limit",2);
        CheckUploads(gpu,1,4096);
        mask.MinOrder = mask.MaxOrder = 2048;
        Compare("skip singleton between two 2048 runs",3);
        CheckUploads(gpu,1,4096);
        mask.MinOrder = 2000;
        mask.MaxOrder = 3999;
        Compare("keep the final 97 together on a new page",3);
        CheckUploads(gpu,2,4097);
        scene.Objects[^2].Position = new(100,0,0);
        mask.MaxOrder = -1;
        mask.MinOrder = -5;
        Compare("4096 alternating lit sprites",1);
        CheckUploads(gpu,1,4096);
        foreach (var obj in scene.Objects)
            if (obj.Get<SpriteRendererComponent>() is { } receiver)
            {
                receiver.Unlit = false;
                receiver.NormalTexture = (receiver.SortingOrder & 1) == 0 ? null : other;
            }
        Compare("4096 lit sprites alternating flat and mapped normals",1);
        CheckUploads(gpu,1,4096);
        mask.MaxOrder = mask.MinOrder = 2048;
        Compare("flat singleton between mapped batches",3);
        CheckUploads(gpu,1,4095);
        // Only the first quad overlaps this lamp. The odd-sprite map remains
        // unused even for a singleton direct draw between two instanced runs.
        box.Position = new(-1.89f,-1.89f,0);
        pageLight.Radius = .018f;
        mask.MinOrder = mask.MaxOrder = 2049;
        mask.Invert = true;
        foreach (var obj in scene.Objects)
            if (obj.Get<SpriteRendererComponent>() is { } sprite) sprite.NormalTexture = atlas;
        var island = Compare("one mapped receiver and a masked singleton",3);
        // Discover a second map late. A subsequent lamp move must discard
        // earlier tentative receiver flags, including those before a mask.
        var last = scene.Objects[^3].Get<SpriteRendererComponent>()!;
        last.NormalTexture = other;
        if (!island.AsSpan().SequenceEqual(Compare("last map outside light",3)) || UsingNormal())
            throw new InvalidOperationException("Late second map read outside light");
        box.Position = new(1.89f,1.89f,0);
        Compare("only last map inside light",3);
        if (!UsingNormal()) throw new InvalidOperationException("Late second map ignored in light");
        box.Position = new(-1.89f,-1.89f,0);
        foreach (var obj in scene.Objects)
            if (obj.Get<SpriteRendererComponent>() is { } sprite && (sprite.SortingOrder & 1) != 0)
                sprite.NormalTexture = other;
        if (!island.AsSpan().SequenceEqual(Compare("alternating maps outside the light with singleton",3)) || UsingNormal())
            throw new InvalidOperationException("Unused normal affected a masked singleton");
        CheckUploads(gpu,1,4095);
        mask.Invert = false;
        mask.MinOrder = mask.MaxOrder = -1;
        var oneLamp = Compare("4096 alternating maps outside the light",1);
        CheckUploads(gpu,1,4096);
        var neighbor = new GameObject("second receiver") { Position=new(-1.83f,-1.89f,0) };
        var secondLamp = neighbor.Add(new Light2DComponent { Radius=.018f, Ambient=.15f });
        scene.AddObject(neighbor);
        Compare("two receivers need different maps",2);
        if (!UsingNormal()) throw new InvalidOperationException("Shared map leaked into a second receiver");
        secondLamp.Enabled = false;
        if (!oneLamp.AsSpan().SequenceEqual(Compare("only one active normal restored",1)) || UsingNormal())
            throw new InvalidOperationException("Disabled light kept a second normal active");
        scene.Objects.Remove(neighbor);
        box.Position = new(-1.83f,-1.89f,0);
        Compare("light moved onto adjacent map",1);
        if (!UsingNormal()) throw new InvalidOperationException("Moving a lamp failed to restore a receiver's map");
        box.Position = Vector3.Zero;
        pageLight.Radius = 4;
        Compare("4096 lit sprites alternating two active normal maps",4096);
        CheckUploads(gpu,0,0);
        foreach (var obj in scene.Objects)
            if (obj.Get<SpriteRendererComponent>() is { } receiver)
            {
                receiver.Unlit = (receiver.SortingOrder & 1) == 0;
                receiver.NormalTexture = null;
            }
        mask.MinOrder = 1024;
        mask.MaxOrder = 3071;
        box.Add(new SpriteMaskComponent { MinOrder=2048, MaxOrder=3583, Invert=true });
        Compare("five runs share a full page",5);
        CheckUploads(gpu,1,4096);
        pageLight.Enabled = false;
        var masked = Compare("masked sprites without a light",5);
        foreach (var obj in scene.Objects)
            if (obj.Get<SpriteRendererComponent>() is { } sprite && (sprite.SortingOrder&1) != 0)
                sprite.NormalTexture = other;
        if (!masked.AsSpan().SequenceEqual(Compare("unused normals across mask ranges",5)) || UsingNormal())
            throw new InvalidOperationException("Unused normal changed a masked sprite");
        CheckUploads(gpu,1,4096);
        foreach (var obj in scene.Objects)
            if (obj.Get<SpriteRendererComponent>() is { } visible) visible.Unlit = true;
        var hidden = scene.Objects[^2].Get<SpriteRendererComponent>()!;
        hidden.Unlit = false;
        hidden.NormalTexture = other;
        pageLight.Enabled = true;
        if (!masked.AsSpan().SequenceEqual(Compare("only lit sprite outside frustum",5)) || UsingNormal())
            throw new InvalidOperationException("Culled lit sprite affected the visible masked sprites");
        CheckUploads(gpu,1,4096);
        Console.WriteLine($"PASS {gpu.DeviceName} light radius, rotated edge, mixed flat and mapped runs and normal aliases");
        Console.WriteLine($"PASS {gpu.DeviceName} shared atlas aliases, Unlit normal culling and capture layers");
        Console.WriteLine($"PASS {gpu.DeviceName} sprite normals, preview modes, lights, captures and masked batches");
        Console.WriteLine($"PASS {gpu.DeviceName} lit and unlit sprites share one 4096-instance draw");
        Console.WriteLine($"PASS {gpu.DeviceName} per-view 2D lights, 5 sprite draws, uploads=1 bytes=589824");
        Console.WriteLine($"PASS {gpu.DeviceName} atlas frames, blend order, flips, normals, masks, billboards and 4097 boundary");
    }

    static void CheckUploads(Renderer gpu, int uploads, int poses)
    {
        var stats = gpu.RenderStats;
        if (gpu.InstancedObjects != poses || stats.InstanceUploads != uploads || stats.InstanceUploadBytes != poses*144)
            throw new InvalidOperationException($"Sprite pages on {gpu.DeviceName} expected {uploads}/{poses}, " +
                $"got {stats.InstanceUploads}/{gpu.InstancedObjects} and {stats.InstanceUploadBytes} bytes");
    }

    static void CheckMaskBatches(GameObject owner, SpriteRendererComponent[] sprites, string atlas,
        Func<string,int,byte[]> compare)
    {
        // Orders 0, 2, 4, 6 overlap on screen. The unbatched reference uses
        // the real order for each shader invocation, independent of CPU keys.
        var original = compare("no mask",1);
        var a = owner.Add(new SpriteMaskComponent { Width=2, Height=2, MinOrder=-5, MaxOrder=-1 });
        if (!original.AsSpan().SequenceEqual(compare("unrelated mask",1)))
            throw new InvalidOperationException("Unrelated mask changed pixels");
        a.MinOrder = 2;
        a.MaxOrder = 0;
        if (original.AsSpan().SequenceEqual(compare("reversed inclusive mask",2)))
            throw new InvalidOperationException("Mask had no effect");
        var b = owner.Add(new SpriteMaskComponent { Width=2.5f, Height=1.2f, Ellipse=true, Invert=true,
            Feather=.2f, Texture=atlas, MinOrder=4, MaxOrder=6 });
        compare("adjacent different mask identities",2);
        a.MaxOrder = 6;
        compare("outside, A, AB, AB",3);
        b.MinOrder = 2;
        b.MaxOrder = 4;
        compare("outside, AB, AB, A",3);
        a.MinOrder = 0;
        compare("A, AB, AB, A stay in order",3);
        b.Enabled = false;
        compare("all inside A",1);
        a.MinOrder = a.MaxOrder = 2;
        compare("only the second layer",3);

        // Match the shader's conversion to float above its exact integer range.
        for (int i=0; i<4; ++i) sprites[i].SortingOrder = (1 << 24) + i;
        a.MinOrder = a.MaxOrder = 1 << 24;
        compare("float order precision",2);
        for (int i=0; i<4; ++i) sprites[i].SortingOrder = i*2;

        // Only the four accepted mask boxes may split batches. Editing a box
        // into a degenerate shape makes room for the next eligible mask.
        a.MinOrder = int.MinValue;
        a.MaxOrder = int.MaxValue;
        SpriteMaskComponent Spare() => owner.Add(new SpriteMaskComponent { MinOrder=-7, MaxOrder=-2 });
        var c = Spare();
        var d = Spare();
        var e = Spare();
        var f = owner.Add(new SpriteMaskComponent { MinOrder=4, MaxOrder=4 });
        compare("fifth valid mask ignored",1);
        c.Width = 0;
        compare("degenerate mask skipped",3);
        a.Enabled = c.Enabled = d.Enabled = e.Enabled = f.Enabled = false;
        if (!original.AsSpan().SequenceEqual(compare("all masks disabled",1)))
            throw new InvalidOperationException("Retained stale sprite mask");
    }
}
