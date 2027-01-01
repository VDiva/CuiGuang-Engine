using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class VisualComponentsChecks
{
    static void Check(bool value, string label)
    {
        if (!value) throw new InvalidOperationException("Visual component check failed: " + label);
    }

    public static void Run()
    {
        var folder = Directory.CreateTempSubdirectory("cg-visuals-");
        try
        {
            folder.CreateSubdirectory("Assets");
            // Solid red paint and an off-centre tangent-space normal. One BGR24 pixel per file.
            void Bitmap(string name, byte r, byte g, byte b)
            {
                byte[] bmp = new byte[58];
                bmp[0]=66; bmp[1]=77; bmp[2]=58; bmp[10]=54; bmp[14]=40;
                bmp[18]=1; bmp[22]=1; bmp[26]=1; bmp[28]=24;
                bmp[54]=b; bmp[55]=g; bmp[56]=r;
                File.WriteAllBytes(Path.Combine(folder.FullName,"Assets",name),bmp);
            }
            Bitmap("red.bmp",255,0,0);
            Bitmap("normal.bmp",234,128,203);
            Bitmap("height.bmp",24,0,0);
            using var gpu = new Renderer(forceSoftware:true);
            const int size = 128;
            var eye = new Vector3(0,0,6);
            var frame = new RenderFrame(size,size,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
                Matrix4x4.CreateOrthographic(4,4,.1f,20),eye,Vector3.UnitZ,1,0,false,false,false,null)
                { AssetRoot=folder.FullName, Pipeline = new() { PostProcessing=false } };
            byte[] Render(Scene scene) => gpu.Render(scene,frame).ToArray();
            static Vector3 Pixel(byte[] image, int x=0, int y=0)
            {
                int i = ((size/2+y)*size+size/2+x)*4;
                return new(image[i+2],image[i+1],image[i]);
            }
            var scene = World.Create(true);
            scene.Objects[0].Add(new CameraComponent { ClearColor = new(0,0,0,1) });
            var wall = World.Primitive("立方体");
            wall.Scale = new(3,3,.3f);
            scene.AddObject(wall);
            var source = new GameObject("decal") { Rotation = new(90,0,0) };
            scene.AddObject(source);
            var decal = source.Add(new DecalProjectorComponent { Size = Vector3.One });
            foreach (var path in new[] { RenderPath.Forward, RenderPath.Deferred })
            {
                frame = frame with { Pipeline = new() { Path=path, PostProcessing=false } };
                decal.Enabled = false;
                var original = Render(scene);
                decal.Enabled = true;
                decal.ColorStrength = 1;
                decal.Texture = "Assets/red.bmp";
                var paint = Render(scene);
                Check(Pixel(paint).X > Pixel(paint).Y+50 && Pixel(paint,30)==Pixel(original,30),
                    $"{path} projected color and box clipping");
                decal.ColorStrength = 0;
                decal.Roughness = .15f;
                Check(Pixel(Render(scene)) != Pixel(original), $"{path} roughness-only projector");
                decal.Roughness = -1;
                decal.NormalTexture = "Assets/normal.bmp";
                Check(Pixel(Render(scene)) != Pixel(original), $"{path} normal-only projector");
                decal.NormalTexture = "";
                source.Rotation = Vector3.Zero;
                decal.ColorStrength = 1;
                Check(Pixel(Render(scene)) == Pixel(original), $"{path} reject grazing faces");
                source.Rotation = new(90,0,0);
                decal.Enabled=false;
                var layer=wall.Add(new LayeredMaterialComponent { ClearCoat=0,
                    DetailNormalMap="Assets/normal.bmp",DetailNormal=1 });
                Check(Pixel(Render(scene)) != Pixel(original), $"{path} separate detail normal without a main normal map");
                layer.DetailNormal=0;
                layer.HeightMap="Assets/height.bmp";
                layer.HeightScale=.09f;
                wall.MaterialSlots[0]=new MaterialSlot { Albedo = new TextureMap("contrast",2,1,[0,0,0,255,255,255,255,255]) };
                var oldView=frame;
                // The cube's front-face U axis is vertical. Move off-axis
                // vertically so the relief ray crosses the contrast texture.
                var oblique=new Vector3(2,2,6);
                frame=frame with {View=Matrix4x4.CreateLookAt(oblique,Vector3.Zero,Vector3.UnitY),CameraPosition=oblique};
                var relief=Render(scene);
                layer.HeightScale=0;
                Check(!relief.SequenceEqual(Render(scene)),$"{path} relief from separate height texture");
                frame=oldView;
                wall.MaterialSlots.Remove(0);
                wall.Components.Remove(layer);
            }
            source.Enabled = false;
            wall.Enabled = false;
            var flat = new GameObject("sprite");
            scene.AddObject(flat);
            var sprite = flat.Add(new SpriteRendererComponent { Width=3,Height=3 });
            var white = Pixel(Render(scene));
            var lamp = new GameObject("light") { Position = new(-1,0,0) };
            scene.AddObject(lamp);
            var light = lamp.Add(new Light2DComponent { Color = new(1,0,0), Ambient = .02f });
            var lit = Pixel(Render(scene));
            Check(lit.X > lit.Y + 60, "2D point light");
            sprite.NormalTexture = "Assets/normal.bmp";
            Check(Pixel(Render(scene)).X < lit.X-20, "2D normal texture");
            sprite.NormalTexture = null;
            var obstacle = new GameObject("shadow") { Position = new(-.5f,0,0), Rotation = new(0,0,18) };
            scene.AddObject(obstacle);
            var caster = obstacle.Add(new ShadowCaster2DComponent { Width=.25f,Height=.6f });
            Check(Pixel(Render(scene)).X < lit.X - 30, "2D oriented shadow caster");
            caster.Enabled = false;
            sprite.Unlit = true;
            Check(Pixel(Render(scene)) == white, "unlit sprite opt-out");
            light.Enabled = false;
            sprite.Unlit = false;
            var mask = flat.Add(new SpriteMaskComponent { Ellipse=true });
            var masked = Render(scene);
            Check(Pixel(masked)==white && Pixel(masked,13,13).X < 10, "elliptical sprite mask");
            mask.Invert = true;
            Check(Pixel(Render(scene)).X < 10, "inverted sprite mask");
            sprite.SortingOrder = 2;
            Check(Pixel(Render(scene))==white, "mask layer range");
            flat.Enabled = false;
            var visual = new GameObject("ribbons");
            scene.AddObject(visual);
            var billboard = visual.Add(new BillboardComponent { Tint=new(0,1,0,1) });
            Check(Pixel(Render(scene)).Y > 100, "billboard");
            billboard.Enabled = false;
            var line = visual.Add(new LineRendererComponent { Width=.2f, Tint=new(0,0,1,1) });
            Check(Pixel(Render(scene)).Z > 100, "line");
            line.Enabled = false;
            var trail = visual.Add(new TrailRendererComponent { Width=.3f, Lifetime=1 });
            visual.Position = -Vector3.UnitX;
            trail.Update(visual,.1f);
            visual.Position = Vector3.UnitX;
            trail.Update(visual,.1f);
            var snapshot = new RenderSnapshot();
            snapshot.Capture(scene);
            trail.Update(visual,2);
            Check(Pixel(Render(scene)).X < 10 && Pixel(Render(snapshot.Scene)).X > 100,
                "trail expiration and immutable history in render snapshot");
            trail.Enabled = false;
            visual.Position = Vector3.Zero;
            var grass = visual.Add(new FoliagePatchComponent { Count=96, BladeHeight=.7f, BladeWidth=.15f });
            visual.Add(new WindZoneComponent { Strength=.8f, Turbulence=.8f });
            var still = Render(scene);
            Check(gpu.VisibleTriangleCount == 3*grass.Count, "foliage blade geometry");
            frame = frame with { Time=.6f };
            Check(!still.SequenceEqual(Render(scene)), "wind animation");
            frame = frame with { Time=0 };
            Check(still.SequenceEqual(Render(scene)), "deterministic foliage");
            var file = Path.Combine(folder.FullName,"visuals.cgs");
            SceneFile.Save(scene,file);
            var loaded = SceneFile.Load(file);
            Check(loaded.Objects.SelectMany(o => o.Components).OfType<VisualComponent>().Count()==9,
                "scene serialization");
            Check(still.SequenceEqual(Render(loaded)), "visual round trip");
            visual.Enabled = false;
            var camera = scene.Objects[0];
            camera.Position = new(.003f,.003f,6);
            var pixels = camera.Add(new PixelPerfectCameraComponent { PixelsPerUnit=16,ReferenceWidth=64,ReferenceHeight=64 });
            var lens = new FlyCamera();
            lens.Match(camera,size,size);
            Check(lens.Orthographic && lens.OrthoHeight==4 && Vector3.Distance(lens.Position,eye)<1e-5f && camera.Position.X==.003f,
                "pixel perfect lens leaves authored transforms intact");
            pixels.SnapCamera = false;
            lens.Match(camera,192,192);
            Check(lens.Position==camera.Position && lens.OrthoHeight==4,"pixel camera integer zoom");
            var root = new GameObject("sprite group");
            scene.AddObject(root);
            var group = root.Add(new SortingGroup2DComponent { SortingOrder = 4 });
            void AddSprite(GameObject? parent, int order, Vector4 tint)
            {
                var node = new GameObject("layer");
                node.Add(new SpriteRendererComponent { SortingOrder=order,Tint=tint });
                scene.AddObject(node);
                if (parent != null) Check(scene.Reparent(node,parent,false),"attach grouped sprite");
            }
            AddSprite(root,-10,new(1,0,0,1));
            AddSprite(null,1,new(0,1,0,1));
            AddSprite(root,-5,new(0,0,1,1));
            Check(Pixel(Render(scene)).Z > 100,"2D group draws atomically above ungrouped sprites");
            group.SortingOrder = -5;
            Check(Pixel(Render(scene)).Y > 100,"2D group sorting changes with parent");
            SpriteSortingChecks.Run(gpu, frame);

            // Look straight down the terrain's local Y axis. A red height of 1
            // raises the surface in front of the blue billboard at 0.5.
            var landscape = World.Create(true);
            var land = new GameObject("heightfield") { Rotation=new(90,0,0) };
            var terrain = land.Add(new TerrainRendererComponent
            {
                Width=3, Depth=3, Height=1, ChunksX=2, ChunksZ=1, ChunkResolution=16, Texture="Assets/red.bmp"
            });
            landscape.AddObject(land);
            var marker = new GameObject("height reference") { Position=new(0,0,.5f) };
            marker.Add(new BillboardComponent { Tint=new(0,0,1,1) });
            landscape.AddObject(marker);
            Check(Pixel(Render(landscape)).Z > 100,"flat terrain behind marker");
            terrain.HeightMap = "Assets/red.bmp";
            var raised = Pixel(Render(landscape));
            Check(raised.X > raised.Z+50,"height texture raises terrain in front of marker");
            marker.Enabled = false;
            terrain.NormalTexture = "Assets/normal.bmp";
            Check(Pixel(Render(landscape)) != raised,"terrain normal map");
            int detailed = gpu.TriangleCount;
            Check(detailed==2*2*16*16,"full terrain resolution");
            land.Position = Vector3.UnitX;
            terrain.LodDistance = 5.03f;
            Render(landscape);
            int mixed = gpu.TriangleCount;
            terrain.LodDistance = 1;
            Render(landscape);
            Check(detailed > mixed && mixed > gpu.TriangleCount && gpu.TriangleCount > 0,"per-chunk terrain LOD");
            frame = frame with { Shadows=true };
            Render(landscape);
            Check(gpu.ShadowDrawCalls > 0,"terrain casts shadows");
            terrain.CastShadows = false;
            Render(landscape);
            Check(gpu.ShadowDrawCalls == 0,"terrain shadow switch");
            SceneFile.Save(landscape,file);
            Check(SceneFile.Load(file).Objects[2].Get<TerrainRendererComponent>() is
                { ChunksX:2, CastShadows:false, HeightMap:"Assets/red.bmp", NormalTexture:"Assets/normal.bmp" },
                "terrain round trip");
            Console.WriteLine("PASS WARP decals on both paths, 2D lights/shadows/normals/masks, billboard, line, trail, wind, grass, pixel camera, sorting groups and terrain");
        }
        finally { folder.Delete(true); }
    }
}
