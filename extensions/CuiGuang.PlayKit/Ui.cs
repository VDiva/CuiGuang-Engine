using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CuiGuang.PlayKit;

static class Ui
{
    static readonly Dictionary<string,Brush> palette=[];
    public static Brush Ink(string color)
    {
        if(palette.TryGetValue(color,out var value))return value;
        var b=(SolidColorBrush)new BrushConverter().ConvertFromString(color)!;b.Freeze();palette[color]=b;return b;
    }
    public static TextBlock Text(string title,double size=14,string color="#E3EDF3",bool bold=false)=>new()
    {Text=title,FontSize=size,Foreground=Ink(color),FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
    public static Button Btn(string label,Action click,bool main=false)
    {
        var button=new Button{Content=label,Foreground=Ink(main?"#0B262A":"#E5F1F7"),Background=Ink(main?"#63E4C6":"#203448"),
            BorderThickness=new Thickness(0),Padding=new Thickness(13,8,13,8),Margin=new Thickness(2,2,2,2),Cursor=Cursors.Hand,FontSize=14,Focusable=false};
        var border=new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty,new CornerRadius(6));
        border.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.PaddingProperty,new TemplateBindingExtension(Control.PaddingProperty));
        var content=new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        content.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        border.AppendChild(content);
        button.Template=new ControlTemplate(typeof(Button)){VisualTree=border};
        button.MouseEnter+=(_,_)=>button.Opacity=.78;button.MouseLeave+=(_,_)=>button.Opacity=1;
        button.Click+=(_,_)=>click();return button;
    }
    public static Border Card(UIElement content,string color="#132232",int pad=12)=>new(){Background=Ink(color),Padding=new Thickness(pad),CornerRadius=new CornerRadius(10),Child=content};
    public static StackPanel Line(params UIElement[] parts)
    {
        var row=new StackPanel{Orientation=Orientation.Horizontal};
        foreach(var el in parts)row.Children.Add(el);return row;
    }
    public static Grid Split(params (double Width,UIElement Child)[] parts)
    {
        var g=new Grid();foreach(var(w,child) in parts)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition{Width=w==0?new GridLength(1,GridUnitType.Star):w<0?GridLength.Auto:new GridLength(w)});
            Grid.SetColumn(child,g.ColumnDefinitions.Count-1);g.Children.Add(child);
        }
        return g;
    }
    public static void Dock(DockPanel parent,UIElement element,Dock edge)
    {DockPanel.SetDock(element,edge);parent.Children.Add(element);}
}
