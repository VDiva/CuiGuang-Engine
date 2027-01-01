using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class EffectsPanel
{
    static readonly string[] CurveNames=["大小","透明度","速度","颜色过渡"];
    static readonly (string Name,float[] Values)[] CurveLibrary=
    [
        ("恒定",[1,1]),("渐入",[0,1]),("渐出",[1,0]),("呼吸",[.25f,.55f,1,.55f,.25f]),
        ("闪烁",[0,1,.1f,.9f,0]),("爆发",[0,1,.42f,.19f,0]),("回弹",[0,1,.38f,.72f,.5f]),
        ("脉冲",[0,0,1,1,0,0]),("双峰",[.1f,1,.4f,.85f,.1f]),("拖尾",[1,.37f,.12f,.04f,0])
    ];

    void OpenCurveStudio(FxChannel initial)
    {
        var source=graph.Layers[row];
        var original=JsonSerializer.SerializeToUtf8Bytes(source.Life);
        var draft=JsonSerializer.Deserialize<FxLife>(original)!;
        var edits=new Stack<byte[]>();var future=new Stack<byte[]>();
        var window=new Window{Title="生命周期曲线   /   "+source.Name,Owner=Window.GetWindow(this),Background=Back,
            Foreground=White,Width=Math.Min(1030,SystemParameters.WorkArea.Width),Height=Math.Min(660,SystemParameters.WorkArea.Height),
            MinWidth=680,MinHeight=460,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            ShowInTaskbar=false,FontFamily=FontFamily,FontSize=12};
        var body=new DockPanel{Margin=new Thickness(10)};window.Content=body;
        var channels=new WrapPanel{Background=Header};DockItem(body,channels,Dock.Top);
        var actions=new WrapPanel{Margin=new Thickness(0,4,0,5)};DockItem(body,actions,Dock.Top);
        var bottom=new DockPanel{Margin=new Thickness(0,7,0,0)};DockItem(body,bottom,Dock.Bottom);
        DockItem(bottom,Act("应用",()=>window.DialogResult=true,true),Dock.Right);
        DockItem(bottom,Act("取消",()=>window.DialogResult=false),Dock.Right);
        var note=Label("框选或 Ctrl 多选    ·    右键拖动平移    ·    滚轮缩放    ·    双击新增    ·    Delete 删除",Dim);
        DockItem(bottom,note);
        var right=new StackPanel();
        DockItem(body,new ScrollViewer{Content=right,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            Width=230,Background=Pane,Margin=new Thickness(8,0,0,0)},Dock.Right);
        var frame=new Border{BorderBrush=Edge,BorderThickness=new Thickness(1)};DockItem(body,frame);
        var preview=new FxView{GridVisible=true,Height=135,Seconds=view.Seconds};
        var current=initial;
        FxCurve curve=null!;
        bool overlays=true,handles=true,linked=false;
        var channelButtons=new List<Button>();
        void PreviewDraft()
        {
            var layers=graph.Layers.ToList();
            layers[row]=new FxLayer{Name=source.Name,Emit=source.Emit,Move=source.Move,Life=draft,Draw=source.Draw,Keys=source.Keys};
            preview.Graph=graph.WithLayers(layers);
            preview.RefreshParticles();
        }
        void Before(){edits.Push(JsonSerializer.SerializeToUtf8Bytes(draft));future.Clear();}
        void RestoreCurve(Stack<byte[]> from,Stack<byte[]> to)
        {
            if(!from.TryPop(out var bytes))return;
            to.Push(JsonSerializer.SerializeToUtf8Bytes(draft));
            draft=JsonSerializer.Deserialize<FxLife>(bytes)!;Switch(current);
        }
        void Field(string title,FrameworkElement element)
        {
            var row=new DockPanel{Margin=new Thickness(6,2,6,2)};
            var label=Label(title,Dim);label.Width=90;
            DockItem(row,label);DockItem(row,element);Put(right,row);
        }
        void Switch(FxChannel channel)
        {
            current=channel;
            for(int i=0;i<channelButtons.Count;i++)channelButtons[i].Background=i==(int)current?Active:Header;
            curve=new FxCurve(draft,current,Before,PreviewDraft)
            {
                Advanced=true,Overlay=overlays,Tangents=handles,Linked=linked,Cursor=Cursors.Cross,Focusable=true,
                ToolTip="金色圆点分别调整进入和离开切线，空心方块调整随机下限"
            };
            frame.Child=curve;
            right.Children.Clear();Put(right,preview);
            var seek=new Slider{Minimum=0,Maximum=graph.Duration,Value=preview.Seconds,IsMoveToPointEnabled=true,Margin=new Thickness(8,4,8,4)};
            seek.ValueChanged+=(_,_)=>{preview.Seconds=(float)seek.Value;PreviewDraft();};
            Put(right,seek);PreviewDraft();
            var selected=Label("",Mint);selected.Margin=new Thickness(8,5,5,5);Put(right,selected);
            var time=Scalar(0,v=>curve.Adjust(v/100,curve.Values[curve.Selected]));
            var value=Scalar(0,v=>curve.Adjust(curve.Times[curve.Selected],v));
            var incoming=Scalar(0,v=>curve.HandleValue(v,false));
            var outgoing=Scalar(0,v=>curve.HandleValue(v,true));
            var left=Scalar(0,v=>curve.HandleValue(draft.Handles(current).Incoming[curve.Selected],false,v/100));
            var rightWeight=Scalar(0,v=>curve.HandleValue(draft.Handles(current).Outgoing[curve.Selected],true,v/100));
            var minimum=Scalar(0,curve.Minimum);
            Field("时间 (%)",time);Field("上限 / 数值",value);Field("左手柄高度",incoming);Field("右手柄高度",outgoing);
            Field("左权重 (%)",left);Field("右权重 (%)",rightWeight);
            Put(right,Act("所选切线水平",curve.Flatten));
            var random=Act("",()=>curve.SetLower(!curve.Randomized));
            Put(right,random);Field("随机下限",minimum);
            Field("时间缩放 ×",Scalar(1,v=>{if(v>0 && !curve.Scale(v,1))note.Text="缩放后会超出范围或覆盖相邻点。";}));
            Field("数值缩放 ×",Scalar(1,v=>{if(v>=0)curve.Scale(1,v);}));
            Put(right,Act("重置为当前插值",curve.AutoTangents));
            void Read()
            {
                int i=curve.Selected;var shape=draft.Handles(current);
                static string F(float value)=>value.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture);
                selected.Text=$"{CurveNames[(int)current]}    已选 {curve.Count} / {curve.Values.Length}";
                time.Text=F(curve.Times[i]*100);value.Text=F(curve.Values[i]);
                time.IsEnabled=i>0 && i<curve.Values.Length-1;
                incoming.Text=F(shape.Incoming[i]);incoming.IsEnabled=i>0;
                outgoing.Text=F(shape.Outgoing[i]);outgoing.IsEnabled=i<curve.Values.Length-1;
                left.Text=F((shape.InWeight?[i]??1f/3)*100);left.IsEnabled=incoming.IsEnabled;
                rightWeight.Text=F((shape.OutWeight?[i]??1f/3)*100);rightWeight.IsEnabled=outgoing.IsEnabled;
                random.Content=curve.Randomized?"关闭随机范围":"启用随机上下限";
                minimum.IsEnabled=curve.Randomized;minimum.Text=F(shape.Lower?[i]??curve.Values[i]);
            }
            curve.Readout=Read;Read();curve.Focus();
        }
        foreach(var ch in Enum.GetValues<FxChannel>())
        {
            var button=Act(CurveNames[(int)ch],()=>Switch(ch));
            button.Foreground=ch switch{FxChannel.Size=>Brushes.DeepSkyBlue,FxChannel.Opacity=>Brushes.MediumAquamarine,
                FxChannel.Speed=>Brushes.SandyBrown,_=>Brushes.Orchid};
            channelButtons.Add(button);Put(channels,button);
        }
        void Toggle(string name,Action<bool> set,bool initialValue=true)
        {
            var control=new CheckBox{Content=name,IsChecked=initialValue,Foreground=White,VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(14,0,0,0)};
            control.Click+=(_,_)=>{set(control.IsChecked==true);curve.InvalidateVisual();};Put(channels,control);
        }
        Toggle("叠加全部曲线",value=>curve.Overlay=overlays=value);
        Toggle("切线手柄",value=>curve.Tangents=handles=value);
        Toggle("联动切线",value=>curve.Linked=linked=value,false);
        void Copy(){copiedCurve=curve.Copy();note.Text="已复制所选点。选择起始位置后粘贴。";}
        void Paste()
        {
            if(copiedCurve!=null)note.Text=curve.Paste(copiedCurve,curve.Times[curve.Selected])?"已粘贴关键帧":"无法粘贴，请检查 32 点上限和间距。";
        }
        Put(actions,Act("撤销",()=>RestoreCurve(edits,future)));Put(actions,Act("重做",()=>RestoreCurve(future,edits)));
        Put(actions,Act("全选",()=>curve.All()));Put(actions,Act("复制",Copy));Put(actions,Act("粘贴",Paste));
        Put(actions,Act("复制整曲线",()=>{copiedCurve=curve.CopyAll();note.Text="已复制完整曲线、权重与随机范围。";}));
        Put(actions,Act("替换整曲线",()=>{if(copiedCurve!=null)curve.Replace(copiedCurve);}));
        Put(actions,Act("镜像时间",()=>curve.Mirror(true)));Put(actions,Act("镜像数值",()=>curve.Mirror(false)));
        Put(actions,Act("复位视图",()=>curve.ResetView()));
        var library=Act("预设库 ▾",accent:true);
        library.Click+=(_,_)=>{
            var menu=new ContextMenu{PlacementTarget=library};
            void PresetFile(string label,Action action)
            {
                var entry=new MenuItem{Header=label};
                entry.Click+=(_,_)=>{
                    try{action();}
                    catch(Exception ex){note.Text=ex.GetBaseException().Message;}
                };
                menu.Items.Add(entry);
            }
            PresetFile("从 .cgcurve 导入到当前通道…",()=>OpenCurveFile(curve));
            PresetFile("将当前通道导出为 .cgcurve…",()=>SaveCurveFile(curve,current));
            menu.Items.Add(new Separator());
            foreach(var (name,values) in CurveLibrary)
            {
                var item=new MenuItem{Header=name};
                item.Click+=(_,_)=>curve.Set(values.Select(v=>v*FxLife.Limit(current)).ToArray(),
                    Enumerable.Range(0,values.Length).Select(i=>(float)i/(values.Length-1)).ToArray());
                menu.Items.Add(item);
            }
            menu.IsOpen=true;
        };
        Put(actions,library);Switch(initial);
        window.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape){window.DialogResult=false;e.Handled=true;return;}
            if(e.OriginalSource is TextBox)return;
            if(e.Key==Key.Delete)curve.Delete();
            else if(Keyboard.Modifiers!=ModifierKeys.Control)return;
            else if(e.Key==Key.Z)RestoreCurve(edits,future);
            else if(e.Key==Key.Y)RestoreCurve(future,edits);
            else if(e.Key==Key.A)curve.All();
            else if(e.Key==Key.C)Copy();
            else if(e.Key==Key.V)Paste();
            else return;
            e.Handled=true;
        };
        if(window.ShowDialog()==true && !original.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(draft)))
            Revise(()=>source.Life=draft);
    }
}
