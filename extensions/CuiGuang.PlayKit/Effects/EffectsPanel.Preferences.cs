using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FilePath=System.IO.Path;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class EffectsPanel
{
    sealed class Preferences
    {
        public double Detail {get;set;}=.31;
        public double Stack {get;set;}=1.13;
        public double Tracks {get;set;}=.46;
        public HashSet<FxUpdateKind> Favorites {get;set;}=[];
        public static string FileName=>FilePath.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData),"CuiGuang","PlayKit","effects-workspace.json");
        public static Preferences Read()
        {
            try
            {
                if(File.Exists(FileName) && new FileInfo(FileName).Length<=16384 &&
                   JsonSerializer.Deserialize<Preferences>(File.ReadAllBytes(FileName)) is
                   {Detail:>.01 and <100,Stack:>.01 and <100,Tracks:>.01 and <100,Favorites:not null} prefs)
                    return prefs;
            }
            catch(Exception ex) when(ex is JsonException or IOException or UnauthorizedAccessException){}
            return new Preferences();
        }
    }
    readonly Preferences prefs=Preferences.Read();
    internal double[] WorkspaceRatios()=>[prefs.Detail,prefs.Stack,prefs.Tracks];
    internal Action<double[]>? LoadWorkspace {get;private set;}
    void StorePreferences()
    {
        Guard(()=>{
            string path=Preferences.FileName;
            Directory.CreateDirectory(FilePath.GetDirectoryName(path)!);
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(prefs));File.Move(temp,path,true);}
            finally{if(File.Exists(temp))File.Delete(temp);}
        });
    }
    void SetupWorkspacePreferences(Grid work,Grid upper,Grid editing)
    {
        static GridLength Stars(double weight)=>new(weight,GridUnitType.Star);
        void Apply()
        {
            work.ColumnDefinitions[0].Width=Stars(1);work.ColumnDefinitions[2].Width=Stars(prefs.Detail);
            upper.ColumnDefinitions[0].Width=Stars(1);
            if(!compact)upper.ColumnDefinitions[2].Width=Stars(prefs.Stack);
            editing.RowDefinitions[0].Height=Stars(1);editing.RowDefinitions[2].Height=Stars(prefs.Tracks);
        }
        LoadWorkspace=values=>{
            if(values is not {Length:3} || values.Any(v=>v is not (>.01 and <100)))return;
            (prefs.Detail,prefs.Stack,prefs.Tracks)=(values[0],values[1],values[2]);Apply();
        };
        Apply();
        foreach(var splitter in new[]{work,upper,editing}.SelectMany(g=>g.Children.OfType<GridSplitter>()))
            splitter.DragCompleted+=(_,_)=>{
                double Weight(GridLength a,GridLength b)=>Math.Clamp(a.Value/Math.Max(.0001,b.Value),.02,99);
                prefs.Detail=Weight(work.ColumnDefinitions[2].Width,work.ColumnDefinitions[0].Width);
                if(!compact)prefs.Stack=Weight(upper.ColumnDefinitions[2].Width,upper.ColumnDefinitions[0].Width);
                prefs.Tracks=Weight(editing.RowDefinitions[2].Height,editing.RowDefinitions[0].Height);
                StorePreferences();
            };
        var reset=new MenuItem{Header="恢复默认面板尺寸"};
        reset.Click+=(_,_)=>{
            prefs.Detail=.31;prefs.Stack=1.13;prefs.Tracks=.46;Apply();StorePreferences();
        };
        previewOptions.Items.Add(reset);
        PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.K && Keyboard.Modifiers==ModifierKeys.Control && graph!=null)
            {
                OpenUpdatePicker(row,previewHost);e.Handled=true;
            }
        };
    }
}
