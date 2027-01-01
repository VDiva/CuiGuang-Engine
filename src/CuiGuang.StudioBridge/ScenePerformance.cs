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
        doc.History(true);
        if(doc.Scene.Objects[row.id].Get<LodGroupComponent>()==null) throw new InvalidDataException("Redo LOD");
        doc.History(false);
        for(int i=0;i<12;i++) doc.Scene.AddObject(doc.Scene.Objects[row.id].Clone());
        var winners=doc.InspectPerformance().findings.Where(f=>f.lod).ToArray();
        if(winners.Length!=10 || winners[0].id!=row.id || !winners.Select(f=>f.id).SequenceEqual(winners.Select(f=>f.id).Order()))
            throw new InvalidDataException("Unstable inspection ranking");
        doc.Scene.Objects[row.id].Enabled=false;
        try { doc.AddInspectedLod(request,new FlyCamera()); throw new InvalidDataException("Disabled target accepted"); }
        catch(InvalidOperationException) {}
        Console.WriteLine("PASS  Scene performance inspection / ranking / LOD / stale targets / undo and redo");
        var scene=new Scene();
        for(int i=0;i<41;i++)
        {
            var node=new GameObject($"Agent {i}");
            node.Add(new NavAgentComponent());
            node.Add(new SpriteRendererComponent {Texture="a.png",NormalTexture="A.png"});
            scene.AddObject(node);
        }
        Renderer.AtlasStats[] cache=[new("a.png",128,128,65536,25,true,false,null)];
        var atlas=doc.Diagnostics(scene,"textures",0,null,cache).rows.Single();
        var refs=doc.Diagnostics(scene,"references",100,atlas.address,cache);
        if(atlas.address!="a.png" || refs.page!=1 || refs.pages!=2 || refs.rows.Single().id!=40)
            throw new InvalidDataException("Atlas diagnostics or duplicate references");
        var agent=doc.Diagnostics(scene,"navigation",1,null,[]).rows.Single();
        if(doc.ResolveAgent(scene,40,agent.key!.Value)!=scene.Objects[40]) throw new InvalidDataException("Invalid nav identity");
        try { doc.ResolveAgent(scene,39,agent.key.Value); throw new InvalidDataException("Stale agent accepted"); }
        catch(InvalidOperationException) {}
        Console.WriteLine("PASS  Atlas references / navigation diagnostics / pagination and stale agents");
    }
}

internal sealed partial class StudioDocument
{
    internal sealed record Finding(int id,long key,string name,string group,string detail,bool lod=false);
    internal sealed record Inspection(string kind,long revision,string summary,Finding[] findings);
    enum Category { Geometry, Materials, Animation, Particles, Shadows, Textures, Batching }
    readonly record struct Candidate(int Id,long Cost,int Count=0,float Rate=0);

    static bool CanAddLod(GameObject node) => node.ActiveInHierarchy && node.GetComponent<LodGroupComponent>()==null &&
        node.Get<AnimatorComponent>()==null && node.Get<WaterFlowComponent>()==null && node.Meshes.Any(m=>m.Indices.Length>=900);

