using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.Runtime;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    const int RegionSize=32;
    HashSet<Cell>? loadedRegions;
    readonly HashSet<Cell> pinnedRegions=[];
    readonly HashSet<int> mutedLayers=[];
    internal bool RegionActive=>loadedRegions!=null || mutedLayers.Count>0;
    internal void ClearRegions(){loadedRegions=null; pinnedRegions.Clear(); mutedLayers.Clear();}
    static Cell Region(GameObject obj)
    {
        while(obj.Parent!=null) obj=obj.Parent;
        return Cell.At(obj.WorldPosition,RegionSize);
    }
    internal bool RegionHides(GameObject obj) =>
        mutedLayers.Contains(obj.Layer) || loadedRegions!=null && !loadedRegions.Contains(Region(obj));
    EditorPage RegionPage(FlyCamera camera)
    {
        var objects=Scene.Objects.GroupBy(Region).ToDictionary(g=>g.Key,g=>g.ToArray());
        var map=new RegionMap(objects.Keys);
        map.Pins.UnionWith(pinnedRegions.Where(objects.ContainsKey));
        map.Set(loadedRegions?.AsEnumerable() ?? objects.Keys);
        var muted=mutedLayers.ToHashSet();
        var status=Text("",Accent,14,true);
        var picked=Text("",Fg,13);
        var legend=Text("蓝色  显示      绿色  常驻      灰色  隐藏      金框  选中",Soft);
        var list=new StackPanel{Width=270};
        var move=new CheckBox{Content="应用后聚焦选中区域",Foreground=B(Fg),Margin=new Thickness(8)};
        var stats=Text("",Fg,12);
        stats.TextWrapping=TextWrapping.Wrap;
        void Refresh()
        {
            var shown=map.Loaded.Where(objects.ContainsKey).SelectMany(c=>objects[c]).Where(o=>!muted.Contains(o.Layer)).ToArray();
            long bytes=shown.SelectMany(o=>o.Meshes).Distinct().Sum(m=>
                (long)m.Vertices.Length*System.Runtime.InteropServices.Marshal.SizeOf<Vertex>()+m.Indices.LongLength*4+(m.BaseColorBgra?.LongLength??0));
            status.Text=$"显示 {map.Loaded.Count} / {objects.Count} 区    ·    {shown.Length} 个对象    ·    网格与底色约 {bytes/1048576.0:0.0} MiB";
            picked.Text=$"选中 {map.Selection.Count}    常驻 {map.Pins.Count}";
            stats.Text=string.Join("\n",map.Selection.OrderBy(c=>c.X).ThenBy(c=>c.Z).Take(14)
                .Select(c=>$"   X {c.X,4}    Z {c.Z,4}       {objects[c].Length} 个对象"));
        }
        list.Children.Add(Text("对象图层",Fg,14,true).Margin(8));
        foreach(var group in Scene.Objects.GroupBy(o=>o.Layer).OrderBy(g=>g.Key))
        {
            var layer=group.Key;
            var option=new CheckBox{Content=$"图层 {layer}    ·    {group.Count()} 个对象",IsChecked=!muted.Contains(layer),
                Foreground=B(Fg),Margin=new Thickness(8)};
            option.Click+=(_,_)=>{if(option.IsChecked==true) muted.Remove(layer);else muted.Add(layer); Refresh();};
            list.Children.Add(option);
        }
        list.Children.Add(move); list.Children.Add(picked.Margin(8)); list.Children.Add(stats);
        map.SelectionChanged=map.Changed=Refresh;
        Refresh();
        var bar=new WrapPanel();
        foreach(var (title,op) in new[]{("显示","load"),("隐藏","unload"),("仅显示所选","only"),("固定常驻","pin"),("取消常驻","unpin"),("全部显示","all")})
            bar.Children.Add(Btn(title,"应用到地图所选区域",()=>map.Action(op),86).Margin(2,5));
        var content=Below(status.Margin(12,7),Below(Box(bar.Margin(8,2),"#282B30"),Below(legend.Margin(12,9),
            Docked(null,Box(Scroll(list),"#24272B"),map))));
        return new EditorPage(Box(Below(Text("32 米网格    拖动框选  ·  Ctrl 多选    仅过滤编辑视口，主场景和运行内容始终完整",Soft).Margin(12,10,12,0),content),"#1B1D20"),
            ()=>false,_=>{
                pinnedRegions.Clear(); pinnedRegions.UnionWith(map.Pins);
                mutedLayers.Clear();mutedLayers.UnionWith(muted);
                loadedRegions=map.Loaded.Count==objects.Count ? null : map.Loaded.ToHashSet();
                if(move.IsChecked==true && map.Selection.Count>0)
                {
                    var target=map.Selection.First();
                    camera.Look(0,-.83f);
                    camera.Position=new System.Numerics.Vector3((target.X+.5f)*RegionSize,0,(target.Z+.5f)*RegionSize)-camera.Forward*52;
                }
            });
    }
}
