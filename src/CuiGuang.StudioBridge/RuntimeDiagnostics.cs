using CuiGuang.Core;
using CuiGuang.Rendering;
using CuiGuang.Runtime;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    internal sealed record DiagnosticRow(string title,int? id=null,long? key=null,string? address=null,bool pinned=false);
    internal sealed record DiagnosticPage(string kind,string section,int page,int pages,string? address,
        string summary,DiagnosticRow[] rows);

    // A script can change textures or rig slots without bumping the editor
    // revision. Compare the live reference stream on every request, but only
    // regroup and sort when names, owners or the byte ranking have changed.
    sealed class TextureCatalog
    {
        readonly List<(int Owner,string Address)> uses=[];
        readonly Dictionary<string,(int Last,int Count)> counts = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string,Renderer.AtlasStats> Cache = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<(string Name,long Bytes,int Count)> Rows=[];
        int cursor;
        bool changed;

        public readonly Dictionary<string,string> Aliases = new(StringComparer.OrdinalIgnoreCase);

        public void Begin(Renderer.AtlasStats[] stats)
        {
            cursor=0;
            changed=false;
            Aliases.Clear();
            foreach (var s in stats)
                if (s.Aliases != null)
                    foreach (var alias in s.Aliases) Aliases[alias] = s.Address;
        }
        public void Visit(int id,string name)
        {
            if(cursor==uses.Count) { uses.Add((id,name)); changed=true; }
            else if(uses[cursor]!=(id,name)) { uses[cursor]=(id,name); changed=true; }
            cursor++;
        }

        public void Finish(Renderer.AtlasStats[] stats)
        {
            if(cursor<uses.Count) { uses.RemoveRange(cursor,uses.Count-cursor); changed=true; }
            if(!changed && Cache.Count==stats.Length)
            {
                // Recency order and visibility can change every frame.
                foreach(var s in stats)
                {
                    if(!Cache.TryGetValue(s.Address,out var prior) || s.Address!=prior.Address || s.Bytes!=prior.Bytes)
                    { changed=true; break; }
                    Cache[s.Address]=s;
                }
                if(!changed) return;
            }
            Cache.Clear();
            counts.Clear();
            Rows.Clear();
            foreach(var (owner,name) in uses)
            {
                if(!counts.TryGetValue(name,out var current)) counts[name]=(owner,1);
                else if(current.Last!=owner) counts[name]=(owner,current.Count+1);
            }
            foreach(var s in stats)
            {
                Cache.Add(s.Address,s);
                counts.Remove(s.Address,out var used);
                Rows.Add((s.Address,s.Bytes,used.Count));
            }
            foreach(var (name,used) in counts) Rows.Add((name,0,used.Count));
            Rows.Sort(static (a,b)=>a.Bytes==b.Bytes
                ? StringComparer.OrdinalIgnoreCase.Compare(a.Name,b.Name) : b.Bytes.CompareTo(a.Bytes));
        }
    }

    TextureCatalog? textures;
    internal void EndDiagnostics() => textures=null;

    public GameObject ResolveAgent(Scene scene,int id,long key)
    {
        if((uint)id>=(uint)scene.Objects.Count || InspectorKey(scene.Objects[id])!=key ||
            scene.Objects[id].Get<NavAgentComponent>()==null || !scene.Objects[id].ActiveInHierarchy)
            throw new InvalidOperationException("角色已变化或停用，请刷新导航列表。");
        return scene.Objects[id];
    }

    static string Reason(NavPlanReason reason) => reason switch
    {
        NavPlanReason.Initial=>"初次规划", NavPlanReason.Periodic=>"定时更新",
        NavPlanReason.Blocked=>"路径受阻", NavPlanReason.TargetMoved=>"目标移动",
        NavPlanReason.Retry=>"重新尝试", NavPlanReason.SettingsChanged=>"参数改变",
        _=>"尚未规划"
    };

    // Built on explicit request only. No scene scans for diagnostics in FrameHistory.
    internal DiagnosticPage Diagnostics(Scene scene,string section,int page,string? address,
        Renderer.AtlasStats[] stats,GameObject? tracked=null)
    {
        const int size=40;
        int pages=1;
        IEnumerable<T> Slice<T>(IList<T> items)
        {
            pages=Math.Max(1,(items.Count+size-1)/size);
            page=Math.Clamp(page,0,pages-1);
            return items.Skip(page*size).Take(size);
        }
        DiagnosticPage Result(string text,IEnumerable<DiagnosticRow> rows) =>
            new("runtimeDiagnostics",section,page,pages,address,text,rows.ToArray());

        if(section=="navigation")
        {
            List<int> agents=[];
            int blocked=0, queued=0, longest=0;
            for(int i=0;i<scene.Objects.Count;i++)
            {
                var owner=scene.Objects[i];
                if(owner.Get<NavAgentComponent>() is not {} nav || !owner.ActiveInHierarchy) continue;
                agents.Add(i);
                if(nav.IsBlocked) blocked++;
                if(nav.DeferredPlanSteps>0) queued++;
                longest=Math.Max(longest,nav.DeferredPlanSteps);
            }
            return Result($"活跃角色 {agents.Count} · 当前受阻 {blocked} · 等待重算 {queued} · 最长等待 {longest} 步    绿线为剩余路径，红叉为上次受阻位置。列表按刷新时刻统计。",
                Slice(agents).Select(id=>
                {
                    var owner=scene.Objects[id];
                    var nav=owner.Get<NavAgentComponent>()!;
                    string hit=nav.LastBlockedPosition is {} at ? $" · 上次受阻 ({at.X:F2}, {at.Y:F2}, {at.Z:F2})" : "";
                    string state=nav.IsBlocked ? "受阻 · " : "";
                    if(nav.DeferredPlanSteps>0) state+=$"等待重算 {nav.DeferredPlanSteps} 步 · ";
                    else if(nav.LastPlanDelaySteps>0) state+=$"上次等待 {nav.LastPlanDelaySteps} 步 · ";
                    return new DiagnosticRow($"{owner.Name} → {nav.Target}    {state}{Reason(nav.LastPlanReason)} · 规划 {nav.PlanCount} 次 · 受阻 {nav.BlockCount} 次 · 剩余 {nav.RemainingPathCount} 点 · 上次搜索 {nav.LastExpandedNodes} 节点{hit}",
                        id,InspectorKey(owner),pinned:owner==tracked);
                }));
        }
        if(section is not ("textures" or "references")) throw new InvalidOperationException("未知诊断类别。");
        // Atlas stats use forward slashes. Keep a script's original path intact
        // while grouping its references under the same key as the renderer.
        // Include inactive owners and assets that have not yet entered the view.
        var catalog = section=="textures" ? textures ??= new() : null;
        catalog?.Begin(stats);
        // Reference requests follow a texture page and carry no renderer stats.
        // Use that page's binding, then resolve never-rendered owners lazily.
        AssetIndex? index = null;
        Dictionary<string,string>? extra = null;
        string Resolve(string raw)
        {
            var name = raw.Replace('\\','/');
            if (name.StartsWith(AssetIndex.Prefix,StringComparison.OrdinalIgnoreCase) && Path.HasExtension(name))
                return name;
            if (textures != null && textures.Aliases.TryGetValue(name,out var path)) return path;
            if (string.IsNullOrWhiteSpace(ProjectRoot)) return name;
            extra ??= new(StringComparer.OrdinalIgnoreCase);
            if (extra.TryGetValue(name,out var cached)) return cached;
            try
            {
                index ??= Resources.CurrentIndex is {} shared &&
                    string.Equals(shared.Root,ProjectRoot,StringComparison.OrdinalIgnoreCase)
                    ? shared : new AssetIndex(ProjectRoot);
                return extra[name] = index.Find(typeof(byte[]),name)?.Relative ?? name;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                or InvalidOperationException or InvalidDataException or OperationCanceledException)
            {
                return extra[name] = name;
            }
        }
        if (address != null) address=Resolve(address);
        List<int> matches=[];
        for(int i=0;i<scene.Objects.Count;i++)
        {
            void Add(string? name)
            {
                if(string.IsNullOrWhiteSpace(name)) return;
                name=Resolve(name);
                if(catalog!=null) catalog.Visit(i,name);
                else if((matches.Count==0 || matches[^1]!=i) && string.Equals(address,name,StringComparison.OrdinalIgnoreCase))
                    matches.Add(i);
            }
            foreach(var c in scene.Objects[i].Components)
                switch(c)
                {
                    case Graphic2DComponent g:
                        Add(g.Texture); Add(g.NormalTexture);
                        if(g is Skeleton2DComponent {LoadedSlots:{} slots})
                            foreach(var slot in slots) Add(slot.Texture);
                        break;
                    case TerrainRendererComponent t: Add(t.HeightMap); Add(t.Texture); Add(t.NormalTexture); break;
                    case DecalProjectorComponent d: Add(d.Texture); Add(d.NormalTexture); break;
                    case SpriteMaskComponent m: Add(m.Texture); break;
                    case SpotLightComponent s: Add(s.CookiePath); break;
                }
        }
        if(catalog==null)
        {
            return Result($"{address}    引用对象 {matches.Count} 个（含停用对象）",Slice(matches).Select(id=>
            {
                var owner=scene.Objects[id];
                return new DiagnosticRow($"#{id}    {owner.Name}    {(owner.ActiveInHierarchy ? "激活" : "停用")}",id,InspectorKey(owner));
            }));
        }
        catalog.Finish(stats);
        return Result($"图集 {catalog.Rows.Count} 项 · 缓存 {stats.Length} 项 · 本帧使用 {stats.Count(x=>x.Visible)} 项 · 解码数据 {stats.Sum(x=>x.Bytes)/1048576d:N2} MiB · 异常 {stats.Count(x=>x.Error!=null)} 项",
            Slice(catalog.Rows).Select(row=>
            {
                string name=row.Name;
                int count=row.Count;
                string detail="未缓存";
                if(catalog.Cache.TryGetValue(name,out var item))
                {
                    string state=item.Visible ? "本帧使用" : "本帧未用";
                    detail=$"{item.Bytes/1048576d:N2} MiB · {item.Width}×{item.Height} · {state} · 上次使用帧 {item.LastUsedFrame}";
                    if(item.Pending) detail+=" · 等待解码";
                    if(item.Error!=null) detail+=$" · {item.Error}";
                }
                return new DiagnosticRow($"{detail} · {count} 个引用对象    {name}",address:count>0 ? name : null);
            }));
    }
}
