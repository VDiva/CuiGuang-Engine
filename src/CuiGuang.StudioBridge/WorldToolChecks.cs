using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckWorldTools()
    {
        static void Verify(bool ok, string message)
        {
            if (!ok) throw new InvalidDataException("World tools: " + message);
        }
        var doc = new StudioDocument();
        doc.Open("",true);
        var b = new WorldBrush(doc);
        void Draw(BrushOptions options, Vector2 start, Vector2 end)
        {
            b.Pointer("begin",start,options);
            b.Pointer("drag",(start+end)/2,options);
            Verify(b.Pointer("end",end,options), "commit " + options.Tool);
            b.Rebind();
        }
        b.Activate("terrain");
        var camera = new FlyCamera { Position=new(0,10,0), Orthographic=true, OrthoHeight=20 };
        camera.Look(0,-MathF.PI/2);
        var hit = b.Pick(camera,.562f,.5f,1,.5f);
        Verify(hit.HasValue && Vector2.Distance(hit.Value,Vector2.UnitX)<.001f, "orthographic snapped ray");
        Verify(b.Pick(camera,-.1f,.5f,1,0)==null,"outside viewport");
        b.Pointer("begin",Vector2.Zero,new("raise"));
        Verify(b.View(doc.Scene).Objects.Count>doc.Scene.Objects.Count && b.Plan.Height(default)==0 &&
            b.Preview.Height(default)>0 && !doc.Dirty && !doc.CanUndo,"detached terrain preview");
        b.Cancel(false);
        Verify(b.Id==-1 && b.Preview.Height(default)==0 && !doc.CanUndo,"cancel first stroke");
        Draw(new("raise"),Vector2.Zero,new(5,0));
        var root = b.Root!;
        Verify(b.Plan.Height(new(2,0))>0 && b.Id==doc.Selected && doc.Dirty,"interpolated sculpt");
        doc.History(false);
        b.Rebind();
        Verify(!doc.CanUndo && !doc.Dirty && b.Id==-1,"single undo for stroke and root");
        doc.History(true);
        b.Rebind();
        Verify(b.Root==root && b.Plan.Height(new(2,0))>0,"redo root");
        Draw(new("stone"),Vector2.Zero,Vector2.Zero);
        Verify(b.Plan.Layers[WorldPlan.N*WorldPlan.N/2].Z>0,"material layer paint");
        var reverse = BrushOptions.Read(JsonSerializer.SerializeToElement(new {tool="raise",shift=true}),"terrain");
        Verify(reverse.Tool=="lower","shift reverses sculpt");
        b.Activate("foliage");
        var plant = new BrushOptions("grass",Density:12);
        b.Pointer("begin",default(Vector2),plant);
        int n = b.Preview.Plants.Count;
        Verify(n>0 && b.Plan.Plants.Count==0 && b.View(doc.Scene).Objects.Any(o=>o.Name=="植被预览"),"plant preview");
        Verify(b.Pointer("end",default(Vector2),plant),"commit plants");
        b.Rebind();
        Draw(new("erase",Radius:3),default,default);
        Verify(b.Plan.Plants.Count==0,"erase plants");
        doc.History(false);
        b.Rebind();
        Verify(b.Plan.Plants.Count==n,"undo eraser");
        Console.WriteLine("PASS world tools: snapped terrain ray, detached preview, cancel, sculpt, paint, foliage, undo/redo");

        b.Activate("spline");
        var path = new BrushOptions("river",Width:2,Speed:-1);
        void Knot(Vector2 point)
        {
            b.Pointer("begin",point,path);
            b.Pointer("end",point,path);
        }
        Knot(new(-3,0));
        Knot(new(3,0));
        b.Back();
        Verify(b.Points.Count==1 && b.Plan.Lines.Count==0,"backspace draft");
        Knot(new(2,0));
        b.Pointer("begin",new(2,0),path);
        b.Pointer("drag",new(4,0),path);
        b.Cancel(false);
        Verify(b.Points.Count==2 && b.Points[^1].X==2,"restore moved control point");
        b.Pointer("begin",new(2,0),path);
        b.Pointer("end",new(4,0),path);
        b.Finish(path);
        b.Rebind();
        Verify(b.Plan.Lines.Single().Nodes[^1].X==4 && b.Plan.Lines[0].Speed==-1 && b.Points.Count==0,"finish spline");
        Knot(new(-3,5));
        Knot(new(2,5));
        var road = new BrushOptions("road",Width:3);
        b.Finish(road);
        b.Rebind();
        b.EditLine(0);
        var view = b.View(doc.Scene);
        Verify(b.EditingLine==0 && b.Options.Speed==-1 && b.Points.Count==2 &&
            !view.Objects.Any(o => o.Name=="溪流") && view.Objects.Any(o => o.Name=="石径"),"hide only edited path");
        b.Back();
        b.Cancel(true);
        Verify(b.EditingLine==-1 && b.Plan.Lines[0].Nodes.Length==2 && b.View(doc.Scene)==doc.Scene,"cancel line edit");
        b.EditLine(0);
        Knot(new(7,2));
        b.Finish(path with { Speed=5, Width=2.8f });
        b.Rebind();
        Verify(b.Plan.Lines.Count==2 && b.Plan.Lines[0].Nodes.Length==3 && b.Plan.Lines[0].Speed==5 &&
            b.Plan.Lines[1].Kind==LineKind.Road,"replace arbitrary path in place");
        doc.History(false);
        b.Rebind();
        Verify(b.Plan.Lines[0].Speed==-1 && b.Plan.Lines[0].Nodes.Length==2,"undo line edits");
        b.EditLine(1);
        b.EditLine(1,true);
        b.Rebind();
        Verify(b.Plan.Lines.Single().Kind==LineKind.River && b.EditingLine==-1,"delete path");
        doc.History(false);
        b.Rebind();
        Verify(b.Plan.Lines.Count==2 && b.Plan.Lines[1].Kind==LineKind.Road,"undo delete path");
        Console.WriteLine("PASS world tools: re-edit any saved path, cancel, replace, delete and undo");
        b.Activate("blocks");
        var wall = new BrushOptions("wall", Width:4,Depth:.3f,Yaw:90);
        b.Pointer("hover",Vector2.Zero,wall);
        Verify(b.View(doc.Scene).Objects.Count>doc.Scene.Objects.Count && b.Plan.Blocks.Count==0,"wall preview");
        Draw(wall,default,default);
        camera = new FlyCamera { Position = new(10,6,0) };
        camera.Look(-MathF.PI/2, -MathF.Atan2(4,10));
        hit = b.Pick(camera,.5f,.5f,1,0,true);
        Verify(hit==Vector2.Zero,"erase a tall wall at the visible face");
        Draw(new("erase"),new(0,1.5f),new(0,1.5f));
        Verify(b.Plan.Blocks.Count==0,"oriented block erase");
        doc.History(false);
        b.Rebind();
        Verify(b.Plan.Blocks.Count==1,"undo block eraser");

        var parent = SceneObjectFactory.Create(doc.Scene,"empty");
        parent.Position = new(1,2,-3);
        parent.Scale = new(2,.7f,1);
        parent.Rotation = new(12,-18,0);
        var old = WorldBuilder.Bake(doc.Scene,new WorldPlan(),new ClimateComponent{ Hour=17 });
        old.Position = new(0,2,4);
        old.Rotation = new(0,36,0);
        doc.Scene.Reparent(old,parent,false);
        var child = SceneObjectFactory.Create(doc.Scene,"empty",old);
        b.Activate("terrain",doc.Scene.Objects.IndexOf(child));
        camera = new FlyCamera();
        camera.Look(0,-.8f);
        camera.Position = b.Center-camera.Forward*20;
        hit = b.Pick(camera,.5f,.5f,16f/9,0);
        Verify(b.Root==old && hit.HasValue && hit.Value.Length()<.001f,"nested transformed draft ray");
        Draw(new("lower"),default,default);
        Verify(child.Parent==old && old.Parent==parent && b.Plan.Height(default)<0 && b.Root==old &&
            doc.Scene.ChildrenOf(old).Any(o=>o.Get<ClimateComponent>()?.Hour==17),"existing world, hierarchy and weather");
        b.Activate("terrain",create:true);
        Verify(b.Id==-1 && b.Roots.Count()==2,"new draft leaves old worlds intact");
        Console.WriteLine("PASS world tools: spline knots, rotated block hit, transformed draft, manual children and climate");
    }
}
