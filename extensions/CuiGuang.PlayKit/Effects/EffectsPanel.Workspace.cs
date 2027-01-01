using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using IconPath = System.Windows.Shapes.Path;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class EffectsPanel
{
    readonly DockPanel overviewPane=new(){Background=Back}, detailPane=new(){Background=Pane};
    readonly TextBlock count=Label("",Dim,11);
    readonly List<TextBlock> secondaryValues=[];
    Action? updateSummary;

    static DockPanel Caption(string title,string symbol)
    {
        var bar=new DockPanel{Background=Header,Height=34,LastChildFill=false};
        DockItem(bar,new IconPath{Data=Geometry.Parse(symbol),Stroke=Mint,StrokeThickness=1.3,
            Margin=new Thickness(10,0,5,0),VerticalAlignment=VerticalAlignment.Center});
        var text=Label(title); text.FontWeight=FontWeights.SemiBold;
        text.Margin=new Thickness(2,0,10,0);
        DockItem(bar,text);
        return bar;
    }

    Grid BuildWorkspace()
    {
        var work=new Grid{Margin=new Thickness(4),ClipToBounds=true};
        var editing=new Grid();
        work.ColumnDefinitions.Add(new(){MinWidth=542});
        work.ColumnDefinitions.Add(new(){Width=new GridLength(5)});
        work.ColumnDefinitions.Add(new(){Width=new GridLength(.31,GridUnitType.Star),MinWidth=236,MaxWidth=430});
        editing.RowDefinitions.Add(new(){MinHeight=140});
        editing.RowDefinitions.Add(new(){Height=new GridLength(5)});
        editing.RowDefinitions.Add(new(){Height=new GridLength(.46,GridUnitType.Star),MinHeight=178,MaxHeight=320});
        Put(work,editing);
        Put(work,Split(GridResizeDirection.Columns),1);
        Put(work,detailPane,2);

        var preview=new DockPanel();
        var previewBar=Caption("预览","M1,2 H15 V12 H1 Z M5,15 H11 M8,12 V15");
        var enlarge=Act("放大");
        enlarge.ToolTip="最大化预览，按 Esc 返回编辑";
        var options=Act("视图 ▾");
        options.Click+=(_,_)=>{previewOptions.PlacementTarget=options;previewOptions.IsOpen=true;};
        var grid=Act("网格");
        grid.Click+=(_,_)=>{
            view.GridVisible=!view.GridVisible; view.InvalidateVisual(); UpdateEnginePreview();
            UpdateGridButton();
        };
        void UpdateGridButton()=>grid.Foreground=view.GridVisible?Mint:Dim;
        UpdateGridButton();
        grid.ToolTip="显示或隐藏地面网格";
        showStack.Visibility=Visibility.Collapsed;
        foreach(var button in new[]{grid,enlarge,options,showStack})button.Padding=new Thickness(4,3,4,3);
        DockItem(previewBar,enlarge,Dock.Right);
        DockItem(previewBar,options,Dock.Right);
        DockItem(previewBar,showStack,Dock.Right);
        DockItem(previewBar,grid,Dock.Right);
        previewBar.LastChildFill=true;
        DockItem(previewBar,counter);
        DockItem(preview,previewBar,Dock.Top);
        Put(previewHost,view);
        DockItem(preview,previewHost);

        var overviewBar=Caption("系统概览","M1,1 H7 V6 H1 Z M9,1 H15 V6 H9 Z M1,9 H7 V15 H1 Z M9,9 H15 V15 H9 Z");
        add.ToolTip="向当前系统添加发射器";
        add.Background=Blue;
        remove.ToolTip="移除选中的发射器";
        DockItem(overviewBar,remove,Dock.Right); DockItem(overviewBar,add,Dock.Right);
        overviewBar.LastChildFill=true; DockItem(overviewBar,count);
        DockItem(overviewPane,overviewBar,Dock.Top);
        var actions=new WrapPanel{Background=Pane};
        global.ToolTip="系统参数与还原";
        Put(actions,presets); Put(actions,global);
        Put(actions,undoButton); Put(actions,redoButton);
        if(!assetMode)
        {
            Put(actions,Act("打开",()=>Guard(()=>{
                var dialog=new OpenFileDialog{Filter="淬光特效|*.cgfx|JSON|*.json"};
                if(dialog.ShowDialog()==true) OpenGraph(dialog.FileName);
            })));
            Put(actions,Act("另存为",()=>Guard(()=>{
                var dialog=new SaveFileDialog{Filter="淬光特效|*.cgfx",DefaultExt=".cgfx",FileName="效果.cgfx"};
                if(dialog.ShowDialog()==true)
                {
                    SaveGraph(dialog.FileName);
                    status.Text="已保存  ·  "+System.IO.Path.GetFileName(dialog.FileName);
                }
            })));
        }
        DockItem(overviewPane,actions,Dock.Top);
        overview.Content=stack;
        var gridLines=GraphPaper.Create();
        overview.Background=gridLines;
        // Keep the intersection of horizontal and vertical scrollbars on the dark canvas.
        overview.Resources[SystemColors.ControlBrushKey]=Back;
        flow.Resources[SystemColors.ControlBrushKey]=Back;
        overview.ScrollChanged+=(_,e)=>{
            GraphPaper.Align(gridLines,1,-e.HorizontalOffset,-e.VerticalOffset);
            if(e.ViewportWidthChange!=0 || e.ViewportHeightChange!=0)SizeStacks();
        };
        overviewPane.SizeChanged+=(_,e)=>count.Visibility=e.NewSize.Width<262?Visibility.Collapsed:Visibility.Visible;
        DockItem(overviewPane,overview);

        var detailBar=Caption("细节","M1,3 H5 M8,3 H15 M1,8 H9 M12,8 H15 M1,13 H3 M6,13 H15 M6,1 V5 M10,6 V10 M4,11 V15");
        detailBar.LastChildFill=true;
        DockItem(detailBar,context);
        DockItem(detailPane,detailBar,Dock.Top);
        inspector.Content=properties;
        DockItem(detailPane,inspector);

        var upper=new Grid();
        upper.ColumnDefinitions.Add(new(){MinWidth=300});
        upper.ColumnDefinitions.Add(new(){Width=new GridLength(5)});
        upper.ColumnDefinitions.Add(new(){Width=new GridLength(1.13,GridUnitType.Star),MinWidth=237});
        Put(upper,preview); Put(upper,Split(GridResizeDirection.Columns),1); Put(upper,overviewPane,2);
        Put(editing,upper); Put(editing,Split(GridResizeDirection.Rows),0,1);
        Put(editing,BuildTimeline(),0,2);
        void ToggleMaximized()
        {
            bool maximize=preview.Parent==upper;
            (maximize?upper:work).Children.Remove(preview);
            Grid.SetColumnSpan(preview,maximize?3:1);
            Put(maximize?work:upper,preview);
            enlarge.Content=maximize?"还原":"放大";
            Panel.SetZIndex(preview,maximize?10:0);
            if(maximize)enlarge.Focus();
        }
        enlarge.Click+=(_,_)=>ToggleMaximized();
        PreviewKeyDown+=(_,e)=>{
            if(e.Key==System.Windows.Input.Key.Escape && preview.Parent==work){ToggleMaximized();e.Handled=true;}
        };

        // Compact mode shares the right dock, keeping the preview and transport visible.
        SetupWorkspacePreferences(work,upper,editing);
        var overviewColumn=upper.ColumnDefinitions[2];
        work.SizeChanged+=(_,e)=>{
            bool narrow=e.NewSize.Width<830;
            if(narrow==compact)return;
            compact=narrow;
            work.ColumnDefinitions[0].MinWidth=narrow?230:542;
            upper.ColumnDefinitions[0].MinWidth=narrow?230:300;
            overviewColumn.MinWidth=narrow?0:237;
            overviewColumn.Width=narrow?new GridLength(0):new GridLength(upper.ColumnDefinitions[0].Width.Value*prefs.Stack,GridUnitType.Star);
            upper.ColumnDefinitions[1].Width=new GridLength(narrow?0:5);
            (narrow?upper:work).Children.Remove(overviewPane);
            Put(narrow?work:upper,overviewPane,2);
            showStack.Visibility=narrow?Visibility.Visible:Visibility.Collapsed;
            ShowOverview(false);
        };
        return work;
    }

    DockPanel BuildTimeline()
    {
        var lower=new DockPanel{Background=Pane};
        var toolbar=new Grid{Background=Header};
        toolbar.RowDefinitions.Add(new(){Height=GridLength.Auto});
        toolbar.RowDefinitions.Add(new(){Height=GridLength.Auto});
        toolbar.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        toolbar.ColumnDefinitions.Add(new());
        toolbar.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        toolbar.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var tabs=new StackPanel{Orientation=Orientation.Horizontal};
        foreach(var tab in new[]{tracksTab,graphTab})
        {
            tab.Height=34; tab.Margin=new Thickness(0);
            tab.BorderThickness=new Thickness(0,0,0,2);
            Put(tabs,tab);
        }
        Put(toolbar,tabs);
        var transport=new DockPanel{Background=Pane,MinHeight=34};
        DockItem(transport,Act("重播",()=>{Seek(LoopingRange?loopFrom:0);playing=true;State();}));
        DockItem(transport,Act("上一帧",()=>Step(-1)));
        DockItem(transport,play);
        DockItem(transport,Act("下一帧",()=>Step(1)));
        duration.TextAlignment=TextAlignment.Center;
        Put(toolbar,duration,2);
        timeline.Margin=new Thickness(8,0,8,0);
        timeline.VerticalAlignment=VerticalAlignment.Center;
        timeline.IsMoveToPointEnabled=true;
        timeline.ValueChanged+=(_,_)=>{if(!updating)PauseAt((float)timeline.Value);};
        DockItem(transport,timeline);
        Put(toolbar,transport,1);
        var options=new StackPanel{Orientation=Orientation.Horizontal};
        Put(options,Choices(["¼ 倍","½ 倍","1 倍","2 倍"],2,i=>speed=(float)Math.Pow(2,i-2)));
        Put(options,loopMode=Choices(["循环","单次"],0,i=>{repeat=i==0;DrawTracks();}));
        Put(toolbar,options,3);
        toolbar.SizeChanged+=(_,e)=>{
            bool narrow=e.NewSize.Width<660;
            Grid.SetRow(transport,narrow?1:0); Grid.SetColumn(transport,narrow?0:1);
            Grid.SetColumnSpan(transport,narrow?4:1);
            Grid.SetColumn(duration,narrow?1:2);
            duration.Width=narrow?double.NaN:102;
            duration.Visibility=e.NewSize.Width<315?Visibility.Collapsed:Visibility.Visible;
            foreach(var button in transport.Children.OfType<Button>())
                button.Padding=narrow?new Thickness(5,4,5,4):new Thickness(9,4,9,4);
        };
        DockItem(lower,toolbar,Dock.Top);
        status.Margin=new Thickness(8,4,8,4);
        SetupNodeView();
        var footer=new DockPanel();
        BuildTrackTools();
        DockItem(footer,trackTools,Dock.Right);
        DockItem(footer,graphTools,Dock.Right);
        DockItem(footer,status);
        DockItem(lower,footer,Dock.Bottom);
        DockItem(lower,flow);
        return lower;
    }

    void SizeStacks()
    {
        if(stack.Children.Count==0)return;
        double width=Math.Clamp(Math.Floor((overview.ViewportWidth-8)/stack.Children.Count)-8,112,220);
        foreach(FrameworkElement card in stack.Children)card.Width=width;
        double fullHeight=354+25*(1+graph.Layers.Max(layer=>layer.Move.Updates.Count));
        foreach(var value in secondaryValues)value.Visibility=overview.ViewportHeight>=fullHeight?Visibility.Visible:Visibility.Collapsed;
    }

    void DrawStack()
    {
        stack.Children.Clear(); layerLabels.Clear(); secondaryValues.Clear();
        count.Text=$"{graph.Layers.Count} / {FxGraph.MaxLayers}";
        add.IsEnabled=graph.Layers.Count<FxGraph.MaxLayers;
        remove.IsEnabled=column>=0 && graph.Layers.Count>1;
        global.Background=column==-1?Active:Brushes.Transparent;
        updateSummary=null;
        for(int i=0;i<graph.Layers.Count;i++)
        {
            int index=i;
            var item=graph.Layers[i];
            bool selected=row==index && column>=0;
            var emitter=new StackPanel{Background=Pane};
            var top=new DockPanel{Background=selected?Active:Edge,Height=34};
            var enabled=Act(item.Draw.Enabled?"开":"关",()=>ToggleOutput(index));
            enabled.ToolTip="启用或关闭此渲染输出，随资产保存";
            enabled.Foreground=item.Draw.Enabled?Accents[2]:Dim;
            enabled.Padding=new Thickness(4);
            DockItem(top,enabled,Dock.Right);
            var isolate=Act("独",()=>{
                bool keepOpen=showOverview;
                solo=solo==index?-1:index;
                Refresh(false); ShowOverview(keepOpen);
            });
            isolate.IsEnabled=item.Draw.Enabled;
            isolate.Padding=enabled.Padding;
            isolate.Foreground=solo==index?Accents[0]:Dim;
            isolate.ToolTip="仅预览此输出，再次点击恢复全部。不会改动资产。";
            DockItem(top,isolate,Dock.Right);
            var select=Act("",()=>{Choose(index,0);Reveal();});
            select.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            select.Padding=new Thickness(4,0,0,0);
            var label=Label(item.Name,item.Draw.Enabled && (solo<0 || solo==i)?White:Dim,13);
            label.FontWeight=FontWeights.SemiBold;
            label.ToolTip=item.Name;
            layerLabels.Add(label);
            select.Content=label;
            DockItem(top,select);
            Put(emitter,top);
            for(int c=0;c<Stages.Length;c++)
            {
                Put(emitter,Module(index,c));
                if(c!=1)continue;
                for(int j=0;j<item.Move.Updates.Count;j++)Put(emitter,UpdateRow(index,j,false));
                var addUpdate=Act("＋ 更新模块",()=>{
                    folded.Remove(UpdateSection);
                    Choose(index,1); Reveal();
                });
                addUpdate.Height=22;
                addUpdate.Margin=new Thickness(6,2,6,0);
                addUpdate.Padding=new Thickness(2);
                addUpdate.Foreground=Mint;
                addUpdate.ToolTip="选择运动节点，添加力、轨迹或位置约束";
                Put(emitter,addUpdate);
            }
            Put(stack,new Border{Child=emitter,BorderBrush=selected?Selected:Edge,BorderThickness=new Thickness(1),
                Margin=new Thickness(4,0,4,0),VerticalAlignment=VerticalAlignment.Top});
        }
        SizeStacks();
    }

    Button Module(int index,int stage)
    {
        var item=graph.Layers[index];
        bool selected=row==index && column==stage;
        var module=Act(Stages[stage],()=>{Choose(index,stage);Reveal();},selected);
        module.HorizontalContentAlignment=HorizontalAlignment.Left;
        module.BorderThickness=new Thickness(3,0,0,0);
        module.BorderBrush=Accents[stage];
        module.Background=selected?Active:Header;
        module.Margin=new Thickness(5,5,5,stage==3?5:0);
        module.Padding=new Thickness(8,7,5,7);
        if(stage>0 && item.Source(stage)!=index)
            module.ToolTip="输入来自  "+graph.Layers[item.Source(stage)].Name;
        var summary=Label("",selected?White:Dim,11);
        summary.Margin=new Thickness(0,3,0,0);
        var extra=Label("",selected?White:Dim,11);
        extra.Margin=new Thickness(0,2,0,0);
        secondaryValues.Add(extra);
        var gradient=new Border{Height=5,Margin=new Thickness(0,9,4,4),CornerRadius=new CornerRadius(1)};
        var values=new StackPanel();
        Put(values,stage==2?gradient:summary);
        Put(values,extra);
        module.Tag=values;
        void Update()
        {
            extra.Text=stage switch
            {
                0=>$"寿命   {item.Emit.Lifetime:0.##} s",
                1=>$"阻力   {item.Move.Drag:0.##}",
                2=>$"初始大小   × {item.Life.Size[0]:0.##}",
                _=>$"尺寸   {item.Draw.Scale:0.##}"
            };
            if(stage==2)
            {
                gradient.Background=Gradient(item.Life);
                gradient.ToolTip=$"{item.Life.Start} → {item.Life.End}";
                return;
            }
            summary.Text=stage switch
            {
                0 when item.Emit.ParentOutput>=0=>$"{EventName(item.Emit.Trigger)} × {item.Emit.Children}",
                0=>item.Emit.Rate>0?$"{Shapes[(int)item.Emit.Shape]}   {item.Emit.Rate:0.##} / s":$"爆发   {item.Emit.Burst+item.Emit.Bursts.Sum(b=>b.Count)}",
                1=>$"重力   {item.Move.Gravity:0.##}",
                _=>item.Draw.Enabled?Styles[(int)item.Draw.Style]:"已关闭"
            };
        }
        Update();
        if(selected)updateSummary=Update;
        return module;
    }
}
