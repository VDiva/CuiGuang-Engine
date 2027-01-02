using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using CuiGuang.Core;
using CuiGuang.Rendering;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static void CheckGeometry()
{
    var scene = World.Create(false);
    var camera = new FlyCamera { Position = new(0, 1, 6) };
    var cube = World.Primitive("立方体");
    var sphere = World.Primitive("球体");
    cube.Position = new Vector3(0, 1, 2);
    sphere.Position = new Vector3(0, 1, 3);
    sphere.Scale = new Vector3(.35f, 2, .9f);
    scene.Objects.AddRange([cube, sphere]);
    var forward = camera.Ray(.5f, .5f, 1.4f);
    Check(forward == -Vector3.UnitZ && cube.Meshes.Single().Indices.Length == 36, "Camera / cube");
    Check(World.Pick(scene, camera.Position, forward) == sphere, "Pick nearest mesh in world space");
    sphere.Enabled = false;
    Check(World.Pick(scene, camera.Position, forward) == cube, "Disabled objects cannot be picked");
    Check(World.Pick(scene, camera.Position, Vector3.UnitY) == null, "Empty ray");
    Check(World.Pick(scene, new Vector3(3, 2, 0), -Vector3.UnitY)?.Source == "平面", "Plane ray");
    scene.Clone().Objects.Last().Position = Vector3.Zero;
    Check(sphere.Position.Z == 3, "Cloned transforms independent");
    Console.WriteLine("PASS  Primitives / camera / picking / clone");
}

// Identical indexed geometry as a data-URI glTF and a binary GLB. No external assets.
static string MakeTriangle(string root, bool glb)
{
    var path = Path.Combine(root, glb ? "sample.glb" : "sample.gltf");
    var bin = new byte[68]; // positions (36), indices (6), padding (2), UVs (24)
    float[] positions = [-1, -1, 0, 1, -1, 0, 0, 1, 0];
    MemoryMarshal.AsBytes(positions.AsSpan()).CopyTo(bin);
    bin[38] = 1;
    bin[40] = 2;
    float[] uvs = [0, 0, 1, 0, .5f, 1];
    MemoryMarshal.AsBytes(uvs.AsSpan()).CopyTo(bin.AsSpan(44));
    string uri = glb ? "" : $",\"uri\":\"data:application/octet-stream;base64,{Convert.ToBase64String(bin)}\"";
    var json = """
    {
      "asset":{"version":"2.0"}, "scene":0, "scenes":[{"nodes":[0]}],
      "nodes":[{"mesh":0, "translation":[0,2,0]}],
      "images":[{"uri":"data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII="}],
      "textures":[{"source":0}],
      "materials":[{"pbrMetallicRoughness":{"metallicFactor":0.33,"roughnessFactor":0.48,"baseColorTexture":{"index":0}}}],
      "meshes":[{"primitives":[{"attributes":{"POSITION":0,"TEXCOORD_0":2},"indices":1,"material":0}]}],
      "buffers":[{"byteLength":68$URI}],
      "bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":6},{"buffer":0,"byteOffset":44,"byteLength":24}],
      "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[-1,-1,0],"max":[1,1,0]},
                   {"bufferView":1,"componentType":5123,"count":3,"type":"SCALAR"},
                   {"bufferView":2,"componentType":5126,"count":3,"type":"VEC2"}]
    }
    """.Replace("$URI", uri);
    if (!glb) File.WriteAllText(path, json);
    else
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json.PadRight((json.Length + 3) & ~3));
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(0x46546C67);
        writer.Write(2);
        writer.Write(28 + bytes.Length + bin.Length);
        writer.Write(bytes.Length);
        writer.Write(0x4E4F534A);
        writer.Write(bytes);
        writer.Write(bin.Length);
        writer.Write(0x004E4942);
        writer.Write(bin);
    }
    return path;
}

