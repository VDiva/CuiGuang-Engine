using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    // A scene history rollback retains ViewId, duplication creates a new one. Never
    // use names or array positions to address a lamp or restore a saved look.
    sealed record Look(string Stamp, float Sun, bool Shadows, Dictionary<object,GameObject> Nodes);
    readonly Look?[] looks = new Look?[2];
    Dictionary<(long,int,Type),bool>? beforeSolo;

    sealed record Lamp(long Key, int Slot, string Group, GameObject Node, Component Value)
    {
        public (long,int,Type) Id => (Key,Slot,Value.GetType());
        public int Channels => (Value is LocalLightComponent a ? a.LightingChannels : ((LightComponent)Value).LightingChannels) & 7;
        public float Range => Value is LocalLightComponent a ? a.Range : ((LightComponent)Value).Range;
        public string Kind => Value switch
        {
            RectLightComponent => "矩形",
            SpotLightComponent or LightComponent { Kind: LightKind.Spot } => "聚光",
            _ => "点光"
        };
        public float Intensity
        {
            get => Value is LocalLightComponent a ? a.Intensity : ((LightComponent)Value).Intensity;
            set { if (Value is LocalLightComponent a) a.Intensity=value; else ((LightComponent)Value).Intensity=value; }
        }
        public bool Shadows
        {
            get => Value is LocalLightComponent a ? a.CastShadows : ((LightComponent)Value).CastShadows;
            set { if (Value is LocalLightComponent a) a.CastShadows=value; else ((LightComponent)Value).CastShadows=value; }
        }
    }

    IEnumerable<Lamp> Lamps()
    {
        foreach (var owner in Scene.Objects)
        {
            for (int i=0; i<owner.Components.Count; i++)
            {
                var c=owner.Components[i];
                if (c is not (LocalLightComponent or LightComponent {Kind: not LightKind.Directional})) continue;
                var group=(c as LocalLightComponent)?.LightGroup?.Trim();
                if (string.IsNullOrEmpty(group)) group=owner.Parent?.Name;
                int split=owner.Name.IndexOfAny(['·','/','｜']);
                if (string.IsNullOrWhiteSpace(group)) group=split>0 ? owner.Name[..split].Trim() : "未分组";
                yield return new(InspectorKey(owner),i,group,owner,c);
            }
        }
    }

    internal object DirectorStatus(string message="")
    {
        var lamps=Lamps().Select(l => new
        {
            key=l.Key, slot=l.Slot, name=l.Node.Name, group=l.Group, kind=l.Kind, enabled=l.Value.Enabled,
            active=l.Node.ActiveInHierarchy, intensity=l.Intensity, shadows=l.Shadows,channels=l.Channels,
            faces=l.Shadows && l.Value.Enabled && l.Node.ActiveInHierarchy ? (l.Kind=="点光" ? 6 : 1) : 0
        }).ToArray();
        string[] names=["道路","河流","围栏","巡逻"];
        var paths=Scene.Objects.Where(o=>o.Get<WorldKitComponent>()!=null)
            .SelectMany(o=>o.Get<WorldKitComponent>()!.Plan.Lines.Select((line,i)=>
                new { key=InspectorKey(o), index=i, title=$"{o.Name} · {i+1} {names[(int)line.Kind]}" })).ToArray();
        // Resolve all saved identities once, including when thousands of instances
        // are visible. Ambiguous IDs must not attach a rule to the wrong object.
        var ids=Scene.Objects.Where(o=>o.CollaborationId!=Guid.Empty).GroupBy(o=>o.CollaborationId)
            .Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single());
        var rules=Scene.Direction.Scatter.Select(r=>(Rule:r,Node:ids.GetValueOrDefault(r.Group)))
            .Where(p=>p.Node!=null).Select(p=>new{
                key=InspectorKey(p.Node!), title=p.Node!.Name, seed=p.Rule.Seed, count=p.Rule.Instances.Length,
                members=p.Rule.Instances.Select(i=>(Item:i,Node:ids.GetValueOrDefault(i.Id)))
                    .Where(o=>o.Node?.Parent==p.Node).Select(o=>new{key=InspectorKey(o.Node!),locked=o.Item.Locked})
            });
        var shots=Scene.Direction.Shots.Select(k=>new{seconds=k.Seconds,
            title=$"{k.Seconds:0.###}s · {ids.GetValueOrDefault(k.Camera)?.Name ?? "机位丢失"}",
            lens=$"{k.FocalLength:0.#} mm  f/{k.FStop:0.#}  {(k.FocusTarget==Guid.Empty ? $"{k.FocusDistance:0.##} m" : ids.GetValueOrDefault(k.FocusTarget)?.Name ?? "目标丢失")}  EV {k.Exposure:+0.#;-0.#;0} · {(k.Blend>0?$"过渡 {k.Blend:0.##}s":"直切/曲线")}"});
        var jobs=Scene.Direction.Jobs.Select(j=>$"{j.Start}–{j.End} 帧 · {j.Width}×{j.Height} · {j.Fps} fps · {j.Samples}×");
        return new { kind="directorState", revision, lamps, paths, sun=Scene.SunIntensity, message,
            variants=Scene.Direction.Variants.Select(v=>v.Name),shots,jobs,rules,renderStatus,
            rendering=renderTask is {IsCompleted:false},
            solo=beforeSolo!=null, looks=looks.Select(l=>l?.Stamp ?? "").ToArray() };
    }

    internal (bool Changed,string Message) DirectScene(JsonElement data)
    {
        string action=data.GetProperty("action").GetString() ?? "";
        if (action=="refresh") return (false,"");
        if (data.GetProperty("revision").GetInt64()!=revision)
            throw new InvalidOperationException("场景已更改，请刷新布景面板。");
        int Slot() => data.GetProperty("slot").GetInt32() switch
        {
            0 => 0, 1 => 1, _ => throw new InvalidDataException("请选择布景 A 或 B。")
        };
        if(action=="compareVariant") return (false,LevelVariants.Compare(Scene,data.GetProperty("name").GetString()!).ToString());
        if(action=="renderShots") return (false,RunShots());
        if(action=="cancelShots") {renderCancel?.Cancel();return (false,"已请求取消输出");}
        if(action=="affected")
        {
            var lamp=Lamps().Single(l=>l.Key==data.GetProperty("key").GetInt64() && l.Slot==data.GetProperty("slot").GetInt32());
            var nodes=Scene.Objects.Where(n=>n.Meshes.Count>0 && n.ActiveInHierarchy &&
                n.GetComponent<MeshRendererComponent>() is not {Enabled:false} &&
                ((n.Get<MeshRendererComponent>()?.LightingChannels ?? 1)&lamp.Channels)!=0)
                .Where(n=>{var bounds=Scene.BoundsOf(n);return Vector3.Distance(bounds.Center,lamp.Node.WorldPosition)<=bounds.Radius+lamp.Range;})
                .Select(n=>n.Name).ToArray();
            return (false,$"通道与范围候选 {nodes.Length}（未剔除遮挡与锥角） "+string.Join("、",nodes.Take(15))+(nodes.Length>15?"…":""));
        }
        if (action=="capture")
        {
            int slot=Slot();
            looks[slot]=new(DateTime.Now.ToString("HH:mm:ss"),Scene.SunIntensity,Scene.Shadows,
                Scene.Objects.ToDictionary(ViewId,o=>o.Clone()));
            return (false,"已记录布景 "+(slot==0?"A":"B"));
        }
        var before=Capture(true);
        var held=beforeSolo;
        try
        {
            string result=action switch
            {
                "restore" => RestoreLook(looks[Slot()] ?? throw new InvalidOperationException("请先记录布景。"),
                    data.GetProperty("scope").GetString()!),
                "scatter" => ScatterObjects(data),
                "regenerate" or "lockInstance" => UpdateScatter(data),
                "saveVariant" or "applyVariant" or "deleteVariant" or "shotKey" or "deleteShot" or "queueShot" or "deleteJob"
                    => EditDirection(action,data),
                "sunDown" or "sunUp" => AdjustSun(action=="sunUp"),
                _ => MixLights(action,data)
            };
            Commit(before);
            return (true,result);
        }
        catch
        {
            beforeSolo=held;
            Restore(before);
            throw;
        }
    }

    string EditDirection(string action,JsonElement data)
    {
        var d=Scene.Direction;
        string Name()=>data.GetProperty("name").GetString()!;
        int Index()=>data.GetProperty("index").GetInt32();
        switch(action)
        {
            case "saveVariant":
                if(data.TryGetProperty("slot",out var slot))
                {
                    var look=looks[slot.GetInt32()] ?? throw new InvalidOperationException("请先记录快照。");
                    LevelVariants.Save(Scene,Name(),look.Sun,look.Shadows,n=>look.Nodes.GetValueOrDefault(ViewId(n)));
                }
                else LevelVariants.Save(Scene,Name());
                return "已加入命名变体，保存场景后可跨会话使用";
            case "applyVariant":
                beforeSolo=null;
                return LevelVariants.Apply(Scene,Name()).ToString();
            case "deleteVariant":
                LevelVariants.Remove(Scene,Name());
                return "已移除变体";
            case "shotKey":
                ShotTrack.Key(Scene,Object,data.GetProperty("seconds").GetSingle(),data.GetProperty("blend").GetSingle());
                return "已记录所选摄像机与镜头参数";
            case "deleteShot":
                Scene.Direction=d with {Shots=d.Shots.RemoveAt(Index())};return "已移除镜头关键帧";
            case "queueShot":
                var job=data.GetProperty("job").Deserialize<ShotJob>() ?? throw new InvalidDataException("输出任务无效。");
                job.Validate();
                if(d.Jobs.Length>=128)throw new InvalidOperationException("输出队列最多 128 项。");
                Scene.Direction=d with {Jobs=d.Jobs.Add(job)};return "已加入输出队列";
            case "deleteJob":
                Scene.Direction=d with {Jobs=d.Jobs.RemoveAt(Index())};return "已移除输出任务";
            default:throw new InvalidOperationException("未知布景操作。");
        }
    }

    string AdjustSun(bool up)
    {
        Scene.SunIntensity=up ? Math.Min(100000,Math.Max(.01f,Scene.SunIntensity*1.25f)) : Scene.SunIntensity*.8f;
        return $"主光强度 {Scene.SunIntensity:0.###}";
    }

    string MixLights(string action, JsonElement data)
    {
        var lamps=Lamps().ToArray();
        if (action=="unsolo")
        {
            if (beforeSolo==null) throw new InvalidOperationException("没有独显前的记录。");
            foreach (var lamp in lamps)
                if (beforeSolo.TryGetValue(lamp.Id,out var enabled)) lamp.Value.Enabled=enabled;
            beforeSolo=null;
            return "已恢复独显前的灯光开关";
        }
        var ids=data.GetProperty("targets").EnumerateArray()
            .Select(item=>(item[0].GetInt64(),item[1].GetInt32())).ToHashSet();
        var targets=lamps.Where(l=>ids.Contains((l.Key,l.Slot))).ToArray();
        if (targets.Length==0 || targets.Length!=ids.Count) throw new InvalidOperationException("请选择当前场景中的灯光。");
        if (action=="solo")
        {
            beforeSolo??=lamps.ToDictionary(l=>l.Id,l=>l.Value.Enabled);
            foreach (var l in lamps) l.Value.Enabled=ids.Contains((l.Key,l.Slot));
        }
        else foreach (var lamp in targets)
        {
            switch (action)
            {
                case "enable": lamp.Value.Enabled=true; break;
                case "disable": lamp.Value.Enabled=false; break;
                case "shadowOn": lamp.Shadows=true; break;
                case "shadowOff": lamp.Shadows=false; break;
                case "dim": lamp.Intensity*=.8f; break;
                case "brighten": lamp.Intensity=Math.Max(.01f,lamp.Intensity*1.25f); break;
                default: throw new InvalidDataException("未知的灯光操作。");
            }
            if (!float.IsFinite(lamp.Intensity)) throw new InvalidDataException("灯光强度超出范围。");
        }
        return $"已调整 {targets.Length} 盏局部灯";
    }

    static string? LookScope(Component c) => c switch
    {
        LocalLightComponent or LightComponent or RadianceComponent or LightVolumeComponent => "lights",
        CineCameraComponent or CameraProjectionComponent or CameraComponent or CameraFollowComponent or ThirdPersonCameraComponent => "camera",
        PostProcessVolumeComponent or EnvironmentComponent or SkyAtmosphereComponent or ClimateComponent or
            WeatherDirectorComponent or WindZoneComponent or AirFlowComponent or LocalFogVolumeComponent => "weather",
        LayeredMaterialComponent or MeshRendererComponent => "materials",
        _ => null
    };

    string RestoreLook(Look look,string scope)
    {
        if (scope is not ("lights" or "camera" or "weather" or "materials" or "all"))
            throw new InvalidDataException("未知的布景范围。");
        bool Want(string kind) => scope=="all" || scope==kind;
        if (Want("lights"))
        {
            Scene.SunIntensity=look.Sun;
            Scene.Shadows=look.Shadows;
            beforeSolo=null;
        }
        int changed=0;
        foreach (var node in Scene.Objects)
        {
            if (!look.Nodes.TryGetValue(ViewId(node),out var saved)) continue;
            bool moved=Want("camera") && saved.Source==World.Camera || Want("lights") && saved.Source==World.Light;
            if (Want("materials") && node.Meshes.Count>0 && node.Meshes.Count==saved.Meshes.Count)
            {
                node.Tint=saved.Tint;
                node.Roughness=saved.Roughness;
                node.Metallic=saved.Metallic;
                node.MaterialId=saved.MaterialId;
                node.MaterialSlots=saved.MaterialSlots.ToDictionary(k=>k.Key,v=>v.Value.Clone());
                changed++;
            }
            // Preserve geometry, scene edits, unrelated additions and component identity.
            for(int i=0;i<node.Components.Count;i++)
            {
                var current=node.Components[i];
                var kind=LookScope(current);
                if (kind==null || !Want(kind)) continue;
                int n=node.Components.Take(i).Count(c=>c.GetType()==current.GetType());
                var original=saved.Components.Where(c=>c.GetType()==current.GetType()).Skip(n).FirstOrDefault();
                if (original==null) continue;
                var fresh=original.Clone();
                fresh.ScriptId=current.ScriptId;
                fresh.CollaborationId=current.CollaborationId;
                fresh.PrefabComponentId=current.PrefabComponentId;
                node.Components[i]=fresh;
                if (fresh is PostProcessVolumeComponent)
                {
                    if (saved.AssetLinks.TryGetValue(".cgvolume",out var profile)) node.AssetLinks[".cgvolume"]=profile;
                    else node.AssetLinks.Remove(".cgvolume");
                }
                changed++;
                if (current is not (LayeredMaterialComponent or MeshRendererComponent or RadianceComponent or EnvironmentComponent or ClimateComponent or
                    WeatherDirectorComponent or SkyAtmosphereComponent) &&
                    !(current is PostProcessVolumeComponent && (node.Get<CameraComponent>()!=null || node.Source==World.Camera)))
                    moved=true;
            }
            if (!moved) continue;
            node.Position=saved.Position;
            node.LocalRotation=saved.LocalRotation;
            node.Scale=saved.Scale;
        }
        return $"已恢复 {changed} 项布景设置";
    }
}
