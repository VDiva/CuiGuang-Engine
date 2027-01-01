using System.Text.Json;
using System.Text.Json.Serialization;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    InspectorSchema inspectorSchema = new();
}

// Declarative labels only. Do not load assemblies or evaluate field expressions.
internal sealed class InspectorSchema
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    sealed record Rule(string? Label = null, string? Group = null, string? Tooltip = null,
        string? ShowIf = null, string? ShowValue = null);
    readonly Dictionary<(string Component,string Field), Rule> rules = [];
    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive=true, MaxDepth=8 };

    public static InspectorSchema Read(string root, bool strict=false)
    {
        var schema = new InspectorSchema();
        if (root.Length==0) return schema;
        try
        {
            var editor = new DirectoryInfo(Path.Combine(root,"Assets","Editor"));
            if (editor.Exists && !editor.Attributes.HasFlag(FileAttributes.ReparsePoint))
                foreach (var file in editor.EnumerateFiles("*.cginspector.json").OrderBy(f=>f.Name,StringComparer.OrdinalIgnoreCase).Take(64))
                    schema.ReadFile(file);
            var project = new FileInfo(Path.Combine(root,"ProjectSettings","Inspector.json"));
            if (project.Exists) schema.ReadFile(project);
            return schema;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException or InvalidDataException)
        {
            string message="检查器配置无效，"+error.Message;
            if (strict) throw new InvalidDataException(message,error);
            CuiGuang.Debug.Log(message);
            return new InspectorSchema();
        }
    }

    void ReadFile(FileInfo file)
    {
        if (file.Length > 256*1024 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException($"不支持链接或超过 256 KiB 的配置文件 {file.Name}。");
        var map = JsonSerializer.Deserialize<Dictionary<string,Dictionary<string,Rule>>>(File.ReadAllText(file.FullName),Json)
            ?? throw new InvalidDataException($"请检查 {file.Name}。");
        foreach (var (component, fields) in map)
        {
            if (string.IsNullOrWhiteSpace(component) || fields == null)
                throw new InvalidDataException($"{file.Name} 中缺少组件或字段。");
            foreach (var (name,rule) in fields)
            {
                if (string.IsNullOrWhiteSpace(name) || rule==null || rule.Label?.Length>100 || rule.Group?.Length>100 ||
                    rule.Tooltip?.Length>1024 || (rule.ShowIf==null)!=(rule.ShowValue==null))
                    throw new InvalidDataException($"请检查 {file.Name} 中的 {component}.{name}。");
                rules[(component,name)] = rule;
            }
        }
    }

    public InspectorProperty[] Apply(string component, bool script, IEnumerable<InspectorProperty> source)
    {
        var rows = source.ToArray();
        for (int i=0; i<rows.Length; ++i)
        {
            var row = rows[i];
            if (!script && row.options is { } choices && row.optionLabels==null)
                row = row with { optionLabels=choices.Select(Option).ToArray() };
            if (rules.Count>0 && rules.TryGetValue((component,row.name),out var rule))
                row = row with { caption=rule.Label??row.caption, header=rule.Group??row.header,
                    tooltip=rule.Tooltip??row.tooltip, showIf=rule.ShowIf, showValue=rule.ShowValue };
            rows[i] = row;
        }
        return rows;
    }

    static string Option(string value) => value switch
    {
        "Directional"=>"平行光", "Point"=>"点光源", "Spot"=>"聚光灯",
        "Box"=>"盒形", "Sphere"=>"球形", "Capsule"=>"胶囊", "Cylinder"=>"圆柱",
        "ConvexHull"=>"凸包", "StaticMesh"=>"静态网格",
        "Start"=>"开始", "KeyPress"=>"按下按键", "Collision"=>"碰撞", "Trigger"=>"触发", "Timer"=>"计时器",
        "None"=>"无", "Restart"=>"重新开始", "Pause"=>"暂停", "AddScore"=>"增加分数",
        "ToggleObject"=>"切换对象启用状态", "Jump"=>"跳跃", "PlaySound"=>"播放音效",
        "PlayVideo"=>"播放视频", "PauseVideo"=>"暂停视频", "ResumeVideo"=>"继续视频", "StopVideo"=>"停止视频",
        "Master"=>"主音量", "Music"=>"音乐", "Sfx"=>"音效", "Voice"=>"语音",
        _ => value
    };
}
