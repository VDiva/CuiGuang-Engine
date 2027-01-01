using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckLevelEditing()
    {
        static void Verify(bool ok, string name)
        {
            if (!ok) throw new InvalidDataException("Level editor: " + name);
        }
        var camera = new FlyCamera { Position = new(0,0,10), Orthographic = true, OrthoHeight = 8 };
        var doc = new StudioDocument();
        doc.Open("",true);
        var scene = doc.Scene;
        var a = SceneObjectFactory.Create(scene, "cube");
        var b = SceneObjectFactory.Create(scene, "cube");
        a.Position = new(-1,0,0);
        b.Position = new(1,0,0);
        var projected = camera.View * camera.Projection(1);
        Verify(LevelSelection.Box(scene,projected,new(.3f,.4f,.7f,.6f)).SequenceEqual([a,b]), "box centres");
        Verify(LevelSelection.Box(scene,projected,new(.34f,.4f,.29f,.6f)).SequenceEqual([a]), "crossing box");
        Verify(LevelSelection.Box(scene,projected,new(.29f,.4f,.34f,.6f)).Length == 0, "centre box excludes edge");
        var child = SceneObjectFactory.Create(scene,"empty",a);
        child.Position = new(.25f,0,0);
        var objects = new[] {a,b,child};
        var drag = new LevelTransform(objects,a,Vector3.Zero,true,false);
        Verify(LevelSelection.Roots(objects).Length == 2, "skip selected descendants");
        doc.BeginTransform(objects);
        drag.Apply(camera, 800, "move", 0, 125, 0, .5f);
        Verify(a.Position.X == .5f && b.Position.X == 2.5f && child.WorldPosition.X == .75f, "snapped group motion");
        drag.Apply(camera, 800, "move", 0, 200, 0, .5f);
        Verify(a.Position.X == 1 && b.Position.X == 3, "samples relative to press");
        drag.Reset();
        Verify(doc.EndTransform(drag.Changed).Length == 0, "cancellation has no transform updates");
        Verify(!doc.CanUndo && !doc.Dirty && a.Position.X == -1, "cancel transform");
        doc.BeginTransform(objects);
        drag.Apply(camera, 800, "rotate", 2, 179, 0, 15);
        Verify(Vector3.Distance(a.Position, -Vector3.UnitY) < .001f &&
            Vector3.Distance(b.Position, Vector3.UnitY) < .001f, "rotate around selection");
        drag.Apply(camera,800,"scale",0,100,0,.1f);
        Verify(a.Position.X == -2 && b.Position.X == 2 && a.Scale == new Vector3(2,1,1), "scale around centre");
        Verify(doc.EndTransform(drag.Changed).SequenceEqual([2,3,4]), "drag updates retain target indices");
        var key = doc.ViewId(a);
        doc.History(false);
        Verify(!doc.CanUndo && !doc.Dirty && doc.Scene == scene && a.Position.X == -1 && b.Position.X == 1 &&
            child.Position.X == .25f && doc.ViewId(doc.Scene.Objects[2]) == key, "single undo and visibility identity");
        doc.History(true);
        Verify(a.Position.X == -2 && b.Position.X == 2 && b.Scale.X == 2 && child.Position.X == .25f,
            "redo group with selected child");
        doc.History(false);
        a = doc.Scene.Objects[2];
        b = doc.Scene.Objects[3];
        var own = new LevelTransform([a,b],a,a.WorldPosition,false,true);
        own.Apply(camera,800,"rotate",1,90,0,15);
        Verify(a.Position.X == -1 && b.Position.X == 1, "individual pivots");
        own.Reset();
        Console.WriteLine("PASS marquee centres, triangle crossing, grouped translate/rotate/scale, pivots, cancel and undo");

        var ids = new[] {2,3};
        var field = JsonSerializer.SerializeToElement(new { id=2, ids, field=1, enabled=false, values=new[] {0,4,0,0,0,0,1,1,1} });
        doc.Edit(field,true);
        Verify(a.Position == new Vector3(-1,4,0) && b.Position == new Vector3(1,4,0) && b.Enabled, "only named field");
        a.Add(new RotateComponent());
        b.Add(new RigidBodyComponent());
        b.Add(new RotateComponent());
        var change = JsonSerializer.SerializeToElement(new { id=2, ids, index=1, name="DegreesPerSecond", value="111" });
        doc.Change("property",change,camera);
        Verify(a.Get<RotateComponent>()!.DegreesPerSecond == 111 && b.Get<RotateComponent>()!.DegreesPerSecond == 111,
            "shared components in different slots");
        doc.History(false);
        Verify(doc.Scene.Objects[2].Get<RotateComponent>()!.DegreesPerSecond != 111 &&
            doc.Scene.Objects[3].Get<RotateComponent>()!.DegreesPerSecond != 111, "batch undo");
        change = JsonSerializer.SerializeToElement(new { id=2, ids=new[] {2,4}, index=1, name="DegreesPerSecond", value="222" });
        try { doc.Change("property",change,camera); throw new InvalidDataException("partial edit accepted"); }
        catch (InvalidOperationException) { }
        Verify(doc.CanRedo && doc.Scene.Objects[2].Get<RotateComponent>()!.DegreesPerSecond != 222, "atomic batch failure");
        doc.History(false);
        Verify(!doc.Dirty && doc.Scene.Objects[2].Position.Y == 0 && doc.Scene.Objects[3].Position.Y == 0 &&
            doc.ViewId(doc.Scene.Objects[2]) == key, "field undo after snapshot rollback");
        doc.History(true);
        doc.History(true);
        Verify(doc.Scene.Objects[2].Position.Y == 4 && doc.Scene.Objects[3].Get<RotateComponent>()!.DegreesPerSecond == 111,
            "redo through both history formats");
        Console.WriteLine("PASS mixed transform fields, shared component matching, atomic property editing and undo");

        doc.Open("", true);
        for (int i = 0; i < 1024; i++) doc.Scene.AddObject(new GameObject("same"));
        doc.Selected = 3;
        var original = doc.Object;
        original.Rotation = new(4, 390, 2);
        doc.BeginTransform();
        doc.EndTransform(false);
        long allocation = GC.GetAllocatedBytesForCurrentThread();
        doc.BeginTransform();
        Verify(GC.GetAllocatedBytesForCurrentThread() - allocation < 4096, "single drag must not clone the scene");
        original.Position = Vector3.One;
        doc.EndTransform(true);
        doc.Change("rename", JsonSerializer.SerializeToElement(new { id=2, name="moved" }), camera);
        doc.Change("delete", JsonSerializer.SerializeToElement(new { id=2 }), camera);
        doc.History(false);
        Verify(doc.Object.Name == "moved" && doc.Scene.Objects[3] != original, "undo deletion replaces object instances");
        doc.History(false);
        Verify(doc.Selected == 3 && doc.Scene.Objects[2].Name == "same" && doc.Object.Position == Vector3.One,
            "rename restores selection even with duplicate names");
        doc.History(false);
        Verify(!doc.Dirty && doc.Object.Position == Vector3.Zero, "undo drag through cloned snapshot");
        doc.History(true);
        doc.History(true);
        Verify(doc.Selected == 2 && doc.Object.Name == "moved" && doc.Scene.Objects[3].Position == Vector3.One,
            "redo drag and rename on correct targets");
        doc.History(true);
        Verify(doc.Scene.Objects.Count == 1025 && doc.Scene.Objects[2].Position == Vector3.One, "redo deletion");
        doc.History(false);
        doc.Selected = 3;
        void Sample(int x, bool first) => doc.Edit(JsonSerializer.SerializeToElement(new
            { id=3, values=new[] {x,2,3,4,5,6,7,8,9}, enabled=false }), first);
        Sample(12,true);
        Sample(34,false);
        Verify(!doc.CanRedo, "new inspector edit discards redo");
        doc.History(false);
        Verify(doc.Object.Position == Vector3.One && doc.Object.Rotation.Y == 390 && doc.Object.Enabled, "inspector undo");
        doc.History(true);
        Verify(doc.Object.Position.X == 34 && doc.Object.Scale.Z == 9 && !doc.Object.Enabled, "redo final inspector sample");
        Sample(35, true);
        doc.Edit(field, false);
        doc.History(false);
        Verify(doc.Scene.Objects[2].Position.Y == 0 && doc.Object.Position == new Vector3(35,2,3),
            "changing targets splits a continued sample");
        Sample(36, false);
        Verify(!doc.CanRedo && doc.Object.Position.X == 36, "interrupted sample branches after undo");
        doc.History(false);
        Verify(doc.Object.Position.X == 35, "continued sample after undo has its own history");
        Console.WriteLine("PASS compact transform and name history, scene replacement, selection, redo branch and continuous samples");

        foreach (var shape in new[] {"cube","sphere","cylinder","capsule","plane","light","spotLight","sun","camera"})
        {
            doc.Open("",true);
            var floor = World.Primitive("立方体");
            floor.Position = new(0,2,0);
            doc.Scene.AddObject(floor);
            var preview = new AssetPlacement(doc.Scene,null,new Scene(),shape);
            var top = new FlyCamera { Position = new(0,10,0), Pitch = -MathF.PI/2 };
            preview.Move(top,.5f,.5f,1,.5f,false);
            Verify(preview.Root!.Position.Y <= 1.01f && doc.Scene.Objects.Count == 3 && !doc.Dirty, "hidden ground excluded");
            doc.Place(preview,top);
            Verify(doc.Object.Position == preview.Root.Position && doc.Scene.Objects.Count == 4, "shape drop " + shape);
            doc.History(false);
            Verify(doc.Scene.Objects.Count == 3 && !doc.CanUndo, "shape undo");
        }
        Console.WriteLine("PASS temporary visibility excludes hidden surfaces and nine shape / light / camera drops");
    }
}
