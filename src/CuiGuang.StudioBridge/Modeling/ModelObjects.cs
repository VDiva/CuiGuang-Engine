using System.Numerics;
using System.Windows.Controls;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed record ObjectNode(int Id,int Parent,string Name,int Anchor,Vector3? Pivot=null);

internal sealed partial class ModelDocument
{
    public List<ObjectNode> Objects {get;set;}=[];
    // Bind the node to a vertex rather than a triangle number so reordering
    // triangles (e.g. a loop cut) does not detach names or parents.
    public int[][] ObjectParts()
    {
        var parts=Parts().Select(p=>p.ToArray()).ToArray();
        var byVertex=new Dictionary<int,ObjectNode>();
        foreach(var n in Objects)byVertex.TryAdd(n.Anchor,n);
        int next=Objects.Count==0?0:Objects.Max(n=>n.Id);
        var nodes=new List<ObjectNode>();
        for(int i=0;i<parts.Length;i++)
        {
            ObjectNode? node=null;
            foreach(int face in parts[i])
            {
                for(int k=0;k<3;k++)if(byVertex.TryGetValue(Indices[3*face+k],out node))break;
                if(node!=null)break;
            }
            nodes.Add(node??new(++next,0,"部件 "+next.ToString("00"),Indices[parts[i][0]*3]));
        }
        var known=nodes.Select(n=>n.Id).ToHashSet();
        Objects=nodes.Select(n=>known.Contains(n.Parent)?n:n with{Parent=0}).ToList();
        return parts;
    }
    public HashSet<int> Family(int id)
    {
        var children=Objects.ToLookup(n=>n.Parent,n=>n.Id);
        var set=new HashSet<int>{id};var queue=new Queue<int>();queue.Enqueue(id);
        while(queue.TryDequeue(out int current))
            foreach(int child in children[current])if(set.Add(child))queue.Enqueue(child);
        return set;
    }
    public void Reparent(int index,int parent)
    {
        if(Family(Objects[index].Id).Contains(parent))throw new InvalidOperationException("不能将对象挂到自身或子对象上。");
        Objects[index]=Objects[index] with{Parent=parent};
    }
    public void Separate(int[] faces)
    {
        var chosen=faces.ToHashSet();
        var common=Corners(faces);
        common.IntersectWith(Corners(Enumerable.Range(0,FaceCount).Where(f=>!chosen.Contains(f)).ToArray()));
        if(common.Count==0)throw new InvalidOperationException("请选择与其它面共享顶点的部分。");
        CheckSize(Vertices.Count+common.Count,FaceCount);
        var map=new Dictionary<int,int>();
        foreach(int id in common)
        {
            map[id]=Vertices.Count;Vertices.Add(Vertices[id]);UV.Add(UV[id]);Weights.Add(Weights[id]);
        }
        foreach(int f in faces)
            for(int i=f*3;i<f*3+3;i++)Indices[i]=map.GetValueOrDefault(Indices[i],Indices[i]);
        ObjectParts();
    }
}
internal sealed partial class ModelStudio
{
    bool groupTransform=true;
    void ObjectTools()
    {
        var parts=model.ObjectParts();
        int selected=Array.FindIndex(parts,p=>p.Contains(view.Face));
        var nodes=model.Objects;
        Section(inspector,$"对象层级  ·  {nodes.Count}");
        var children=nodes.Select((n,i)=>(n,i)).ToLookup(p=>p.n.Parent);
        var rows=new List<(int Index,string Name)>();
        void Add(int id,int depth)
        {
            if(depth>64)throw new InvalidDataException("对象层级过深。");
            foreach(var (n,i) in children[id])
            {
                rows.Add((i,new string(' ',depth*3)+(view.Hidden.Contains(parts[i][0])?"◌  ":children.Contains(n.Id)?"▾  ":"◇  ")+n.Name+"   ·   "+parts[i].Length+" 面"));
                Add(n.Id,depth+1);
            }
        }
        Add(0,0);
        var list=new ListBox{ItemsSource=rows.Select(row=>row.Name).ToArray(),MaxHeight=160,Margin=new(2),
            SelectedIndex=rows.FindIndex(r=>r.Index==selected)};
        list.SelectionChanged+=(_,_)=>
        {
            if(list.SelectedIndex<0)return;
            int f=parts[rows[list.SelectedIndex].Index][0];
            view.Hidden.ExceptWith(model.PartFaces(f));view.ClearSelection();view.SelectFace(f);Refresh();
        };
        inspector.Children.Add(list);
        if(selected<0)return;
        var node=nodes[selected];
        var field=Field(node.Name);field.MaxLength=60;
        inspector.Children.Add(Docked(null,Wrap("改名",()=>
        {
            if(field.Text.Trim().Length==0)throw new InvalidOperationException("请输入对象名称。");
            Edit(()=>model.Objects[selected]=node with{Name=field.Text.Trim()},"已修改名称。");
        }),field));
        var family=model.Family(node.Id);
        var options=nodes.Where(n=>!family.Contains(n.Id)).Prepend(new(0,0,"无父级",0)).ToArray();
        var parents=new ComboBox{ItemsSource=options.Select(n=>n.Name).ToArray(),SelectedIndex=Array.FindIndex(options,n=>n.Id==node.Parent),Margin=new(2)};
        inspector.Children.Add(Docked(Text("父级",Soft).Margin(4,0),Wrap("设置",()=>Edit(()=>
            model.Reparent(selected,options[parents.SelectedIndex].Id),"已更新父子关系，保持世界位置。")),parents));
        Duo(inspector,Wrap("带动子级",()=>{groupTransform=!groupTransform;RefreshPanel();},groupTransform),
            Wrap("解除子级",()=>Edit(()=>{for(int i=0;i<nodes.Count;i++)if(nodes[i].Parent==node.Id)model.Reparent(i,0);},"已解除子级。")));
        Duo(inspector,Wrap("组合所选",()=>Edit(()=>
        {
            var members=Enumerable.Range(0,parts.Length).Where(i=>i!=selected && parts[i].Any(view.Faces.Contains)).ToList();
            if(members.Count==0)throw new InvalidOperationException("Shift 多选部件，最后选父对象。");
            foreach(int i in members)model.Reparent(i,node.Id);
        },"已组合，最后选择的对象为父级。")),Wrap("局部显示",Isolate));
        VectorEditor("世界轴心",node.Pivot??ObjectPivot([]),v=>Edit(()=>model.Objects[selected]=node with{Pivot=v},"已设置独立轴心。"));
        if(node.Pivot!=null)inspector.Children.Add(Wrap("恢复几何中心",()=>Edit(()=>model.Objects[selected]=node with{Pivot=null},"已恢复中心。")));
    }
    void Isolate()
    {
        if(view.Hidden.Count>0){HideSelection(true);view.Fit();return;}
        var faces=FaceSelection().ToHashSet();
        if(faces.Count==0)throw new InvalidOperationException("请选择要单独显示的面或部件。");
        view.Hidden.UnionWith(Enumerable.Range(0,model.FaceCount).Where(i=>!faces.Contains(i)));Refresh();FocusSelection();
    }
    int[] FamilySelection(int[] faces)
    {
        if(!groupTransform||!view.PartMode||model.Objects.Count==0||faces.Length==0)return faces;
        var selected=faces.ToHashSet();var parts=model.ObjectParts();
        var ids=new HashSet<int>();
        for(int i=0;i<parts.Length;i++)if(parts[i].Any(selected.Contains))ids.UnionWith(model.Family(model.Objects[i].Id));
        return parts.Where((part,i)=>ids.Contains(model.Objects[i].Id)).SelectMany(part=>part).ToArray();
    }
    Vector3 ObjectPivot(int[] ids)
    {
        if(view.PartMode && view.Face>=0 && model.Objects.Count>0)
        {
            var owner=model.PartFaces(view.Face);
            var set=owner.SelectMany(f=>model.Indices.GetRange(f*3,3)).ToHashSet();
            if(model.Objects.FirstOrDefault(n=>set.Contains(n.Anchor))?.Pivot is {} custom)return custom;
            ids=[..set];
        }
        return ids.Aggregate(Vector3.Zero,(sum,i)=>sum+model.Vertices[i])/ids.Length;
    }
}
