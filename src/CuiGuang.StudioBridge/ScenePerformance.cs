using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.Rendering;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckPerformanceInspection()
    {
        var doc=new StudioDocument();
        doc.Open("",true);
        var cube=World.Primitive("立方体");
        var source=cube.Meshes[0];
        cube.Meshes[0]=new Mesh(source.Vertices,Enumerable.Repeat(source.Indices,30).SelectMany(a=>a).ToArray(),source.Material);
        doc.Scene.AddObject(cube);
        var report=doc.InspectPerformance();
        var row=report.findings.Single(f=>f.lod);
        var request=JsonSerializer.SerializeToElement(new{row.id,row.key,report.revision});
        doc.AddInspectedLod(request,new FlyCamera());
        if(doc.Object.Get<LodGroupComponent>()==null) throw new InvalidDataException("Missing LOD");
        try { doc.AddInspectedLod(request,new FlyCamera()); throw new InvalidDataException("Stale audit accepted"); }
        catch(InvalidOperationException) {}
        doc.History(false);
        if(doc.Scene.Objects[row.id].Get<LodGroupComponent>()!=null) throw new InvalidDataException("Undo LOD");
        Console.WriteLine("PASS  Scene performance inspection / LOD / stale targets / undo");
    }
}

internal sealed partial class StudioDocument
{
    internal sealed record Finding(int id,long key,string name,string group,string detail,bool lod=false);
    internal sealed record Inspection(string kind,long revision,string summary,Finding[] findings);

