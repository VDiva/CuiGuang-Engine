using System.Text.Json;
using System.Text.Json.Nodes;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

// Three-way, object-keyed changes. Never infer identity by name or ordinal.
// Structural changes are deliberately refused when merging a disk revision.
internal sealed partial class SceneChanges
{
    internal sealed record Delta(Guid Owner,string Name,string Path,JsonNode? Before,JsonNode? After);
    internal sealed record Row(Delta Change,JsonNode? Local,bool Conflict)
    {
        public bool Accept {get;set;}=!Conflict;
    }
    internal static void Assign(Scene scene)
    {
        HashSet<Guid> used=[];
        Guid Unique(Guid id)
        {
            if(id!=Guid.Empty && used.Add(id)) return id;
            var fresh=Guid.NewGuid(); used.Add(fresh); return fresh;
        }
        foreach(var item in scene.Objects)
        {
            item.CollaborationId=Unique(item.CollaborationId);
            foreach(var component in item.Components) component.CollaborationId=Unique(component.CollaborationId);
        }
    }
    readonly JsonObject root;
    readonly Dictionary<Guid,JsonObject> objects;
    readonly Dictionary<(Guid owner,string key),(JsonObject parent,string field)> fields=[];
    readonly string? project;
    internal SceneChanges(Scene scene,string? project)
    {
        this.project=string.IsNullOrEmpty(project)?null:project;
        using var stream=new MemoryStream();
        SceneFile.WriteText(scene,stream,this.project);
        stream.Position=0;
        root=JsonNode.Parse(stream)!.AsObject();
        objects=root["objects"]!.AsArray().Select(n=>n!.AsObject()).ToDictionary(n=>Id(n));
        foreach(var (id,obj) in objects)
        {
            foreach(var name in new[]{"Name","Position","Rotation","Scale","Tint","Enabled","Layer","Roughness","Metallic"})
                Add(id,name,obj,name);
            if(obj["Components"] is JsonArray components)
                foreach(var part in components.OfType<JsonObject>())
                {
                    var key=Id(part);
                    foreach(var (field,value) in part)
                        if(field is not ("$component" or "CollaborationId" or "ScriptId") && value is JsonValue)
                            Add(id,$"{part["$component"]} / {key:N} / {field}",part,field);
                }
        }
        static Guid Id(JsonObject record)=>record["CollaborationId"]?.GetValue<Guid>() is { } id && id!=Guid.Empty ?
            id : throw new InvalidDataException("对象或组件没有协作标识。请先保存场景，重新建立比较基准。");
    }
    void Add(Guid id,string path,JsonObject obj,string key)
    {
        if(obj[key] is JsonObject vector && vector.Count>0 && vector.All(t=>t.Value is JsonValue))
            foreach(var (axis,_) in vector) fields.Add((id,path+"."+axis),(vector,axis));
        else fields.Add((id,path),(obj,key));
    }
    JsonNode? Value((Guid owner,string key) field)
    {
        var (obj,name)=fields[field];
        return obj[name];
    }
    void Set((Guid owner,string key) field,JsonNode? value)
    {
        var (obj,name)=fields[field];
        if(value==null) obj.Remove(name); else obj[name]=value.DeepClone();
    }
    internal Delta[] Since(SceneChanges baseline,bool requireComplete)
    {
        var changes=new List<Delta>();
        foreach(var field in fields.Keys)
        {
            if(!baseline.fields.ContainsKey(field)) continue;
            var before=baseline.Value(field);
            var after=Value(field);
            if(!JsonNode.DeepEquals(before,after))
                changes.Add(new(field.owner,objects[field.owner]["Name"]!.ToString(),field.key,before?.DeepClone(),after?.DeepClone()));
        }
        if(requireComplete)
        {
            try
            {
                foreach(var d in changes)Set((d.Owner,d.Path),d.Before);
                if(!JsonNode.DeepEquals(root,baseline.root))
                    throw new InvalidDataException("包含增删、层级、网格或复杂属性变化，不能无损合并。请另存副本。");
            }
            finally {foreach(var d in changes)Set((d.Owner,d.Path),d.After);}
        }
        return changes.ToArray();
    }
    internal List<Row> Compare(IEnumerable<Delta> changes)
    {
        List<Row> result=[];
        HashSet<(Guid,string)> visited=[];
        foreach(var change in changes)
        {
            var field=(change.Owner,change.Path);
            if(!fields.ContainsKey(field) || !visited.Add(field))
                throw new InvalidDataException("变更包包含未知或重复的对象属性。");
            var local=Value(field);
            if(JsonNode.DeepEquals(local,change.After))continue;
            if(change.After==null && change.Path!="Layer" || change.After is not (null or JsonValue))
                throw new InvalidDataException("仅支持标量属性。");
            result.Add(new(change,local?.DeepClone(),!JsonNode.DeepEquals(local,change.Before)));
        }
        return result;
    }
    internal Scene Merge(IEnumerable<Row> rows)
    {
        foreach(var row in rows.Where(r=>r.Accept))Set((row.Change.Owner,row.Change.Path),row.Change.After);
        using var data=new MemoryStream();
        JsonSerializer.Serialize(data,root);
        data.Position=0;
        return SceneFile.Read(data,null,project);
    }
}
