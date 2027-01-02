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
        d.History(false);
        if (d.TryTakeIncrementalIds("undo",default) is not {} restored || d.Selected != cube ||
            !restored.Updated.SequenceEqual([cube,0]) || restored.Selection?.SequenceEqual([cube,0]) != true)
            throw new InvalidDataException("Batch layer undo selection.");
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

    static void CheckBatchHistory()
    {
        var d = new StudioDocument();
        d.Open("",true);
        var camera = new FlyCamera();
        void Change(string op,object fields) => d.Change(op,JsonSerializer.SerializeToElement(fields),camera);
        Change("create",new {shape="cube"});
        int a = d.Selected;
        Change("create",new {shape="cube"});
        int b = d.Selected;
        int[] ids = [a,b];
        void Delta(string op,int active,bool extraHints = false,bool layers = false,string? state = null)
        {
            var delta = d.TryTakeIncrementalIds(op,default) ?? throw new InvalidDataException("Missing "+op);
            if (d.Selected != active || delta.Selection?.SequenceEqual(ids) != true ||
                !ids.All(delta.Updated.Contains) || !extraHints && delta.Updated.Length != ids.Length)
                throw new InvalidDataException("Wrong batch selection for "+op);
            var reply = JsonSerializer.SerializeToElement(d.EditReply(delta,op,acceptLayers:false));
            if (reply.GetProperty("id").GetInt32() != active || reply.GetProperty("ids").GetArrayLength()!=2 ||
                reply.GetProperty("updates").GetArrayLength()!=delta.Updated.Length || reply.TryGetProperty("layers",out _))
                throw new InvalidDataException("Wrong batch response for "+op);
            if (reply.TryGetProperty("states",out _) || state != null &&
                !JsonElement.DeepEquals(reply,JsonSerializer.SerializeToElement(d.EditReply(delta,op,acceptLayers:true))))
                throw new InvalidDataException("Legacy client received unsupported fields");
            using var wire = JsonDocument.Parse(EncodeReply(d.EditReply(delta,op,acceptLayers:true,acceptStates:true,acceptFlags:true),ulong.MaxValue));
            var compact = wire.RootElement;
            if (compact.GetProperty("reqId").GetUInt64() != ulong.MaxValue ||
                compact.TryGetProperty("layers",out var changes) != layers ||
                compact.TryGetProperty("states",out var states) != (state != null) ||
                compact.GetProperty("updates").GetArrayLength() !=
                    (layers ? 0 : delta.Updated.Length - (state == null ? 0 : ids.Length)))
                throw new InvalidDataException("Wrong incremental payload for "+op);
            if (compact.TryGetProperty("ortho",out var ortho) == (layers || state == "values") ||
                state == "enabled" && !JsonElement.DeepEquals(ortho,reply.GetProperty("ortho")))
                throw new InvalidDataException("Unexpected camera projection");
            foreach (string name in new[]{"kind","id","ids","resetSelection","canRedo","canUndo","dirty"})
                if (!JsonElement.DeepEquals(compact.GetProperty(name),reply.GetProperty(name)))
                    throw new InvalidDataException("Incremental metadata changed: "+name);
            if (state != null)
            {
                var fullNodes = reply.GetProperty("updates");
                if (states.GetArrayLength()!=ids.Length) throw new InvalidDataException("Missing object state");
                for (int i=0; i<ids.Length; ++i)
                {
                    var item = states[i];
                    var node = fullNodes[i].GetProperty("node");
                    if (item.GetProperty("id").GetInt32()!=ids[i] ||
                        !JsonElement.DeepEquals(item.GetProperty("viewKey"),node.GetProperty("viewKey")) ||
                        !JsonElement.DeepEquals(item.GetProperty(state),node.GetProperty(state)) ||
                        item.EnumerateObject().Count()!=3)
                        throw new InvalidDataException("State delta differs from full node");
                }
                for (int i=ids.Length; i<delta.Updated.Length; ++i)
                    if (!JsonElement.DeepEquals(fullNodes[i],compact.GetProperty("updates")[i-ids.Length]))
                        throw new InvalidDataException("Environment hints missing");
            }
            if (!layers) return;
            if (changes.GetArrayLength()!=delta.Updated.Length) throw new InvalidDataException("Layer count");
            for (int i=0; i<changes.GetArrayLength(); ++i)
            {
                var full = reply.GetProperty("updates")[i];
                var item = changes[i];
                if (item.GetProperty("id").GetInt32()!=delta.Updated[i] ||
                    item.GetProperty("viewKey").GetInt64()!=full.GetProperty("node").GetProperty("viewKey").GetInt64() ||
                    item.GetProperty("layer").GetInt32()!=full.GetProperty("node").GetProperty("layer").GetInt32())
                    throw new InvalidDataException("Layer delta differs from full node");
            }
        }
        var nodes = d.Scene.Objects;
        nodes[a].Layer = 4;
        var keys = JsonSerializer.SerializeToElement(d.NodeUpdatedMessage(ids))
            .GetProperty("updates").EnumerateArray().Select(v=>v.GetProperty("node").GetProperty("viewKey").GetInt64()).ToArray();
        Change("layer",new {id=a,ids,value=7,viewKeys=keys});
        Delta("layer",a,layers:true);
        d.Selected = 0;
        d.History(false);
        Delta("undo",b,layers:true);
        if (nodes[a].Layer!=4 || nodes[b].Layer!=0) throw new InvalidDataException("Layer inverse");
        var revision = d.EditRevision;
        try { Change("layer",new {id=a,ids,value=9,viewKeys=new[]{-1,-2}}); throw new Exception("stale keys accepted"); }
        catch(InvalidOperationException) {}
        try { Change("layer",new {id=a,ids=new[]{a,10000},value=9}); throw new Exception("invalid ids accepted"); }
        catch(InvalidOperationException) {}
        if (!d.CanRedo || d.EditRevision!=revision || nodes[a].Layer!=4) throw new InvalidDataException("Failed batch changed history.");
        d.History(true);
        Delta("redo",a,layers:true);
        var sky = d.Sun.Add(new EnvironmentComponent());
        Change("enabled",new {id=a,ids,value=false});
        Delta("enabled",a,true,state:"enabled");
        d.History(false);
        Delta("undo",a,true,state:"enabled");
        d.History(true);
        Delta("redo",a,true,state:"enabled");
        d.History(false);
        Delta("undo",a,true,state:"enabled");
        d.Sun.Components.Remove(sky);
        if (ids.Any(i=>!nodes[i].Enabled)) throw new InvalidDataException("Enabled inverse");

        nodes[a].Position = new(2,3,4);
        nodes[b].Scale = new(3,4,5);
        void Sample(int x,bool first) => d.Edit(JsonSerializer.SerializeToElement(new {
            id=a,ids,field=0,enabled=true,values=new[]{x,0,0,0,0,0,1,1,1}
        }),first);
        Sample(7,true);
        Sample(9,false);
        d.History(false);
        Delta("undo",a,state:"values");
        if (nodes[a].Position.X!=2) throw new InvalidDataException("Continuous transform split.");
        d.History(true);
        Delta("redo",a,state:"values");
        Change("reset",new {id=a,ids});
        Delta("reset",a,state:"values");
        if (nodes[a].Position.X!=0 || nodes[b].Scale.X!=1) throw new InvalidDataException("Transform reset");
        d.History(false);
        Delta("undo",a,state:"values");
        if (nodes[a].Position.X!=9 || nodes[b].Scale.X!=3 || nodes[b].Position.X!=9)
            throw new InvalidDataException("Transform reset inverse");

        nodes[a].Add(new ColliderComponent {Bounce=.1f});
        nodes[b].Add(new RotateComponent());
        int slot = nodes[a].Components.Count-1;
        void Bounce(string value) => Change("property",new {id=a,ids,index=slot,name="Bounce",value});
        revision = d.EditRevision;
        try { Bounce("0.7"); throw new Exception("missing collider accepted"); } catch(InvalidOperationException) {}
        nodes[b].Add(new ColliderComponent {Bounce=.2f});
        try { Bounce("NaN"); throw new Exception("invalid bounce accepted"); } catch(InvalidDataException) {}
        float Current(int i) => ((ColliderComponent)nodes[i].Components[^1]).Bounce;
        if (d.EditRevision!=revision || Current(a)!=.1f || Current(b)!=.2f)
            throw new InvalidDataException("Failed property batch changed values.");
        // Edit the second collider. The preceding rotate component makes the
        // slot on b different, and undo must restore two different values.
        ((ColliderComponent)nodes[b].Components[^1]).Trigger = true;
        void VerifyFlags(string op)
        {
            var edit = d.TryTakeIncrementalIds(op,default) ?? throw new InvalidDataException("Missing bool edit");
            var full = JsonSerializer.SerializeToElement(d.EditReply(edit,op,true,true));
            using var result = JsonDocument.Parse(EncodeReply(d.EditReply(edit,op,false,false,true),42));
            var body = result.RootElement;
            var field = body.GetProperty("flags");
            var changes = field.GetProperty("changes");
            if (full.TryGetProperty("flags",out _) || body.GetProperty("updates").GetArrayLength()!=0 ||
                field.GetProperty("component").GetString()!=nameof(ColliderComponent) ||
                field.GetProperty("field").GetString()!="Trigger" || changes.GetArrayLength()!=2 ||
                body.GetProperty("reqId").GetInt32()!=42 || body.TryGetProperty("ortho",out _))
                throw new InvalidDataException("Invalid component flag reply");
            foreach (string key in new[]{"kind","id","ids","resetSelection","canRedo","canUndo","dirty"})
                if (!JsonElement.DeepEquals(body.GetProperty(key),full.GetProperty(key)))
                    throw new InvalidDataException("Invalid bool selection or history");
            for (int i=0;i<ids.Length;i++)
            {
                var item = changes[i];
                var node = full.GetProperty("updates")[i].GetProperty("node");
                int index = nodes[ids[i]].Components.Count-1;
                var row = node.GetProperty("properties")[index].GetProperty("fields").EnumerateArray()
                    .Single(f => f.GetProperty("name").GetString()=="Trigger");
                if (item.GetProperty("id").GetInt32()!=ids[i] || item.GetProperty("slot").GetInt32()!=index ||
                    !JsonElement.DeepEquals(item.GetProperty("viewKey"),node.GetProperty("viewKey")) ||
                    item.GetProperty("value").GetBoolean().ToString()!=row.GetProperty("value").GetString())
                    throw new InvalidDataException("Bool field or occurrence differs from full node");
            }
        }
        Change("property",new {id=a,ids,index=slot,name="Trigger",value="True"});
        VerifyFlags("property");
        d.History(false);
        VerifyFlags("undo");
        if (((ColliderComponent)nodes[a].Components[^1]).Trigger || !((ColliderComponent)nodes[b].Components[^1]).Trigger)
            throw new InvalidDataException("Lost mixed booleans");
        d.History(true);
        VerifyFlags("redo");
        d.History(false);
        VerifyFlags("undo");
        Bounce("0.7");
        Delta("property",a);
        var last = nodes[b].Components[^1];
        nodes[b].Components.Remove(last);
        try { d.History(false); throw new Exception("partial undo"); } catch(InvalidOperationException) {}
        nodes[b].Add(last);
        if (Current(a)!=.7f || Current(b)!=.7f || nodes[b].Get<ColliderComponent>()?.Bounce!=0)
            throw new InvalidDataException("Wrong occurrence or partial field undo.");
        Change("duplicate",new {id=a});
        d.History(false);
        if (d.TryTakeIncrementalIds("undo",default)!=null) throw new InvalidDataException("Missing structural snapshot.");
        nodes = d.Scene.Objects;
        d.History(false);
        Delta("undo",a);
        if (Current(a)!=.1f || Current(b)!=.2f) throw new InvalidDataException("Property inverse after clone.");
        d.History(true);
        Delta("redo",a);
        if (Current(a)!=.7f || Current(b)!=.7f) throw new InvalidDataException("Property redo after clone.");

        void Lod(string op)
        {
            if (d.TryTakeIncrementalIds(op,default) is not {} patch || !patch.Updated.SequenceEqual([a]) ||
                patch.Selection!=null || d.Scene.Objects!=nodes) throw new InvalidDataException("LOD delta "+op);
        }
        Change("addComponent",new {id=a,type="LODGroup"});
        Lod("addComponent");
        try { Change("addComponent",new {id=a,type="LODGroup"}); throw new Exception("duplicate LOD"); }
        catch(InvalidOperationException) {}
        Change("duplicate",new {id=a});
        d.History(false);
        nodes = d.Scene.Objects;
        d.Selected = b;
        d.History(false);
        Lod("undo");
        if (nodes[a].Get<LodGroupComponent>()!=null) throw new InvalidDataException("Failed to remove LOD.");
        d.History(true);
        Lod("redo");
        if (nodes[a].Get<LodGroupComponent>()==null || d.Selected!=a) throw new InvalidDataException("Failed to redo LOD.");
        foreach (var id in ids) nodes[id].Add(new PointLightComponent());
        Change("property",new {id=a,ids,index=nodes[a].Components.Count-1,name="Intensity",value="4"});
        Delta("property",a);
        d.History(false);
        Delta("undo",a);
        if (ids.Any(id => nodes[id].Get<PointLightComponent>()?.Intensity!=12)) throw new InvalidDataException("Inherited field inverse.");
        nodes[a].Add(new ScriptComponent {ClassName="Other"});
        Change("addComponent",new {id=b,type="LODGroup"});
        if (d.TryTakeIncrementalIds("addComponent",default)!=null) throw new InvalidDataException("Script references require refresh.");
        d.History(false);
        if (d.TryTakeIncrementalIds("undo",default)!=null || d.Scene.Objects!=nodes || nodes[b].Get<LodGroupComponent>()!=null)
            throw new InvalidDataException("Script refresh must preserve local LOD history.");
        int[] children = Enumerable.Range(nodes.Count,40).ToArray();
        foreach (var id in children)
        {
            d.Scene.AddObject(new GameObject("Child"));
            if (!d.Scene.Reparent(nodes[id],nodes[ids[id%2]],false)) throw new InvalidDataException("Parent setup.");
        }
        var updates = JsonSerializer.SerializeToElement(d.NodeUpdatedMessage(children)).GetProperty("updates");
        foreach (var update in updates.EnumerateArray())
            if (update.GetProperty("node").GetProperty("parent").GetInt32()!=ids[update.GetProperty("id").GetInt32()%2])
                throw new InvalidDataException("Wrong parent in batch message.");
        // Check shared renderer descriptions against individual replies. A
        // second batch changes the values without changing the object IDs.
        var renderers = children.Take(16).Select(i =>
            nodes[i].Add(new MeshRendererComponent())).ToArray();
        for (int pass=0; pass<2; pass++)
        {
            for (int i=0; i<renderers.Length; i++)
            {
                renderers[i].Enabled = ((i+pass)&1)!=0;
                renderers[i].ReceiveShadows = (i&2)!=0;
                renderers[i].CastShadows = (i&4)!=0;
            }
            var batch=d.NodeUpdatedMessage(children,message:"批量 \"更新\"");
            var plain=JsonSerializer.SerializeToElement(batch);
            if (plain.TryGetProperty("reqId",out _)) throw new InvalidDataException("Unexpected request ID");
            var legacy=JsonSerializer.SerializeToNode(batch)!.AsObject();
            legacy["reqId"]=ulong.MaxValue;
            if (EncodeReply(batch,ulong.MaxValue)!=legacy.ToJsonString())
                throw new InvalidDataException("Node update wire format changed");
            for (int i=0;i<renderers.Length;i++)
            {
                var single=JsonSerializer.SerializeToElement(d.NodeUpdatedMessage([children[i]]));
                if (single.GetProperty("updates")[0].GetRawText()!=plain.GetProperty("updates")[i].GetRawText())
                    throw new InvalidDataException("Batch renderer fields differ");
            }
        }
        d.Selected = a;
        foreach (int id in ids) nodes[id].Add(new CameraComponent { Orthographic=false });
        Change("property",new {id=a,ids,index=nodes[a].Components.Count-1,name="Orthographic",value="True"});
        Delta("property",a);
        d.History(false);
        Delta("undo",a);
        if (ids.Any(id=>nodes[id].Get<CameraComponent>()!.Orthographic))
            throw new InvalidDataException("Camera projection restore");
        Console.WriteLine("PASS batch fields, ordinals, transform coalescing, atomic selection and local LOD history");
    }

    static int CheckSelectionEdits(string output)
    {
        CheckLocalHistory();
        CheckBatchHistory();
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