static void CheckFiles(string root)
{
    var path = Path.Combine(root, "双面.obj");
    File.WriteAllText(path, "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nf -4 -3 -2 -1\n");
    var model = ModelLoader.Load(path);
    var quad = model.Meshes.Single();
    Check(quad.Indices.Length == 6 && quad.Vertices.All(v => v.Normal == Vector3.UnitZ), "OBJ face and generated normals");
    File.Delete(path);
    foreach (var binary in new[] { false, true })
    {
        var data = ModelLoader.Load(MakeTriangle(root, binary), content =>
        {
            Check(content.Span[0] == 0x89 && content.Span[1] == (byte)'P', "Embedded PNG payload");
            return ([255, 255, 255, 255], 1, 1);
        }).Meshes.Single();
        Check(data.Vertices[0].Position == new Vector3(-1, 1, 0), "glTF node transform");
        Check(data.Indices.SequenceEqual([0, 1, 2]), "glTF indices");
        Check(data.Material.Metallic == .33f && data.Material.Roughness == .48f, "glTF material");
        Check(data.BaseColorBgra?.Length == 4 && data.TextureWidth == 1 &&
              data.Vertices[2].UV == new Vector2(.5f, 1), "glTF base color image and UVs");
    }
    Console.WriteLine("PASS  OBJ / glTF / GLB");
    var scene = World.Create(false);
    scene.Name = "淬光 · 场景";
    scene.SunIntensity = .7f;
    model.Position = new Vector3(3, 4, 5);
    model.Rotation = new Vector3(22, 34, 55);
    model.Scale = new Vector3(.3f, 1, 3);
    model.Tint = new Vector4(.1f, .2f, .3f, .4f);
    model.Metallic = .95f;
    model.Roughness = .17f;
    model.Meshes.Add(new Mesh(quad.Vertices, quad.Indices, new Material("铜", .2f, .8f))
    { TextureWidth = 1, TextureHeight = 1, BaseColorBgra = [30, 80, 150, 255] });
    scene.Objects.Add(model);
    var target = Path.Combine(root, "淬光.cgs");
    SceneFile.Save(scene, target);
    scene.Shadows = false;
    scene.Objects.Add(model.Clone());
    SceneFile.Save(scene, target);
    var loaded = SceneFile.Load(target);
    var copy = loaded.Objects.Last();
    Check(ReferenceEquals(loaded.Objects[^2].Meshes[0], copy.Meshes[0]), "Duplicate objects share mesh buffers");
    Check(loaded.Name == scene.Name && loaded.SunIntensity == scene.SunIntensity && !loaded.Shadows, "Scene round trip");
    Check(copy.Name == model.Name && copy.World == model.World && copy.Tint == model.Tint &&
          copy.Roughness == model.Roughness && copy.Metallic == model.Metallic, "Object round trip");
    Check(copy.Meshes.Count == 2 && copy.Meshes[0].Vertices.SequenceEqual(quad.Vertices)
          && copy.Meshes[0].Indices.SequenceEqual(quad.Indices), "Geometry round trip");
    Check(copy.Meshes[1].Material == model.Meshes[1].Material &&
          copy.Meshes[1].BaseColorBgra!.SequenceEqual(model.Meshes[1].BaseColorBgra!), "Material round trip");
    Console.WriteLine("PASS  Scene save / replace / load with embedded meshes and textures");
}