    Finding Describe(Category group,Candidate item)
    {
        var node=Scene.Objects[item.Id];
        var level=node.GetComponent<LodGroupComponent>();
        Finding Row(string label,string detail,bool lod=false) =>
            new(item.Id,InspectorKey(node),node.Name,label,detail,lod);
        switch(group)
        {
            case Category.Geometry:
                var state=level==null ? "无 LOD" : !level.Enabled ? "LOD 已停用" :
                    level.VirtualGeometry ? "虚拟几何" : $"LOD {level.MediumDistance:g} / {level.FarDistance:g} m";
                return Row("几何",$"{item.Cost:N0} 三角形 · {node.Meshes.Count} 个子网格 · {state}",CanAddLod(node));
            case Category.Materials:
                return Row("材质",$"{item.Cost} 个子网格，检查材质槽和可合并的网格");
            case Category.Animation:
                string rate=node.Get<AnimatorComponent>()!.FullRatePose ? "已强制全速姿态" : level is {Enabled:true} ?
                    $"可降频 · {level.MediumDistance:g} m 后 24 Hz，{level.FarDistance:g} m 后 12 Hz，约束可能要求全速" :
                    "无距离降频，检查 LOD 与骨骼约束";
                return Row("动画",$"{node.Meshes.Sum(m=>(long)m.VertexCount):N0} 顶点 · {rate}");
            case Category.Particles:
                return Row("粒子",item.Rate>0 ? $"基础发射器稳定时约 {item.Rate:N0} 粒子，检查发射率和寿命" :
                    "粒子图，检查发射器层数和拖尾");
            case Category.Shadows:
                return Row("阴影",$"请求 {item.Cost} 个局部阴影面，检查范围和投影开关");
            case Category.Textures:
                return Row("贴图",$"{item.Cost/1048576d:N2} MiB · {item.Count} 份贴图数据，检查分辨率和压缩");
            case Category.Batching:
                return Row("合批",$"同网格 {item.Count} 处引用中有 {item.Cost} 处贴图或材质参数不同，可能拆批");
            default: throw new ArgumentOutOfRangeException(nameof(group));
        }
    }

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
        // Keep the first ten ties in scene order. Only winners need labels or view IDs.
        var rows=new List<Candidate>?[(int)Category.Batching+1];
        void Offer(Category group,Candidate item)
        {
            var best=rows[(int)group]??=new(10);
            if(best.Count==10)
            {
                if(item.Cost<=best[9].Cost) return;
                best.RemoveAt(9);
            }
            int pos=best.Count;
            while(pos>0 && best[pos-1].Cost<item.Cost) pos--;
            best.Insert(pos,item);
        }
        var textures=new HashSet<object>(ReferenceEqualityComparer.Instance);
        var local=new HashSet<object>(ReferenceEqualityComparer.Instance);
        var shared=new Dictionary<Mesh,(int id, MaterialSlot? slot, int count, int changed)>();
        long triangles=0, textureBytes=0;
        int lights=0, faces=0, agents=0, active=0, animated=0;
        for(int i=0;i<Scene.Objects.Count;i++)
        {
            var node=Scene.Objects[i];
            if (!node.ActiveInHierarchy) continue;
            active++;
            long localBytes=0;
            if(local.Count>0) local.Clear();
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
            var animator=node.Get<AnimatorComponent>();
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
                Offer(Category.Geometry,new(i,tris));
                if(node.Meshes.Count>8) Offer(Category.Materials,new(i,node.Meshes.Count));
            }
            if(animator!=null)
            {
                animated++;
                Offer(Category.Animation,new(i,tris));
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
                            Offer(Category.Particles,new(i,(long)count,Rate:count));
                        else if(fx.Graph!=null) Offer(Category.Particles,new(i,0));
                        break;
                }
            }
            void Light(bool shadow,bool point)
            {
                lights++;
                if (!shadow) return;
                int cost=point ? 6 : 1;
                faces+=cost;
                Offer(Category.Shadows,new(i,cost));
            }
            if(localBytes>0) Offer(Category.Textures,new(i,localBytes,local.Count));
        }
        foreach (var (id,_,count,changed) in shared.Values)
            if(changed>0) Offer(Category.Batching,new(id,changed,count));
        string summary=$"激活 {active} · 源三角形 {triangles:N0} · 贴图去重 {textureBytes/1048576d:N2} MiB · 动画 {animated} · 导航 {agents} · 局部灯 {lights} · 请求阴影面 {faces} / {Renderer.MaxLocalShadowFaces}";
        var findings=new List<Finding>();
        for(int group=0;group<rows.Length;group++)
            if(rows[group] is {} best)
                foreach(var item in best) findings.Add(Describe((Category)group,item));
        return new("scenePerformance",revision,summary,findings.ToArray());
    }

    internal void AddInspectedLod(JsonElement data,FlyCamera camera)
    {
        int index=data.GetProperty("id").GetInt32();
        long key=data.GetProperty("key").GetInt64();
        if (data.GetProperty("revision").GetInt64()!=revision ||
            (uint)index>=(uint)Scene.Objects.Count || InspectorKey(Scene.Objects[index])!=key || !CanAddLod(Scene.Objects[index]))
            throw new InvalidOperationException("场景或检查项已变化，请重新体检。");
        Change("addComponent",JsonSerializer.SerializeToElement(new {id=index,type="LODGroup"}),camera);
    }
}
