global using System.IO;
global using System.Windows;
global using System.Windows.Controls;
global using System.Windows.Media;
global using static CuiGuang.Toolbox.UI;
using System.Windows.Data;
using Microsoft.Win32;

namespace CuiGuang.Toolbox;

static class UI
{
    public static SolidColorBrush ColorOf(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
    public static TextBlock Label(string value, int size = 13, string ink = "#44526A") => new() {
        Text=value, FontSize=size, Foreground=ColorOf(ink), VerticalAlignment=VerticalAlignment.Center,
        Margin=new(0,4,10,4), TextTrimming=TextTrimming.CharacterEllipsis
    };
    public static TextBox Field(int width = 0) => new() { Width = width > 0 ? width : double.NaN,
        Padding=new(8,5,8,5), Margin=new(0,4,8,4), VerticalContentAlignment=VerticalAlignment.Center,
        BorderBrush=ColorOf("#CBD5E3"), Background=Brushes.White };
    public static TextBox Viewer(string hint = "") => new() {
        Text=hint, IsReadOnly=true, AcceptsReturn=true, VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Auto, FontFamily=new("Cascadia Mono, Consolas, Microsoft YaHei UI"),
        FontSize=13, Padding=new(12), Background=ColorOf("#F7F9FC"), BorderBrush=ColorOf("#DDE4EE")
    };
    public static Button Btn(string title, Func<Task> action, bool accent=false)
    {
        var button = new Button { Content=title, Style=(Style)Application.Current.FindResource(accent ? "Primary" : "Soft") };
        button.Click += async (_,_) =>
        {
            if (!button.IsEnabled) return;
            button.IsEnabled = false;
            try { await action(); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Alert(ex.GetBaseException().Message); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }
    public static Button Click(string title, Action action, bool accent=false) =>
        Btn(title, () => { action(); return Task.CompletedTask; }, accent);
    public static void Alert(string text) => MessageBox.Show(text.Length>1800 ? text[..1800]+"…" : text, "淬光工具箱", MessageBoxButton.OK,MessageBoxImage.Warning);
    public static bool Ask(string text) => MessageBox.Show(text,"确认操作",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    public static string Folder(string title)
    {
        var dlg = new OpenFolderDialog { Title=title };
        return dlg.ShowDialog()==true ? dlg.FolderName : throw new OperationCanceledException();
    }
    public static string Open(string title,string filter)
    {
        var dlg = new OpenFileDialog { Title=title, Filter=filter,CheckFileExists=true };
        return dlg.ShowDialog()==true ? dlg.FileName : throw new OperationCanceledException();
    }
    public static string Save(string name,string filter)
    {
        var dlg = new SaveFileDialog { FileName=name,Filter=filter,AddExtension=true };
        if (dlg.ShowDialog()!=true) throw new OperationCanceledException();
        if (Path.Exists(dlg.FileName)) throw new IOException("为保留原文件，请选择新名称。");
        return dlg.FileName;
    }
    public static WrapPanel Row(params UIElement[] elements)
    {
        var row = new WrapPanel { Margin=new(0,3,0,3) };
        foreach (var el in elements) row.Children.Add(el);
        return row;
    }
    public static DockPanel Layout(UIElement body,params UIElement[] header)
    {
        var panel = new DockPanel();
        foreach (var item in header) { DockPanel.SetDock(item, Dock.Top); panel.Children.Add(item); }
        panel.Children.Add(body);
        return panel;
    }
    public static Grid Split(UIElement left, UIElement right, double ratio=.52)
    {
        var grid = new Grid { Margin=new(0,6,0,0) };
        grid.ColumnDefinitions.Add(new() { Width=new(ratio,GridUnitType.Star), MinWidth=190 });
        grid.ColumnDefinitions.Add(new() { Width=new(10) });
        grid.ColumnDefinitions.Add(new() { Width=new(1-ratio,GridUnitType.Star), MinWidth=180 });
        var bar = new GridSplitter { HorizontalAlignment=HorizontalAlignment.Stretch, Background=Brushes.Transparent };
        Grid.SetColumn(bar,1); Grid.SetColumn(right,2);
        grid.Children.Add(left); grid.Children.Add(bar); grid.Children.Add(right);
        return grid;
    }
    public static DataGrid ListGrid(params (string Title,string Property,int Width)[] headings)
    {
        var grid = new DataGrid { AutoGenerateColumns=false,IsReadOnly=true,HeadersVisibility=DataGridHeadersVisibility.Column,
            CanUserAddRows=false, CanUserReorderColumns=false, RowHeight=31, ColumnHeaderHeight=34,
            GridLinesVisibility=DataGridGridLinesVisibility.Horizontal, HorizontalGridLinesBrush=ColorOf("#EAF0F6"),
            AlternatingRowBackground=ColorOf("#F9FBFD"), BorderBrush=ColorOf("#DDE4EE"), Background=Brushes.White,
            VerticalContentAlignment=VerticalAlignment.Center, SelectionUnit=DataGridSelectionUnit.FullRow };
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty,VerticalAlignment.Center));
        style.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(7,0,2,0)));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        foreach (var (title,property,width) in headings)
            grid.Columns.Add(new DataGridTextColumn { Header="  "+title,Binding=new Binding(property), ElementStyle=style,
                Width=width==0 ? new(1,DataGridLengthUnitType.Star) : new(width), MinWidth=54 });
        return grid;
    }
}
