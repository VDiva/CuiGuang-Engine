using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class EffectsPanel
{
    FxCurve.Block? copiedCurve;

    FrameworkElement CurveEditor(string caption,FxLife life,FxChannel channel)
    {
        float maximum=FxLife.Limit(channel);
        var body=new StackPanel {Margin=new Thickness(0,0,0,9)};
        var curve=new FxCurve(life,channel,()=>BeforeEdit(),Edited)
            { Height=88, Cursor=Cursors.Cross,
                ToolTip="双击添加，拖动改变时间和值，右键删除中间控制点" };
        var inputs=new DockPanel();
        var timeBox=Scalar(0,t=>curve.Adjust(t/100,curve.Values[curve.Selected]));
        var valueBox=Scalar(0,v=>curve.Adjust(curve.Times[curve.Selected],v));
        void Readout()
        {
            int i=curve.Selected;
            timeBox.Text=(curve.Times[i]*100).ToString("0.###",CultureInfo.InvariantCulture);
            timeBox.IsReadOnly=i==0||i==curve.Values.Length-1;
            valueBox.Text=curve.Values[i].ToString("0.###",CultureInfo.InvariantCulture);
        }
        curve.Readout=Readout;
        DockItem(inputs,Label("时间 %",Dim,11));DockItem(inputs,timeBox);
        DockItem(inputs,Label("值",Dim,11));DockItem(inputs,valueBox);
        var tools=Act("预设 ▾");
        tools.Padding=new Thickness(4,2,4,2);
        tools.Click+=(_,_)=>{
            var menu=new ContextMenu { PlacementTarget=tools };
            void Option(string name,Action run,bool enabled=true)
            {
                var m=new MenuItem {Header=name,IsEnabled=enabled};
                m.Click+=(_,_)=>run();menu.Items.Add(m);
            }
            void Set(float[] v)=>curve.Set(v,[0,.25f,.5f,.75f,1]);
            Option("匀速上升",()=>Set([0,maximum*.25f,maximum*.5f,maximum*.75f,maximum]));
            Option("匀速下降",()=>Set([maximum,maximum*.75f,maximum*.5f,maximum*.25f,0]));
            Option("淡入淡出",()=>Set([0,maximum*.7f,maximum,maximum*.7f,0]));
            Option("反向",()=>{curve.All();curve.Mirror(true);curve.Select(1);});
            menu.Items.Add(new Separator());
            Option("打开曲线工作台…",()=>OpenCurveStudio(channel));
            Option("复制曲线",()=>copiedCurve=curve.CopyAll());
            Option("粘贴并适配范围",()=>curve.Replace(copiedCurve!),copiedCurve!=null);
            menu.Items.Add(new Separator());
            Option("导入到此通道…",()=>Guard(()=>OpenCurveFile(curve)));
            Option("导出曲线…",()=>Guard(()=>SaveCurveFile(curve,channel)));
            menu.IsOpen=true;
        };
        var bar=new DockPanel();
        DockItem(bar,tools,Dock.Right);DockItem(bar,Label(caption,Dim));
        body.Children.Add(bar);body.Children.Add(curve);body.Children.Add(inputs);
        Readout();return body;
    }

    static LinearGradientBrush Gradient(FxLife life)
    {
        static Color ColorFor(string hex)=>(Color)ColorConverter.ConvertFromString(hex);
        var brush=new LinearGradientBrush(ColorFor(life.Start),ColorFor(life.End),0);
        foreach(var stop in life.Gradient)brush.GradientStops.Add(new GradientStop(ColorFor(stop.Color),stop.Time));
        return brush;
    }

    FrameworkElement GradientEditor(FxLife life)
    {
        var panel=new StackPanel();
        var ramp=new Border{Height=16,Margin=new Thickness(2,6,2,2),Background=Gradient(life)};
        Put(panel,ramp);
        var previous=updateSummary;
        updateSummary=()=>{previous?.Invoke();ramp.Background=Gradient(life);};
        foreach(var stop in life.Gradient)
        {
            var row=new DockPanel();
            var remove=Act("移除",()=>Revise(()=>life.Gradient.Remove(stop)));
            DockItem(row,remove,Dock.Right);DockItem(row,Label("%",Dim));
            var percent=Scalar(stop.Time*100,value=>{
                float t=Math.Clamp(value/100,.001f,.999f);
                if(life.Gradient.Any(s=>Math.Abs(s.Time-t)<.0001f))return;
                Revise(()=>{stop.Time=t;life.Gradient.Sort((a,b)=>a.Time.CompareTo(b.Time));});
            });
            percent.Width=54;DockItem(row,percent);
            var chip=Act(stop.Color);
            chip.BorderBrush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(stop.Color));
            chip.BorderThickness=new Thickness(11,0,0,0);
            chip.Click+=(_,_)=>{
                if(Editor.ColorPicker.Pick(chip,stop.Color,false,hex=>{stop.Color=hex;ramp.Background=Gradient(life);Preview();}) is {} hex && hex!=stop.Color)
                    Revise(()=>stop.Color=hex);
            };
            DockItem(row,chip);Put(panel,row);
        }
        var add=Act("＋ 渐变色标",()=>{
            float[] times=[0,..life.Gradient.Select(s=>s.Time),1];
            int index=Enumerable.Range(0,times.Length-1).MaxBy(i=>times[i+1]-times[i]);
            Revise(()=>life.Gradient.Insert(index,new FxColorStop{Time=(times[index]+times[index+1])*.5f}));
        });
        add.IsEnabled=life.Gradient.Count<16;Put(panel,add);
        return panel;
    }
}
