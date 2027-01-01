using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;
using Step = CuiGuang.StudioBridge.Modeling.ModelMeshExchange.Step;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    int meshPage,operandFace=-1,bodyFace=-1;
    int bevelSegments=2;
    float bevelWidth=.05f,detailRatio=.5f;
    string? diagnostic;
    readonly List<Step> stackSteps=[];
    Button uvButton=null!;
    void ResetMeshTools()
    {
        lockedBones.Clear();view.ClearTools();
        expressions=null;expressionDraft=false;
        meshTool=TransformMode.Move;meshPage=snapMode=axis=0;
        operandFace=bodyFace=-1;
        diagnostic=null;stackSteps.Clear();
        edgeMode=boxMode=through=softSelect=symmetry=false;
    }

    void Duplicate()
    {
        if(view.Face<0)throw new InvalidOperationException("请单击要复制的部件。");
        Edit(()=>
        {
            var at=model.CopyPart(view.Face,Vector3.UnitX*view.Span*.06f);
            view.ClearSelection();pointMode=edgeMode=false;view.PartMode=true;view.SelectFace(at);
        },"已复制部件。G 移动，R 旋转，S 缩放。");
    }
    void ApplyOperation(string op,float value=0)
    {
        if(op=="cut")
        {
            if(view.Edges.Count!=1)throw new InvalidOperationException("请用边模式选中一条边，再进行截面环切。");
            var seed=FirstEdge();
            if(model.Quads.Count>0)
            {
                (int,int)[] loop=[];
                Edit(()=>{loop=model.CutLoop(seed,value);view.ClearSelection();},"已沿四边面环切，可继续滑边。");
                view.Edges.UnionWith(loop);Refresh();
            }
            else Edit(()=>{model.RingCut(seed,value);view.ClearSelection();},"已按选中边的垂直截面环切。");
            return;
        }
        if(op=="bevel" && (view.Edges.Count==0 || value<=0))throw new InvalidOperationException("请先选边，并指定正倒角宽度。");
        int[]? operand=null,target=null;
        if(op is "difference" or "union" or "intersect")
        {
            if(operandFace<0 || view.Face<0)throw new InvalidOperationException("先指定工具部件，再单击要处理的主体部件。");
            operand=model.PartFaces(operandFace);target=model.PartFaces(view.Face);
            if(operand.Contains(view.Face))throw new InvalidOperationException("工具和主体不能是同一个部件。");
        }
        _=RunOperations([new(op,value,bevelSegments)],operand,target);
    }
    async Task RunOperations(Step[] steps,int[]? operand=null,int[]? target=null,bool stack=false)
    {
        var edges=stack?[]:view.Edges.ToArray();
        await BlockUi("正在计算网格…",async ()=>
        {
            var edited=await Task.Run(()=>ModelMeshExchange.Run(model,steps,edges,operand,target));
            Edit(()=>
            {
                view.ClearTools();model=edited;
                operandFace=bodyFace=-1;
                if(stack)stackSteps.Clear();
            },"已应用网格操作。Ctrl+Z 可还原。");
        });
    }
    void Page(int page)
    {
        if(stage!=Stage.Mesh)SetStage(Stage.Mesh);
        meshPage=page;rightScroll.ScrollToTop();RefreshPanel();view.Overlay();
    }
    void MeshHeader()
    {
        Section(actions,"选择模式");
        var grid=new UniformGrid{Columns=2};
        grid.Children.Add(Wrap("点   1",()=>ChooseSelection(points:true),pointMode));
        grid.Children.Add(Wrap("边   2",()=>ChooseSelection(edges:true),edgeMode));
        grid.Children.Add(Wrap("面   3",()=>ChooseSelection(),!pointMode&&!edgeMode&&!view.PartMode));
        grid.Children.Add(Wrap("部件 Tab",()=>ChooseSelection(parts:true),view.PartMode));
        actions.Children.Add(grid);
        Duo(actions,Wrap("框选 B",()=>{boxMode=!boxMode;RefreshPanel();},boxMode),
            Wrap("穿透",()=>{through=!through;boxMode=true;RefreshPanel();},through));
        var tools=new UniformGrid{Columns=3};
        for(int i=0;i<3;i++)
        {
            var op=(TransformMode)i;
            tools.Children.Add(Wrap(new[]{"移 G","转 R","缩 S"}[i],()=>{meshTool=op;RefreshPanel();},meshTool==op));
        }
        actions.Children.Add(tools);
        Duo(actions,Wrap("隐藏 H",()=>HideSelection(false)),Wrap("全部显示",()=>HideSelection(true),view.Hidden.Count>0));
        actions.Children.Add(Wrap("复制部件   Shift+D",Duplicate));
        Section(actions,"工具");
        Duo(actions,Wrap("几何",()=>Page(0),meshPage==0),Wrap("UV",()=>Page(1),meshPage==1));
        Duo(actions,Wrap("修改器",()=>Page(2),meshPage==2),Wrap("优化",()=>Page(3),meshPage==3));
        Duo(actions,Wrap("表情",()=>Page(4),meshPage==4),Wrap("多边面",()=>Page(5),meshPage==5));
        Duo(actions,Wrap("节点",()=>Page(6),meshPage==6),Wrap("创作助手",()=>Page(7),meshPage==7));
        if(meshPage==5)SurfaceTools();
        if(meshPage==6)GeometryPanel();
        if(meshPage==7)AssistantPanel();
        actions.Children.Add(Note("Shift 加选或移除，点击空白清空选择。"));
        if(meshPage==1)UvPanel();
        if(meshPage==2)ModifierPanel();
        if(meshPage==3)OptimizePanel();
        if(meshPage==4)ExpressionPanel();
    }
    void MeshEditTools()
    {
        Duo(inspector,Wrap("X 对称编辑",()=>{symmetry=!symmetry;RefreshPanel();},symmetry),
            Wrap("软选择",()=>{softSelect=!softSelect;RefreshPanel();},softSelect));
        if(softSelect)Range(inspector,"影响半径",softRadius,.01,Math.Max(view.Span,1),x=>softRadius=x);
        var snap=new ComboBox{ItemsSource=new[]{"不吸附","网格步进","目标顶点","目标边","目标表面"},SelectedIndex=snapMode,Margin=new(2)};
        snap.SelectionChanged+=(_,_)=>{snapMode=snap.SelectedIndex;RefreshPanel();};
        inspector.Children.Add(Docked(Text("吸附",Soft).Margin(4,0),null,snap));
        if(snapMode==1)Range(inspector,"网格间距",snapStep,.01,1,x=>snapStep=x);
        if(edgeMode)
        {
            Section(inspector,$"边工具  ·  {view.Edges.Count} 条");
            QuadTools();
            var ratio=Numeric(inspector,"环切比例",.5f,"cutRatio");
            inspector.Children.Add(Wrap(model.Quads.Count>0?"四边面环切   Ctrl+R":"截面环切   Ctrl+R",()=>ApplyOperation("cut",ratio())));
            Range(inspector,"倒角宽度",bevelWidth,.001,Math.Max(1,view.Span/3),x=>bevelWidth=(float)x);
            Range(inspector,"分段",bevelSegments,1,8,x=>bevelSegments=(int)Math.Round(x));
            inspector.Children.Add(Wrap("选边倒角   Ctrl+B",()=>ApplyOperation("bevel",bevelWidth)));
            inspector.Children.Add(Wrap("选中边作 UV 切缝并展开",()=>ApplyOperation("unwrap",.01f)));
        }
        if(pointMode || edgeMode)
        {
            Section(inspector,$"顶点合并  ·  {(HasSelection?SelectedVertices().Length:0)} 点");
            var d=Numeric(inspector,"焊接间距",.0001f,"weld");
            void Weld(bool center)=>Edit(()=>
            {
                if(center && !HasSelection)throw new InvalidOperationException("先选中要合并的点。");
                model.Weld(SelectedVertices(),center,d());view.ClearTools();
            },"已合并顶点并清理退化面。");
            Duo(inspector,Wrap("合并到中心",()=>Weld(true)),Wrap(HasSelection?"选区焊接":"全模焊接",()=>Weld(false)));
            inspector.Children.Add(Note("焊接会合并 UV 接缝，保留第一个点的属性。"));
        }
        if(view.PartMode)
        {
            ObjectTools();
            Section(inspector,"布尔运算  ·  封闭部件");
            inspector.Children.Add(Wrap(operandFace<0?"将选中部件设为工具":"重设工具 · 请再选主体",()=>
            {
                if(view.Face<0)throw new InvalidOperationException("请选择工具部件。");
                operandFace=view.Face;RefreshPanel();
            },operandFace>=0));
            var booleans=new UniformGrid{Columns=3};
            foreach(var (label,op) in new[]{("差集","difference"),("并集","union"),("交集","intersect")})
                booleans.Children.Add(Wrap(label,()=>ApplyOperation(op)));
            inspector.Children.Add(booleans);
            if(model.Bones.Count>0)
            {
                Section(inspector,"衣物蒙皮");
                inspector.Children.Add(Wrap(bodyFace<0?"设为身体参考":"已设参考 · 选择衣物",()=>
                {
                    if(view.Face<0)throw new InvalidOperationException("先选择身体部件。");
                    bodyFace=view.Face;RefreshPanel();
                },bodyFace>=0));
                inspector.Children.Add(Wrap("将身体权重传给衣物",()=>Edit(()=>model.TransferClothing(bodyFace,view.Face,lockedBones),"已按最近身体顶点传递权重。")));
            }
        }
    }
    void ModifierPanel()
    {
        Section(inspector,"修改器堆栈");
        inspector.Children.Add(Note("从上往下处理整个网格，应用后可一次撤销。倒角处理 30° 以上的折边。"));
        void Add(string op,float v,int handle=2)
        {
            if(stackSteps.Count>=12)throw new InvalidOperationException("最多添加 12 层修改器。");
            Edit(()=>stackSteps.Add(new(op,v,handle)),"已添加修改器，存工程可继续编辑。");
        }
        Duo(inspector,Wrap("＋ 镜像",()=>Add("mirror",0)),Wrap("＋ 倒角",()=>Add("bevel",.05f)));
        Duo(inspector,Wrap("＋ 细分",()=>Add("subdivision",1)),Wrap("＋ 减面",()=>Add("decimate",.5f)));
        Duo(inspector,Wrap("＋ 曲面细分",()=>Add("catmull",1)),Wrap("＋ 扭转",()=>Add("twist",45)));
        Duo(inspector,Wrap("＋ 弯曲",()=>Add("bend",30)),Wrap("＋ 锥化",()=>Add("taper",-.4f)));
        var handle=Integer(inspector,"晶格点 0–26",16,"lattice.handle");
        var direction=new ComboBox{ItemsSource=new[]{"沿 X 轴","沿 Y 轴","沿 Z 轴"},SelectedIndex=0,Margin=new(2)};
        inspector.Children.Add(direction);
        inspector.Children.Add(Wrap("＋ 3 × 3 × 3 晶格",()=>
        {
            int h=handle();if(h is <0 or >26)throw new InvalidDataException("晶格编号为 X + 3Y + 9Z，每轴 0 至 2。");
            Add("lattice",.5f,h+direction.SelectedIndex*27);
        }));
        for(int i=0;i<stackSteps.Count;i++)
        {
            int index=i;var step=stackSteps[i];
            string title=step.Op switch{"catmull"=>"曲面细分","twist"=>"扭转","bend"=>"弯曲","taper"=>"锥化",
                "lattice"=>$"晶格 {step.Segments%27} · {"XYZ"[step.Segments/27]}","bevel"=>"倒角","mirror"=>"镜像","decimate"=>"减面",_=>"细分"};
            inspector.Children.Add(Docked(Text($"{i+1}   {title}",Blue),Row(Wrap("↑",()=>Move(-1)),Wrap("↓",()=>Move(1)),
                Wrap("×",()=>Edit(()=>stackSteps.RemoveAt(index),"已移除修改器。"))),new Border()));
            void Move(int by)
            {
                int next=index+by;if(next<0||next>=stackSteps.Count)return;
                Edit(()=>(stackSteps[index],stackSteps[next])=(stackSteps[next],stackSteps[index]),"已调整修改器顺序。");
            }
            if(step.Op=="mirror")
            {
                var axes=new ComboBox{ItemsSource=new[]{"X 轴","Y 轴","Z 轴"},SelectedIndex=(int)step.Value,Margin=new(2)};
                axes.SelectionChanged+=(_,_)=>{stackSteps[index]=step with{Value=axes.SelectedIndex};TouchProject();};
                inspector.Children.Add(axes);
            }
            if(step.Op is "twist" or "bend" or "taper" or "lattice")
            {
                int lim=step.Op is "twist" or "bend"?360:3;
                Range(inspector,lim==360?"角度":"幅度",step.Value,step.Op=="taper"?-.99:-lim,lim,x=>{stackSteps[index]=step with{Value=(float)x};TouchProject();});
            }
            if(step.Op is "bevel" or "decimate")
                Range(inspector,step.Op=="bevel"?"宽度":"保留比例",step.Value,.005,1,x=>{stackSteps[index]=step with{Value=(float)x};TouchProject();});
        }
        if(stackSteps.Count>0)inspector.Children.Add(Wrap("导出修改器结果 GLB…",()=>
        {
            var dialog=new SaveFileDialog{InitialDirectory=assets,FileName=stem+"_修改器.glb",Filter="GLB|*.glb",OverwritePrompt=false};
            if(dialog.ShowDialog(this)!=true)return;
            var steps=stackSteps.ToArray();var file=dialog.FileName;
            _=BlockUi("正在应用副本并导出…",async ()=>
            {
                await Task.Run(()=>WriteChecked(ModelMeshExchange.Run(model,steps),file,File.GetLastWriteTimeUtc(file),createOnly:true));
                Tell("已导出计算结果，原模型与修改器保持可编辑。");
            });
        }));
        if(stackSteps.Count>0)
            Duo(inspector,Wrap("预览对比",()=>_=PreviewModifiers()),Wrap("应用全部",()=>_=RunOperations([..stackSteps],stack:true),true));
    }
    async Task PreviewModifiers()
    {
        var sequence=stackSteps.ToArray();
        ModelDocument? result=null;
        await BlockUi("正在计算修改器预览…",async ()=>result=await Task.Run(()=>ModelMeshExchange.Run(model,sequence)));
        if(result==null || !IsVisible)return;
        Guard(()=>
        {
            var modal=new Window{Title="修改器预览",Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Width=Math.Min(930,ActualWidth*.9),Height=Math.Min(690,ActualHeight*.94),
                Background=B(Head),Foreground=B(Fg),FontFamily=FontFamily,FontSize=FontSize};
            var preview=new ModelView{Yaw=view.Yaw,Pitch=view.Pitch,ShowGround=true};
            preview.Configure(view.Pipeline);
            var label=Text("",Blue,12,true);
            bool original=false;
            void Display()
            {
                var shown=original?model:result;
                preview.UpdateMesh(shown,null,smooth,false);
                label.Text=(original?"原模型":"预览")+"   ·   "+shown.FaceCount.ToString("N0")+" 三角形";
            }
            var header=Docked(label.Margin(12,0),Row(Wrap("对比原模型",()=>{original=!original;Display();}),
                Wrap("线框",()=>{preview.Wire=!preview.Wire;preview.Overlay();}),Wrap("取消",()=>modal.DialogResult=false),
                Wrap("应用",()=>modal.DialogResult=true,true)),new Border());
            modal.Content=Below(header.Margin(6),preview);
            Point? start=null;
            preview.MouseDown+=(_,e)=>{start=e.GetPosition(preview);preview.CaptureMouse();};
            preview.MouseMove+=(_,e)=>
            {
                if(start is not {} lastPoint)return;
                var p=e.GetPosition(preview);var delta=p-lastPoint;start=p;
                preview.Yaw-=(float)delta.X*.01f;preview.Pitch+=(float)delta.Y*.01f;preview.Camera();
            };
            preview.MouseUp+=(_,_)=>{start=null;preview.ReleaseMouseCapture();};
            preview.MouseWheel+=(_,e)=>{preview.Span=Math.Clamp(preview.Span*(e.Delta>0?.85f:1.18f),.03f,100000);preview.Camera();};
            modal.Loaded+=(_,_)=>{Display();preview.Fit();};
            long revision=version;
            if(modal.ShowDialog()!=true)return;
            if(revision!=version)throw new InvalidOperationException("模型已更新，请重新预览。");
            Edit(()=>{view.ClearTools();model=result;stackSteps.Clear();},"已应用修改器。");
            view.Fit();
        });
    }
    void OptimizePanel()
    {
        Section(inspector,"网格检查");
        inspector.Children.Add(Wrap("检查拓扑、内存和重复资源",()=>{diagnostic=model.Diagnostics();RefreshPanel();}));
        if(diagnostic!=null)inspector.Children.Add(Note(diagnostic));
        Section(inspector,"细节层级  ·  LOD");
        Range(inspector,"保留三角形比例",detailRatio,.05,1,x=>detailRatio=(float)x);
        inspector.Children.Add(Wrap("按比例减面",()=>ApplyOperation("decimate",detailRatio)));
        inspector.Children.Add(Wrap("导出 LOD0 至 LOD3…",ExportLevels));
        inspector.Children.Add(Note("导出独立的 GLB，比例为原始、50%、25%、12.5%。场景中可另外添加 LOD 组件进行距离切换。"));
        Section(inspector,"动作压缩");
        inspector.Children.Add(Wrap("精简当前动作的关键帧",ReduceAnimation));
    }
    void ExportLevels()
    {
        var dialog=new SaveFileDialog{InitialDirectory=assets,FileName=stem+"_LOD0.glb",Filter="GLB|*.glb",OverwritePrompt=false};
        if(dialog.ShowDialog(this)!=true)return;
        string prefix=Path.GetFileNameWithoutExtension(dialog.FileName);
        if(prefix.EndsWith("_LOD0",StringComparison.OrdinalIgnoreCase))prefix=prefix[..^5];
        var files=Enumerable.Range(0,4).Select(i=>Path.Combine(Path.GetDirectoryName(dialog.FileName)!,prefix+$"_LOD{i}.glb")).ToArray();
        if(files.Any(File.Exists))throw new IOException("同名 LOD 已存在，请选择新名称。");
        _=BlockUi("正在生成四级 GLB…",async ()=>
        {
            await Task.Run(()=>
            {
                var temp=Directory.CreateTempSubdirectory("CuiGuang-LOD-");
                try
                {
                    for(int i=0;i<4;i++)
                    {
                        var doc=i==0?model:ModelMeshExchange.Run(model,[new Step("decimate",1f/(1<<i))]);
                        var path=Path.Combine(temp.FullName,i+".glb");
                        ModelFiles.Save(doc,path);ModelFiles.Load(path);
                    }
                    for(int i=0;i<4;i++)File.Move(Path.Combine(temp.FullName,i+".glb"),files[i],false);
                }
                finally{temp.Delete(true);}
            });
            Tell("已导出四级模型。");
        });
    }
}