static void CheckDevice(bool forceWarp)
{
    using var renderer = new Renderer(forceWarp);
    if (forceWarp) Check(renderer.IsSoftware, "Explicit WARP");
    const int width = 321, height = 191; // Non-aligned width exercises padded staging rows.
    var scene = World.Create(false);
    var box = World.Primitive("立方体");
    box.Position = new(0, .5f, 0);
    var mesh = box.Meshes[0];
    box.Meshes[0] = new Mesh(mesh.Vertices, mesh.Indices, mesh.Material)
    { TextureWidth = 1, TextureHeight = 1, BaseColorBgra = [0, 0, 255, 255] };
    scene.Objects.Add(box);
    var eye = new Vector3(0, 1.6f, 4);
    var frame = new RenderFrame(width, height, Matrix4x4.CreateLookAt(eye, box.Position, Vector3.UnitY),
        Matrix4x4.CreatePerspectiveFieldOfView(.9f, (float)width / height, .05f, 180), eye,
        Vector3.Normalize(new Vector3(.75f, 1, .25f)), 1, 0, true, false, false, null);
    byte[] image = renderer.Render(scene, frame);
    Check(image.Length == width * height * 4 && renderer.TriangleCount == 14, "D3D11 dimensions / geometry");
    int mid = (width * height / 2) * 4;
    Check(image[mid + 2] > image[mid] + 60 && image[mid + 3] == 255, "BGRA texture sampling");
    var reference = image.ToArray();
    Check(ReferenceEquals(image, renderer.Render(scene, frame)) && image.SequenceEqual(reference), "Stable reused frame");
    Check(!renderer.Render(scene, frame with { Shadows = false }).SequenceEqual(reference), "Shadow pass");
    Check(!renderer.Render(scene, frame with { Wireframe = true }).SequenceEqual(reference), "Wireframe pass");
    Check(!renderer.Render(scene, frame with { Grid = true }).SequenceEqual(reference), "Grid overlay");
    // Compare the nonblocking presentation path to the synchronous pixel reference.
    int stride = width * 4 + 16;
    var destination = new byte[stride * height];
    var selectedFrame = frame with { Selected = box };
    var highlighted = renderer.Render(scene, selectedFrame).ToArray();
    var pivot = box.Position;
    Check(renderer.TrySubmit(scene, frame) && renderer.TrySubmit(scene, selectedFrame)
          && !renderer.TrySubmit(scene, frame), "Readback queue is bounded");
    box.Position += Vector3.One;
    Renderer.PresentedFrame result = default;
    Check(SpinWait.SpinUntil(() =>
    {
        if (!renderer.TryReadLatest(destination, stride, out var ready)) return false;
        result = ready;
        return !renderer.HasPendingFrame;
    }, 5000), "GPU readback timeout");
    Check(result.Frame == selectedFrame && result.Pivot == pivot && result.VisibleTriangles == 14,
        "Newest completed frame has the submitted pivot");
    for (int row = 0; row < height; row++)
        Check(destination.AsSpan(row * stride, width * 4).SequenceEqual(highlighted.AsSpan(row * width * 4, width * 4)),
            "Async pixels match reference with padded destination");
    box.Position = pivot;
    var small = frame with { Width = 188, Height = 128, Wireframe = true };
    var expectedSmall = renderer.Render(scene, small).ToArray();
    Check(renderer.TrySubmit(scene, frame) && renderer.TrySubmit(scene, small), "Resize during readback");
    Check(SpinWait.SpinUntil(() => renderer.TryReadLatest(destination, 188 * 4, out result), 5000)
          && result.Frame == small && !renderer.HasPendingFrame
          && destination.AsSpan(0, expectedSmall.Length).SequenceEqual(expectedSmall), "Discard resized frame");
    renderer.TrySubmit(scene, frame);
    Check(renderer.Render(scene, frame).SequenceEqual(reference) && !renderer.HasPendingFrame,
        "Blocking thumbnails cancel pending editor readback");
    // A bad caller-owned target must not cancel a pending frame, even on resize.
    Check(renderer.TrySubmit(scene, small), "Queue before direct capture");
    int exact = (height - 1) * stride + width * 4;
    foreach (var (length, pitch) in new[] { (exact - 1, stride), (exact, width * 4 - 1), (exact, int.MaxValue) })
    {
        try
        {
            renderer.RenderInto(scene, frame, destination.AsSpan(0, length), pitch);
            throw new Exception("Invalid direct capture destination accepted");
        }
        catch (ArgumentException e) when (e.ParamName == "destination") { }
        Check(renderer.HasPendingFrame, "Invalid capture changed the queue");
    }
    Array.Fill(destination, (byte)0x53);
    renderer.RenderInto(scene, frame, destination.AsSpan(0, exact), stride);
    Check(!renderer.HasPendingFrame, "Direct capture retained old frame");
    for (int row = 0; row < height; row++)
        Check(destination.AsSpan(row * stride, width * 4).SequenceEqual(reference.AsSpan(row * width * 4, width * 4))
            && !destination.AsSpan(row * stride + width * 4, stride - width * 4).ContainsAnyExcept((byte)0x53),
            "Direct BGRA capture preserves row padding");
    renderer.RenderInto(scene, selectedFrame, destination, width * 4);
    Check(destination.AsSpan(0, highlighted.Length).SequenceEqual(highlighted), "Packed direct capture");
    Vector3 offset = new(100, 0, -120);
    foreach (var obj in scene.Objects) obj.Position += offset;
    frame = frame with
    {
        CameraPosition = eye + offset,
        View = Matrix4x4.CreateLookAt(eye + offset, box.Position, Vector3.UnitY)
    };
    var shifted = renderer.Render(scene, frame).ToArray();
    Check(!renderer.Render(scene, frame with { Shadows = false }).SequenceEqual(shifted), "Sun shadows follow the camera");
    box.Enabled = false;
    Check(renderer.Render(scene, frame with { Width = 188, Height = 128 }).Length == 188 * 128 * 4
          && renderer.TriangleCount == 2, "Resize and release unused meshes");
    Console.WriteLine($"PASS  {renderer.DeviceName} ({renderer.Samples}x) / depth / texture / shadows / grid / wireframe / resize / async readback");
}

if (args.Contains("--require-rust") && !NativeEngine.Enabled)
    throw new InvalidOperationException("Rust library missing, incompatible or disabled.");
Console.WriteLine($"Engine backend: {NativeEngine.Backend}");
CheckGeometry();
ClusterTreeTests.Run();
var temporary = Directory.CreateTempSubdirectory("CuiGuangTests-");
try
{
    CheckFiles(temporary.FullName);
    Rig2DTests.Run(temporary.FullName);
    RigSkinTests.Run(temporary.FullName);
    RigIkTests.Run(temporary.FullName);
    PortraitRigTests.Run(temporary.FullName);
    PortraitPartsTests.Run(temporary.FullName);
    ProductionTests.Run(temporary.FullName);
    ComponentTests.Run(temporary.FullName);
    HierarchyTests.Run();
    ProjectTests.Run();
    NativeDocumentTests.Run(temporary.FullName);
    AdventureTests.Run(temporary.FullName, MakeTriangle);
    AnimationTests.Run();
    PhysicsTests.Run();
    CrowdTests.Run();
    ResolutionTests.Run();
    TwoDPhysicsTests.Run();
    ParticleTests.Run();
    Console.WriteLine("PASS  Project database / animations / fixed-step physics / navigation");
}
finally { temporary.Delete(recursive: true); }
if (OperatingSystem.IsWindows())
{
    CheckDevice(forceWarp: false);
    CheckDevice(forceWarp: true);
    FrustumTests.Run();
    GraphicsTests.Run();
}
else Console.WriteLine("SKIP  D3D11 requires Windows");
