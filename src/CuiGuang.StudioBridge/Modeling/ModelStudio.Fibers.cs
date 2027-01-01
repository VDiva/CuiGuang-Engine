using System.Windows.Controls;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    bool fiberToolsOpen, fiberSelection;
    string? patternSource;
    TextileKind heightPattern=TextileKind.Terry;
    static readonly TextileKind[] FiberPatterns=[TextileKind.Yarn,TextileKind.Knit,TextileKind.Terry];

    void FiberTools()
    {
        var source=(CurrentMaterial.Paint?.Normal??CurrentMaterial.Normal)?.Name;
        if(source!=patternSource)
        {
            patternSource=source;
            heightPattern=source switch
            {
                "毛线 · 法线"=>TextileKind.Yarn,
                "针织 · 法线"=>TextileKind.Knit,
                "毛圈绒 · 法线"=>TextileKind.Terry,
                _=>heightPattern
            };
        }
        var panel=new StackPanel();
        var tools=new Expander
        {
            Header="纤维造型 · 实体网格",Content=panel,Foreground=B(Soft),
            Margin=new(4,4,4,0),IsExpanded=fiberToolsOpen
        };
        tools.Expanded+=(_,_)=>{fiberToolsOpen=true;tools.BringIntoView();};
        tools.Collapsed+=(_,_)=>fiberToolsOpen=false;
        actions.Children.Add(tools);
        var scope=new ComboBox
        {
            ItemsSource=new[]{"当前材质槽","选中面或部件"},SelectedIndex=fiberSelection?1:0,Margin=new(2,6,2,0)
        };
        scope.SelectionChanged+=(_,_)=>fiberSelection=scope.SelectedIndex==1;
        panel.Children.Add(scope);
        panel.Children.Add(Note("仅处理可见面。高度、长度、宽度均为模型单位。先做起伏，再加绒毛。"));
        Section(panel,"表面起伏");
        var pattern=new ComboBox
        {
            ItemsSource=new[]{"毛线","针织","毛圈绒"},SelectedIndex=Array.IndexOf(FiberPatterns,heightPattern),
            Margin=new(2),ToolTip="选择用于网格位移的高度图，不修改当前材质"
        };
        pattern.SelectionChanged+=(_,_)=>{if(pattern.SelectedIndex>=0) heightPattern=FiberPatterns[pattern.SelectedIndex];};
        panel.Children.Add(pattern);
        var depth=Numeric(panel,"峰谷高",.005f,"fabricDepth");
        // A subdivision can quadruple the face count. Don't default to
        // adding more geometry on an already dense, finished asset.
        int faceCount=model.FaceMaterials.Count(slot=>slot==activeSlot);
        bool dense=model.FaceCount+3*faceCount>ModelDocument.MaxFaces || model.Vertices.Count+3*faceCount>ModelDocument.MaxVertices;
        var steps=Integer(panel,"细分",dense?0:1,"fabricSteps");
        panel.Children.Add(Wrap("生成表面起伏",()=>BakeRelief(heightPattern,depth(),steps()),true));
        panel.Children.Add(Note("细分 0–8 级。0 保留拓扑。高密度网格宜用 0 或 1。"));
        Section(panel,"轮廓绒毛");
        int capacity=ModelFiberFuzz.Capacity(model);
        panel.Children.Add(Note($"每根增加 5 个顶点和 8 个三角面，当前最多还能加 {capacity:N0} 根。"));
        var count=Integer(panel,"根数",Math.Min(1800,capacity),"fuzzCount");
        var length=Numeric(panel,"长度",.014f,"fuzzLength");
        var width=Numeric(panel,"宽度",.0018f,"fuzzWidth");
        var seed=Integer(panel,"种子",91,"fuzzSeed");
        panel.Children.Add(Wrap("生成绒毛",()=>BakeFuzz(count(),length(),width(),seed()),true));
        panel.Children.Add(Note("每次生成都会添加网格。要换参数，先按 Ctrl+Z 撤销。"));
    }

    int[] FiberFaces(bool changeTopology)
    {
        if(changeTopology && expressions!=null)
            throw new InvalidOperationException("已有表情基准，请使用 0 级细分，或先结束表情编辑。");
        IEnumerable<int> source=fiberSelection?FaceSelection():
            Enumerable.Range(0,model.FaceCount).Where(f=>model.FaceMaterials[f]==activeSlot);
        var faces=source.Where(f=>!view.Hidden.Contains(f)).Order().ToArray();
        if(faces.Length==0)
            throw new InvalidOperationException(fiberSelection?"请先选择面或部件。":"当前材质槽没有可见面。");
        return faces;
    }

    void BakeRelief(TextileKind pattern,float depth,int steps)
    {
        var faces=FiberFaces(steps!=0);
        EditFibers(faces,()=>ModelTextileRelief.Apply(model,faces,pattern,depth,steps),"已按纱线高度生成真实网格起伏。");
    }

    void BakeFuzz(int count,float length,float width,int seed)
    {
        var faces=FiberFaces(true);
        EditFibers(faces,()=>ModelFiberFuzz.Add(model,faces,count,length,width,seed),$"已生成 {count:N0} 根绒毛，可随模型导出。");
    }

    // Both operations retain the original face IDs and append child faces.
    // Carry that patch forward so fuzz covers the entire displaced region.
    void EditFibers(int[] faces,Action change,string message)
    {
        int start=model.FaceCount;
        Edit(change,message);
        if(!fiberSelection || model.FaceCount==start || view.PartMode) return;
        view.Faces.UnionWith(faces);
        view.Faces.UnionWith(Enumerable.Range(start,model.FaceCount-start));
        view.SelectFace(view.Face);
    }
}