    // A command-line check must not open a project database, sync scripts or update recent scenes.
    internal static Inspection InspectFile(string path)
    {
        if (!string.Equals(Path.GetExtension(path),".cgs",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择 .cgs 场景文件。");
        return new StudioDocument { Scene=SceneFile.Load(Path.GetFullPath(path)) }.InspectPerformance();
    }

    // Read metadata only. Mesh.Vertices can deform an animated mesh and TextureMap.Bgra
    // can decompress an entire mip chain just to display its dimensions.
    internal Inspection InspectPerformance()
    {
        var rows=new List<(int priority,long cost,Finding finding)>();
        var textures=new HashSet<object>(ReferenceEqualityComparer.Instance);
        var shared=new Dictionary<Mesh,(int id, MaterialSlot? slot, int count, int changed)>();
        long triangles=0, textureBytes=0;
        int lights=0, faces=0, agents=0, active=0, animated=0;
        for(int i=0;i<Scene.Objects.Count;i++)
        {
            var node=Scene.Objects[i];
            if (!node.ActiveInHierarchy) continue;
            active++;
            long localBytes=0;
            var local=new HashSet<object>(ReferenceEqualityComparer.Instance);
            void AddTexture(object? data,long size)
            {
                if (data==null || !local.Add(data)) return;
                localBytes+=size;
                if(textures.Add(data)) textureBytes+=size;
            }
            void Map(TextureMap? map)
            {
                if (map!=null) AddTexture(map.Pixels ?? (object)map,map.StoredByteCount);
            }
            void Row(int priority,long cost,string group,string detail,bool lod=false) =>
                rows.Add((priority,cost,new(i,InspectorKey(node),node.Name,group,detail,lod)));
            var animator=node.Get<AnimatorComponent>();
            var level=node.GetComponent<LodGroupComponent>();
            long tris=0;
            for(int j=0;j<node.Meshes.Count;j++)
            {
                var mesh=node.Meshes[j];
                tris+=mesh.Indices.Length/3;
                AddTexture(mesh.BaseColorBgra,mesh.BaseColorBgra?.LongLength??0);
                var slot=node.MaterialSlots.GetValueOrDefault(j);
                Map(slot?.Albedo); Map(slot?.Normal); Map(slot?.Orm); Map(slot?.EmissionMap); Map(slot?.Finish?.Height);
                if (!shared.TryGetValue(mesh,out var first)) shared.Add(mesh,(i,slot,1,0));
                else
                {
                    var a=first.slot;
                    bool different=a?.Albedo!=slot?.Albedo || a?.Normal!=slot?.Normal || a?.Orm!=slot?.Orm ||
                        a?.EmissionMap!=slot?.EmissionMap || a?.Shader!=slot?.Shader ||
                        a?.Roughness!=slot?.Roughness || a?.Metallic!=slot?.Metallic || a?.AlphaMode!=slot?.AlphaMode ||
                        a?.Tiling!=slot?.Tiling || a?.Offset!=slot?.Offset || a?.Emission!=slot?.Emission ||
                        a?.Finish!=slot?.Finish || a?.DoubleSided!=slot?.DoubleSided || a?.Toon!=slot?.Toon ||
                        a?.Surface!=slot?.Surface || a?.UseSecondaryUV!=slot?.UseSecondaryUV ||
                        a?.NormalStrength!=slot?.NormalStrength || a?.AlphaCutoff!=slot?.AlphaCutoff;
                    shared[mesh]=(first.id,a,first.count+1,first.changed+(different?1:0));
                }
            }
            triangles+=tris;
            if(tris>0)
            {
                bool allow=level==null && animator==null && node.Meshes.Any(m=>m.Indices.Length>=900) &&
                    node.Get<WaterFlowComponent>()==null;
                var state=level==null ? "无 LOD" : !level.Enabled ? "LOD 已停用" :
                    level.VirtualGeometry ? "虚拟几何" : $"LOD {level.MediumDistance:g} / {level.FarDistance:g} m";
                Row(0,tris,"几何",$"{tris:N0} 三角形 · {node.Meshes.Count} 个子网格 · {state}",allow);
                if(node.Meshes.Count>8) Row(1,node.Meshes.Count,"材质",$"{node.Meshes.Count} 个子网格，检查材质槽和可合并的网格");
            }
            if(animator!=null)
            {
                animated++;
                string rate=animator.FullRatePose ? "已强制全速姿态" : level is {Enabled:true} ?
                    $"可降频 · {level.MediumDistance:g} m 后 24 Hz，{level.FarDistance:g} m 后 12 Hz，约束可能要求全速" :
                    "无距离降频，检查 LOD 与骨骼约束";
                Row(2,tris,"动画",$"{node.Meshes.Sum(m=>(long)m.VertexCount):N0} 顶点 · {rate}");
            }
            foreach(var c in node.Components)
            {
                if(!c.Enabled) continue;
                switch(c)
                {
                    case LocalLightComponent l:
                        if (l is SpotLightComponent spot) Map(spot.Cookie);
                        Light(l.CastShadows,l is PointLightComponent); break;
                    case LightComponent l when l.Kind!=LightKind.Directional:
                        Map(l.Cookie); Light(l.CastShadows,l.Kind==LightKind.Point); break;
                    case EnvironmentComponent env: Map(env.Panorama); break;
                    case NavAgentComponent: agents++; break;
                    case ParticlesComponent fx:
                        float count=fx.Rate*fx.Lifetime;
                        if(fx.Graph==null && float.IsFinite(count) && count>0)
                            Row(3,(long)count,"粒子",$"基础发射器稳定时约 {count:N0} 粒子，检查发射率和寿命");
                        else if(fx.Graph!=null) Row(3,0,"粒子","粒子图，检查发射器层数和拖尾");
                        break;
                }
            }
            void Light(bool shadow,bool point)
            {
                lights++;
                if (!shadow) return;
                int cost=point ? 6 : 1;
                faces+=cost;
                Row(4,cost,"阴影",$"请求 {cost} 个局部阴影面，检查范围和投影开关");
            }
            if(localBytes>0) Row(5,localBytes,"贴图",$"{localBytes/1048576d:N2} MiB · {local.Count} 份贴图数据，检查分辨率和压缩");
        }
        foreach (var (id,_,count,changed) in shared.Values)
            if(changed>0)
            {
                var node=Scene.Objects[id];
                rows.Add((6,changed,new(id,InspectorKey(node),node.Name,"合批",
                    $"同网格 {count} 处引用中有 {changed} 处贴图或材质参数不同，可能拆批")));
            }
        string summary=$"激活 {active} · 源三角形 {triangles:N0} · 贴图去重 {textureBytes/1048576d:N2} MiB · 动画 {animated} · 导航 {agents} · 局部灯 {lights} · 请求阴影面 {faces} / {Renderer.MaxLocalShadowFaces}";
        return new("scenePerformance",revision,summary,rows.GroupBy(x=>x.priority).OrderBy(g=>g.Key)
            .SelectMany(g=>g.OrderByDescending(x=>x.cost).Take(10)).Select(x=>x.finding).ToArray());
    }

    internal void AddInspectedLod(JsonElement data,FlyCamera camera)
    {
        int index=data.GetProperty("id").GetInt32();
        long key=data.GetProperty("key").GetInt64();
        if (data.GetProperty("revision").GetInt64()!=revision ||
            !InspectPerformance().findings.Any(f=>f.id==index && f.key==key && f.lod))
            throw new InvalidOperationException("场景或检查项已变化，请重新体检。");
        Change("addComponent",JsonSerializer.SerializeToElement(new {id=index,type="LODGroup"}),camera);
    }
}
