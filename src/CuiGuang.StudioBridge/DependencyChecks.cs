using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckDependencyEditing(string output)
    {
        var doc=new StudioDocument();
        doc.CreateProject(Path.Combine(output,"DependencyTest"));
        string file=Path.Combine(doc.ProjectRoot,"Assets","Scripts","Driver.cs");
        File.WriteAllText(file,"""
            using CuiGuang;
            namespace TestGame;
            [RequireComponent(typeof(ColliderComponent))]
            [DisallowMultipleComponent]
            public abstract class Unique : Behaviour {}
            [AddComponentMenu("运动/角色", -10),RequireComponent(typeof(Support),typeof(RigidBodyComponent))]
            public class Driver:Unique
            {
                public Driver()=>throw new System.Exception("Must never run in the editor");
            }
            public class Other:Unique {}
            [AddComponentMenu("")]
            public class Support:Behaviour {}
            [RequireComponent(typeof(RigidBodyComponent),typeof(string))]
            public class Impossible:Behaviour {}
            """);
        void Change(string op,object data) => doc.Change(op,JsonSerializer.SerializeToElement(data),new FlyCamera());
        void Attach(string name) => Change("attachScript",new {path=file,className="TestGame."+name});
        void Denied(Action run)
        {
            try {run();}
            catch(InvalidOperationException){return;}
            throw new Exception("invalid component operation accepted");
        }
        var list=doc.ScriptCatalog().Menu;
        if (list.Length!=3 || list[0].title!="运动/角色" || list[0].className!="TestGame.Driver")
            throw new InvalidDataException("script component search entries");
        Change("create",new {shape="empty"});
        int id=doc.Selected;
        Attach("Driver");
        if (doc.Object.Components.Count!=4 || doc.Object.Get<RigidBodyComponent>()==null ||
            doc.Object.Get<ColliderComponent>()==null || doc.Object.Components.OfType<ScriptComponent>().First().ClassName!="TestGame.Support")
            throw new InvalidDataException("script dependency order");
        Denied(()=>Attach("Other"));
        Denied(()=>Attach("Driver"));
        Denied(()=>Change("removeComponent",new {id,index=0}));
        doc.History(false);
        if (doc.Scene.Objects[id].Components.Count!=0) throw new InvalidDataException("dependency undo");
        Denied(()=>Attach("Impossible"));
        if (doc.Scene.Objects[id].Components.Count!=0 || !doc.CanRedo) throw new InvalidDataException("non-atomic dependency failure");
        doc.History(true);
        if (doc.Scene.Objects[id].Components.Count!=4) throw new InvalidDataException("dependency redo");
        Console.WriteLine("PASS script menu, aliases, inherited dependency checks, removal guard and atomic undo");
        Attach("Support");
        if(doc.Object.Components.OfType<ScriptComponent>().Count()!=3) throw new InvalidDataException("duplicate allowed component");
        Change("removeComponent",new {index=0});
        Console.WriteLine("PASS multiple ordinary components and alternate dependency");
        CheckStructuredFields(output);
    }
}
