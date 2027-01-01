using System.Numerics;
using System.Text.Json.Nodes;
using CuiGuang.Core;
using CuiGuang.Runtime;

internal static class NativeDocumentTests
{
    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static void Reject(Action read, string message)
    {
        try { read(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException(message);
    }

    static void CheckPackedLinks(string temp, ProjectDatabase db, Scene scene, GameObject fish)
    {
        PrefabAsset.Save(scene, fish, Path.Combine(db.Folder("Prefabs"), "游鱼.prefab"));
        new MaterialInstanceAsset { ParentId = fish.MaterialId }.Save(Path.Combine(db.Folder("Materials"), "实例.cgmi"));
        new TableAsset().Save(Path.Combine(db.AssetRoot, "数值.cgtable"));
        float[] positions = [0,0,0, 1,0,0, 0,1,0];
        File.WriteAllBytes(Path.Combine(db.AssetRoot, "one buffer.bin"),
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(positions.AsSpan()));
        File.WriteAllText(Path.Combine(db.Folder("Models"), "triangle.gltf"), """
            {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],"nodes":[{"mesh":0}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0}}]}],
             "buffers":[{"uri":"../one%20buffer.bin","byteLength":36}],"bufferViews":[{"buffer":0,"byteLength":36}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[1,1,0]}]}
            """);
        db.Refresh();
        string output = Directory.CreateDirectory(Path.Combine(temp, "加密导出")).FullName;
        GameFiles.Build(scene, db.Root, output, null);
        using var mount = GameFiles.Mount(output);
        using var game = new PlaySession(SceneFile.Load(Path.Combine(output, "Game.cgs")));
        game.Start(projectRoot:output);
        var linked = Resources.Load<Scene>("Scenes/港口")!.Objects.Single(o => o.AssetId == fish.AssetId);
        Require(linked.Meshes.Single().Indices.Length == 3 && linked.MaterialSlots[0].Albedo!.Bgra[2] == 5 &&
            Resources.Load<PrefabAsset>("Prefabs/游鱼")!.Root.Meshes.Single().Indices.Length == 3 &&
            Resources.Load<MaterialInstanceAsset>("Materials/实例")!.ParentId == fish.MaterialId &&
            Resources.Load<TableAsset>("数值") != null, "Packed GUID links, material, prefab and table");
        var triangle = ModelLoader.Load(Path.Combine(output,"Assets","Models","triangle.gltf"));
        Require(triangle.Meshes.Single().Vertices[1].Position == Vector3.UnitX &&
            !Directory.Exists(Path.Combine(output, "Assets")), "Packed glTF must read sibling buffer without extraction");
        Console.WriteLine("PASS  Packed scene / GUID links / prefab / material / table / glTF external buffer");
    }

    public static void Run(string temp)
    {
        var db = ProjectDatabase.Create(Path.Combine(temp,"资源测试"));
        var model = Path.Combine(db.Folder("Models"),"鱼.obj");
        var material = Path.Combine(db.Folder("Materials"),"色板.cgmat");
        var path = Path.Combine(db.Folder("Scenes"),"港口.cgs");
        File.WriteAllText(model,"v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3");
        var fish = ModelLoader.Load(model);
        fish.Name = "鱼";
        fish.MaterialSlots[0] = new() { Albedo = new("纹理",1,1,[2,3,5,255]) };
        MaterialAsset.Capture(fish).Save(material);
        db.Refresh();
        fish.AssetId = db.At(model)!.Id;
        fish.MaterialId = db.At(material)!.Id;
        fish.Tint = new(.5f,.9f,.6f,1);
        var scene = World.Create(true);
        scene.Objects.Add(fish);
        SceneFile.Save(scene,path);
        string text = File.ReadAllText(path);
        Require(text.Contains("CGS2") && text.Contains("鱼.obj") && text.Contains("ExternalMesh") &&
            text.Contains("ExternalSlots") && !text.Contains("verticesBase64"), "External geometry and texture slots");
        var future = JsonNode.Parse(text)!;
        future["version"] = 9000;
        Reject(() => SceneFile.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(future.ToJsonString()))), "Accepted future CGS version");

        var moved = db.Move(db.At(model)!,db.Folder("Models"),"游鱼.obj");
        File.WriteAllText(model,"v 0 0 0\nv 1 0 0\nv 0 1 0\nv 1 1 0\nf 1 2 3\nf 2 4 3");
        db.Refresh();
        var after = SceneFile.Load(path);
        var item = after.Objects.Single(o=>o.AssetId==moved.Id);
        Require(item.Meshes.Single().Indices.Length == 3 && item.Tint == fish.Tint &&
            item.MaterialSlots[0].Albedo!.Bgra[2] == 5,"GUID must win over reused path");
        CheckPackedLinks(temp, db, after, item);
        var standalone = Directory.CreateDirectory(Path.Combine(temp,"导出")).FullName;
        RuntimeAssets.ExportGameData(after, db.Root, standalone, null);
        File.Move(moved.Path, moved.Path + ".missing");
        Reject(() => SceneFile.Load(path),"Missing external model accepted");
        Require(SceneFile.Load(Path.Combine(standalone,Path.GetRelativePath(db.Root,path))).Objects.Last().Meshes.Single().Indices.Length==3 &&
            SceneFile.Load(Path.Combine(standalone,"Game.cgs")).Objects.Last().Meshes.Single().Indices.Length==3,
            "Exported scene and standalone CGS1 snapshot must survive without the project");
        File.Move(moved.Path + ".missing",moved.Path);
        item.MaterialSlots[0].Roughness=.21f;
        item.Meshes[0].Vertices[0]=item.Meshes[0].Vertices[0] with { Position = new(7,8,9) };
        SceneFile.Save(after,path);
        var edited = SceneFile.Load(path).Objects.Single(o=>o.AssetId==moved.Id);
        Require(edited.MaterialSlots[0].Roughness==.21f && edited.Meshes[0].Vertices[0].Position==new Vector3(7,8,9),
            "Modified geometry or slots lost on save");
        Console.WriteLine("PASS  CGS2 external model and material, GUID move, edits, version, export and missing asset");

        string innerPath = Path.Combine(db.Folder("Prefabs"),"叶片.prefab");
        string outerPath = Path.Combine(db.Folder("Prefabs"),"风车.prefab");
        var leaf = new GameObject("叶片");
        var wheel = new GameObject("风车");
        var pin = new GameObject("轴");
        pin.Components.AddRange([new RotateComponent(), new RotateComponent()]);
        scene.Objects.AddRange([leaf, pin, wheel]);
        scene.Reparent(pin, leaf, false);
        PrefabAsset.Save(scene,leaf,innerPath);
        db.Refresh();
        var inner = PrefabAsset.Load(db.At(innerPath)!);
        inner.Instantiate(scene,wheel);
        inner.Instantiate(scene,wheel);
        var decor = new GameObject("装饰");
        scene.AddObject(decor);
        scene.Reparent(decor, wheel, false);
        PrefabAsset.Save(scene,wheel,outerPath);
        db.Refresh();
        var outer = PrefabAsset.Load(db.At(outerPath)!);
        outer.Link(wheel);
        Require(wheel.Children[0].PrefabNodeId!=wheel.Children[1].PrefabNodeId && File.ReadAllText(outerPath).Contains("CGP1"),
            "New prefab link needs scoped IDs");

        var level = World.Create(true);
        var instance = outer.Instantiate(level);
        var blade = instance.Children[1];
        var axle = blade.Children[0];
        axle.Layer=9;
        ((RotateComponent)axle.Components[1]).DegreesPerSecond=57;
        var extra = new GameObject("局部装饰");
        level.AddObject(extra);
        level.Reparent(extra, blade, false);
        level.RemoveTree(instance.Children[2]);
        SceneFile.Save(level,path);
        var saved = SceneFile.Load(path);
        var root = saved.Objects.Single(o=>o.PrefabId==instance.PrefabId);
        Require(root.PrefabOverrides is { RemovedPaths.Count:1, AddedChildren.Count:1 } &&
            root.PrefabOverrides.Properties.Any(p=>p.ComponentIndex==1), "Missing saved overrides");
        outer.Root.Children[0].Children[0].Name = "新轴";
        outer.Root.Children[1].Children[0].Roughness = .48f;
        PrefabAsset.Save(outer.Tree,outer.Root,outerPath);
        SceneFile.Save(saved,path); // Old template defaults must not become local overrides.
        outer = PrefabAsset.Load(db.At(outerPath)!);
        var fresh = outer.RefreshInstance(saved,root);
        var left = fresh.Children[0].Children[0];
        var right = fresh.Children[1].Children[0];
        Require(fresh.Children.Count==2 && left.Name=="新轴" && left.Layer==0 && right.Layer==9 &&
            right.Roughness==.48f && ((RotateComponent)right.Components[0]).DegreesPerSecond==30 &&
            ((RotateComponent)right.Components[1]).DegreesPerSecond==57 &&
            fresh.Children[1].Children[1].Name=="局部装饰","Nested overrides leaked between instances or hid template edits");
        var reset = outer.RefreshInstance(saved,fresh,preserveOverrides:false);
        Require(reset.Children.Count==3 && reset.Children[1].Children.Count==1 && reset.Children[1].Children[0].Layer==0 &&
            reset.PrefabOverrides==null, "Explicit revert must drop instance changes");
        Console.WriteLine("PASS  CGP1 nested instances, component ordinal, added/removed children, refresh and revert");

        var componentPath = Path.Combine(db.Folder("Prefabs"),"部件.prefab");
        var original = new GameObject("部件");
        original.Components.AddRange([new RotateComponent{ DegreesPerSecond=10 },
            new RotateComponent{ DegreesPerSecond=20,Enabled=false },new ColliderComponent()]);
        scene.AddObject(original);
        PrefabAsset.Save(scene,original,componentPath);
        db.Refresh();
        var componentAsset = PrefabAsset.Load(db.At(componentPath)!);
        var target = World.Create(true);
        var first = componentAsset.Instantiate(target);
        first.Components.RemoveAt(2);
        first.Components.Add(new BobComponent {Height=7});
        ((RotateComponent)first.Components[1]).DegreesPerSecond = 57;
        first.Components[1].ScriptId = "component-link";
        SceneFile.Save(target,path);
        var restored = SceneFile.Load(path);
        var local = restored.Objects.Single(o=>o.PrefabId==first.PrefabId);
        Require(local.PrefabOverrides is {ComponentChanges.Count:2}, "Missing component additions/deletions");
        componentAsset.Root.Components.Reverse(0,2);
        ((RotateComponent)componentAsset.Root.Components[0]).DegreesPerSecond=27;
        PrefabAsset.Save(componentAsset.Tree,componentAsset.Root,componentPath);
        componentAsset = PrefabAsset.Load(db.At(componentPath)!);
        Require(componentAsset.PreviewOverrides(local.PrefabOverrides!).Single().Conflict, "Template conflict not marked");
        var updated = componentAsset.RefreshInstance(restored,local);
        Require(updated.Components is [RotateComponent { Enabled:false, DegreesPerSecond:57, ScriptId:"component-link" },
            RotateComponent { Enabled:true, DegreesPerSecond:10 }, BobComponent{ Height:7 }], "Component changes lost on refresh");
        componentAsset.CaptureInstances(restored);
        updated = componentAsset.RefreshInstance(restored,updated);
        Require(updated.Components.Count==3 && updated.Get<ColliderComponent>() == null &&
            updated.Get<BobComponent>()?.Height == 7, "Repeated refresh duplicated instance components");
        updated = componentAsset.RefreshInstance(restored,updated,false);
        Require(updated.Get<ColliderComponent>() != null && updated.Get<BobComponent>() == null &&
            ((RotateComponent)updated.Components[0]).DegreesPerSecond==27, "Reset kept a local component");
        Console.WriteLine("PASS  CGP1 component IDs, reorder, reference, conflict, local add/remove, refresh and revert");
    }
}
