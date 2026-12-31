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
        doc.BeginTransform();
        drag.Apply(camera, 800, "move", 0, 125, 0, .5f);
        Verify(a.Position.X == .5f && b.Position.X == 2.5f && child.WorldPosition.X == .75f, "snapped group motion");
        drag.Apply(camera, 800, "move", 0, 200, 0, .5f);
        Verify(a.Position.X == 1 && b.Position.X == 3, "samples relative to press");
        drag.Reset();
        doc.EndTransform(drag.Changed);
        Verify(!doc.CanUndo && !doc.Dirty && a.Position.X == -1, "cancel transform");
        doc.BeginTransform();
        drag.Apply(camera, 800, "rotate", 2, 179, 0, 15);
        Verify(Vector3.Distance(a.Position, -Vector3.UnitY) < .001f &&
            Vector3.Distance(b.Position, Vector3.UnitY) < .001f, "rotate around selection");
        drag.Apply(camera,800,"scale",0,100,0,.1f);
        Verify(a.Position.X == -2 && b.Position.X == 2 && a.Scale == new Vector3(2,1,1), "scale around centre");
        doc.EndTransform(drag.Changed);
        var key = doc.ViewId(a);
        doc.History(false);
        Verify(!doc.CanUndo && !doc.Dirty && doc.Scene.Objects[2].Position.X == -1 &&
            doc.ViewId(doc.Scene.Objects[2]) == key, "single undo and visibility identity");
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
        Console.WriteLine("PASS mixed transform fields, shared component matching, atomic property editing and undo");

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
