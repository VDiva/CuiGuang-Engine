using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckLocalHistory()
    {
        var d = new StudioDocument();
        d.Open("", true);
        var camera = new FlyCamera();
        void Change(string op, object fields) => d.Change(op, JsonSerializer.SerializeToElement(fields), camera);
        void Step(bool redo, int? id)
        {
            d.History(redo);
            var delta = d.TryTakeIncrementalIds(redo ? "redo" : "undo", default);
            if (id == null ? delta != null : delta == null || !delta.Value.Updated.SequenceEqual([id.Value]))
                throw new InvalidDataException("Unexpected history update scope.");
            if (delta is { } part)
            {
                var reply = JsonSerializer.SerializeToElement(d.NodeUpdatedMessage(part.Updated, resetSelection:true));
                if (reply.GetProperty("id").GetInt32() != d.Selected || !reply.GetProperty("resetSelection").GetBoolean() ||
                    reply.GetProperty("updates")[0].GetProperty("id").GetInt32() != id ||
                    d.TryTakeIncrementalIds(redo ? "redo" : "undo", default) != null)
                    throw new InvalidDataException("Stale or inconsistent history selection.");
            }
        }
        Change("create", new { shape = "cube" });
        int cube = d.Selected;
        Change("addComponent", new { type = "Rotate" });
        Change("property", new { index = 1, name = "DegreesPerSecond", value = "137" });
        d.Selected = 0;
        Change("layer", new { id = cube, value = 9 });
        Change("duplicate", new { });
        Step(false, null);
        Step(false, cube);
        if (d.Selected != 0 || d.Scene.Objects[cube].Layer != 0) throw new InvalidDataException("Layer undo selection");
        Step(false, cube);
        if (d.Object.Get<RotateComponent>()?.DegreesPerSecond != 30) throw new InvalidDataException("Scalar undo");
        Step(true, cube);
        Step(true, cube);
        if (d.Selected != cube || d.Object.Layer != 9 || d.Object.Get<RotateComponent>()?.DegreesPerSecond != 137)
            throw new InvalidDataException("Local redo across a structural edit.");
        Step(true, null);
        Step(false, null);
        d.Edit(JsonSerializer.SerializeToElement(new {id=cube, values=new[]{2,3,4,0,0,0,1,1,1}, enabled=true}),true);
        if (d.CanRedo) throw new InvalidDataException("Editing after undo did not branch history.");
        Step(false, cube);
        Step(true, cube);
        Change("rename", new {name = "保留其他引用标签"});
        Step(false, null);
        Change("layer", new { id = cube, ids = new[]{cube,0}, value=8 });
        Step(false, null);
        for (int i = 0; i < 64; i++) Change("layer", new { id = cube, value = i % 32 });
        for (int i = 63; i >= 0; i--)
        {
            if (d.Object.Layer != i % 32) throw new InvalidDataException("Layer history order");
            Step(false, cube);
        }
        if (d.CanUndo || d.Object.Layer != 9) throw new InvalidDataException("Layer history capacity.");
        for (int i = 0; i < 64; i++) Step(true, cube);
        if (d.CanRedo || d.Object.Layer != 31) throw new InvalidDataException("Layer history redo.");
        Console.WriteLine("PASS incremental undo/redo, selection, history limit and structural fallback");
    }

    static int CheckSelectionEdits(string output)
    {
        CheckLocalHistory();
        var doc = new StudioDocument();
        doc.CreateProject(Path.GetFullPath(Path.Combine(output, "MultipleSelection")));
        var camera = new FlyCamera();
        void Change(string op, object fields) => doc.Change(op, JsonSerializer.SerializeToElement(fields),camera);
        static void Check(bool result, string message)
        {
            if (!result) throw new InvalidDataException(message);
            Console.WriteLine("PASS " + message);
        }
        Change("create",new {shape="cube"});
        int first = doc.Selected;
        Change("create",new {shape="cube"});
        int second = doc.Selected;
        Change("create",new {shape="empty"});
        int child = doc.Selected;
        Change("reparent",new {id=child,parent=first});
        var ids = new[]{first,second};
        var nodes = doc.Scene.Objects;
        nodes[first].ScriptId = "parent";
        nodes[child].ScriptId = "child";
        nodes[second].Add(new ScriptComponent {ClassName="Fake",Fields = new() { ["Subject"] = "@g:child" }});
        string originalName = nodes[first].Name;
        int count = nodes.Count;
        var before = doc.EditRevision;
        Change("copyObjects",new {id=first,ids=new[]{first,child,second}});
        Check(before==doc.EditRevision,"copy has no scene mutation");
        Change("rename",new {id=first,name="Edited"});
        Change("pasteObjects",new {});
        int pasted = doc.Selected;
        var sibling = nodes[pasted+1];
        string copyId = nodes[pasted].Children.Single().ScriptId!;
        Check(nodes.Count==count+3 && nodes[pasted].Name==originalName && copyId!="child" &&
            sibling.Get<ScriptComponent>()!.Fields["Subject"]=="@g:"+copyId,"clipboard snapshot, child deduplication and cross-root references");
        Change("pasteObjects",new {});
        Check(nodes.Count==count+6 && doc.Object.Children.Single().ScriptId!=copyId,"consecutive paste with unique references");
        doc.History(false);
        Check(doc.Scene.Objects.Count==count+3,"one undo per paste");
        doc.History(false);
        doc.History(false);
        nodes = doc.Scene.Objects;
        nodes[second].Components.Reverse();
        int slot = nodes[first].Components.FindIndex(c=>c is ColliderComponent);
        var source = nodes[first].Get<ColliderComponent>()!;
        var target = nodes[second].Get<ColliderComponent>()!;
        target.ScriptId="original-target";
        source.Bounce=.75f;
        Change("copyComponent",new {id=first,index=slot});
        source.Bounce=.1f;
        Change("pasteComponentValues",new {id=first,ids,index=slot});
        Check(ids.All(i=>nodes[i].Get<ColliderComponent>()?.Bounce==.75f)
            && nodes[second].Get<ColliderComponent>()!.ScriptId=="original-target","component values preserve target identity and match by type");
        Change("resetComponent",new {id=first,ids,index=slot});
        Check(ids.All(i=>nodes[i].Get<ColliderComponent>()?.Bounce==0),"reset shared components");
        Change("removeComponent",new {id=first,ids,index=slot});
        Check(ids.All(i=>nodes[i].Get<ColliderComponent>()==null),"remove shared components");
        doc.History(false);
        Check(ids.All(i=>doc.Scene.Objects[i].Get<ColliderComponent>()!=null),"batch removal undo");
        var file=Path.Combine(doc.ProjectRoot,"Assets","Scripts","BatchProbe.cs");
        File.WriteAllText(file,"using CuiGuang; public sealed class BatchProbe : Behaviour { public float Speed = 2; }");
        Change("attachScript",new {id=first,ids,path=file});
        Check(ids.All(i=>doc.Scene.Objects[i].Components.OfType<ScriptComponent>().Any(c=>c.ClassName=="BatchProbe")),
            "batch script attachment");
        doc.History(false);
        Check(ids.All(i=>doc.Scene.Objects[i].Components.OfType<ScriptComponent>().All(c=>c.ClassName!="BatchProbe")),
            "batch script attachment undo");

        nodes = doc.Scene.Objects;
        nodes[first].Add(new RectTransformComponent());
        nodes[second].Add(new RectTransformComponent());
        nodes[second].Add(new CanvasComponent());
        int rect = nodes[first].Components.FindIndex(c=>c is RectTransformComponent);
        before=doc.EditRevision;
        try { Change("removeComponent",new {id=first,ids,index=rect}); throw new InvalidDataException("partial dependent removal"); }
        catch(InvalidOperationException) {}
        Check(before==doc.EditRevision && ids.All(i=>nodes[i].Get<RectTransformComponent>()!=null),
            "failed dependency preflight leaves entire selection intact");
        var matrix = new PropertyMatrix.Draft(nodes[first]);
        int bounce = Array.IndexOf(PropertyMatrix.Fields,"碰撞弹性");
        Check(matrix.Supports(bounce) && !new PropertyMatrix.Draft(nodes[child]).Supports(bounce),"matrix skips missing component cells");
        matrix[bounce]="NaN";
        try { matrix.Prepare(); throw new Exception("nonfinite matrix edit"); } catch(InvalidDataException) {}
        matrix[bounce]="0.5";
        doc.ApplyWorkspace(matrix.Prepare());
        Check(doc.Scene.Objects[first].Get<ColliderComponent>()!.Bounce==.5f,"matrix component column");
        doc.History(false);
        Check(doc.Scene.Objects[first].Get<ColliderComponent>()!.Bounce==0,"matrix undo");
        nodes = doc.Scene.Objects;
        foreach (var id in ids)
        {
            var collider = nodes[id].Get<ColliderComponent>()!;
            collider.Bounce=.6f;
            collider.Trigger=true;
        }
        Change("resetProperty",new {id=first,ids,index=slot,names=new[]{"Bounce"}});
        Check(ids.All(id=>nodes[id].Get<ColliderComponent>() is { Bounce:0, Trigger:true }),"single property reset preserves sibling fields");
        doc.History(false);
        Check(ids.All(id=>doc.Scene.Objects[id].Get<ColliderComponent>()?.Bounce==.6f),"single property reset undo");
        var preset = new {version=1,component="ColliderComponent",name="ColliderComponent",
            fields=new[] {new {name="Bounce",kind="float",value="0.25"},new {name="Trigger",kind="bool",value="False"}}};
        before = doc.EditRevision;
        try { Change("applyComponentPreset",new {id=first,ids,index=slot,preset,viewKeys=new[]{-1,-2}}); throw new Exception("stale selection accepted"); }
        catch(InvalidOperationException) {}
        Check(doc.EditRevision==before,"reject stale batch selection");
        Change("applyComponentPreset",new {id=first,ids,index=slot,preset});
        Check(ids.All(id=>doc.Scene.Objects[id].Get<ColliderComponent>() is {Bounce:.25f,Trigger:false}),"apply component preset to matching objects");
        doc.History(false);
        var invalid = new {version=1,component="ColliderComponent",name="ColliderComponent",
            fields=new[] {new {name="Trigger",kind="bool",value="False"},new {name="Bounce",kind="float",value="NaN"}}};
        try { Change("applyComponentPreset",new {id=first,ids,index=slot,preset=invalid}); throw new Exception("nonfinite preset accepted"); }
        catch(InvalidDataException) {}
        Check(ids.All(id=>doc.Scene.Objects[id].Get<ColliderComponent>() is {Bounce:.6f,Trigger:true}),"preset validation failure rolls back all properties");
        var plugin=Directory.CreateDirectory(Path.Combine(doc.ProjectRoot,"Assets","Editor"));
        File.WriteAllText(Path.Combine(plugin.FullName,"Tuning.cginspector.json"),"""
            {"ColliderComponent":{"Bounce":{"label":"弹力", "group":"弹跳参数", "tooltip":"落地回弹", "showIf":"Trigger", "showValue":"False"}}}
            """);
        Change("reloadInspector",new { id=first,ids });
        JsonElement FindField()
        {
            var node=JsonSerializer.SerializeToElement(doc.Message("changed","test")).GetProperty("nodes")[first];
            return node.GetProperty("properties")[slot].GetProperty("fields").EnumerateArray().First(p=>p.GetProperty("name").GetString()=="Bounce");
        }
        var field=FindField();
        Check(field.GetProperty("caption").GetString()=="弹力" && field.GetProperty("header").GetString()=="弹跳参数" &&
            field.GetProperty("showIf").GetString()=="Trigger" && field.GetProperty("tooltip").GetString()=="落地回弹",
            "plugin schema customizes field metadata");
        var settings=Directory.CreateDirectory(Path.Combine(doc.ProjectRoot,"ProjectSettings"));
        string config=Path.Combine(settings.FullName,"Inspector.json");
        File.WriteAllText(config,"""{"ColliderComponent":{"Bounce":{"label":"工程弹性"}}}""");
        Change("reloadInspector",new {id=first});
        Check(FindField().GetProperty("caption").GetString()=="工程弹性","project inspector overrides plugin");
        File.WriteAllText(config,"""{"ColliderComponent":{"Bounce":{"showIf":"Trigger"}}}""");
        try { Change("reloadInspector",new {id=first}); throw new Exception("incomplete rule accepted"); } catch(InvalidDataException) {}
        Check(FindField().GetProperty("caption").GetString()=="工程弹性","malformed reload preserves last good schema");
        CheckAssetFields(output);
        return 0;
    }
}
