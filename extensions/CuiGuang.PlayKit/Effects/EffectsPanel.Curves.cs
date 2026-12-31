using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class EffectsPanel
{
    float[]? copiedCurve;

    FrameworkElement CurveEditor(string caption,float[] points,float maximum)
    {
        var body=new StackPanel {Margin=new Thickness(0,0,0,9)};
        var inputs=new UniformGrid { Rows=1, Columns=points.Length };
        void Readout()
        {
            for(int i=0;i<inputs.Children.Count;i++)
                ((TextBox)inputs.Children[i]).Text=points[i].ToString("0.###",CultureInfo.InvariantCulture);
        }
        var curve=new FxCurve(points,maximum,()=>BeforeEdit(),()=>{Readout();Edited();})
            { Height=88, Cursor=Cursors.SizeNS };
        void Set(float[] source)
        {
            if(points.SequenceEqual(source)) return;
            BeforeEdit(); source.CopyTo(points,0); Readout(); curve.InvalidateVisual(); Edited();
        }
        var tools=Act("预设 ▾");
        tools.Padding=new Thickness(4,2,4,2);
        tools.Click+=(_,_)=>{
            var menu=new ContextMenu { PlacementTarget=tools };
            void Option(string name, Action run,bool enabled=true)
            {
                var m=new MenuItem {Header=name,IsEnabled=enabled};
                m.Click+=(_,_)=>run(); menu.Items.Add(m);
            }
            Option("匀速上升",()=>Set([0,maximum*.25f,maximum*.5f,maximum*.75f,maximum]));
            Option("匀速下降",()=>Set([maximum,maximum*.75f,maximum*.5f,maximum*.25f,0]));
            Option("淡入淡出",()=>Set([0,maximum*.7f,maximum,maximum*.7f,0]));
            Option("反向",()=>Set(points.Reverse().ToArray()));
            menu.Items.Add(new Separator());
            Option("复制曲线",()=>copiedCurve=points.Select(p=>p/maximum).ToArray());
            Option("粘贴并适配范围",()=>Set(copiedCurve!.Select(p=>p*maximum).ToArray()),copiedCurve!=null);
            menu.IsOpen=true;
        };
        var bar=new DockPanel();
        DockItem(bar,tools,Dock.Right); DockItem(bar,Label(caption,Dim));
        body.Children.Add(bar); body.Children.Add(curve); body.Children.Add(inputs);
        for(int i=0;i<points.Length;i++)
        {
            int index=i;
            var input=new TextBox {Foreground=White,Background=Back,BorderBrush=Edge,TextAlignment=TextAlignment.Center,
                ToolTip=$"生命周期 {i*25}%   ·   0 – {maximum}",Margin=new Thickness(1,2,1,0),FontSize=11,Padding=new Thickness(1,3,1,3)};
            void Commit()
            {
                if(input.Text!=points[index].ToString("0.###",CultureInfo.InvariantCulture) && float.TryParse(input.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out float n) && float.IsFinite(n))
                {
                    var copy=points.ToArray(); copy[index]=Math.Clamp(n,0,maximum); Set(copy);
                }
                Readout();
            }
            input.LostKeyboardFocus+=(_,_)=>Commit();
            input.PreviewKeyDown+=(_,e)=>{
                if(e.Key==Key.Enter) Commit();
                else if(e.Key==Key.Escape) Readout();
                else return;
                input.SelectAll(); e.Handled=true;
            };
            inputs.Children.Add(input);
        }
        Readout();
        return body;
    }
}
