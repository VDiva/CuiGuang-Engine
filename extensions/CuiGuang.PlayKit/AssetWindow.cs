using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace CuiGuang.PlayKit;

internal sealed class AssetDocument : Window
{
    readonly AssetType type;
    readonly TextBlock name=Ui.Text("",17,"#EAF1F9",true),state=Ui.Text("",13,"#A6BED3");
    readonly Func<string?> resolve;
    readonly Action notify;
    readonly DispatcherTimer poll=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(450)};
    readonly AssetContent editor;
    public Control Panel=>editor.Panel;
    public bool Dirty=>editor.Dirty();
    public string FilePath {get;private set;}
    (long ticks,long length) version;
    static (long,long) Version(string path)
    {
        var file=new FileInfo(path);
        return file.Exists?(file.LastWriteTimeUtc.Ticks,file.Length):(-1,-1);
    }
    public AssetDocument(Window? owner,AssetType spec,string path,Func<string?> locate,Action saved)
    {
        type=spec;FilePath=path;resolve=locate;notify=saved;version=Version(path);
        if(owner!=null){Owner=owner;ShowInTaskbar=false;}
        WindowStartupLocation=owner==null?WindowStartupLocation.CenterScreen:WindowStartupLocation.CenterOwner;
        bool compact=spec.Suffix is ".cginput" or ".cgaudio" or ".cgdisplay";
        Width=Math.Min(compact?650:1280,SystemParameters.WorkArea.Width*.95);
        Height=Math.Min(compact?805:840,SystemParameters.WorkArea.Height*.94);
        MinHeight=485;MinWidth=compact?475:950;
        AssetContent.Configure(this);
        var layout=new DockPanel();Content=layout;
        var label=Ui.Text(type.Title,14,type.Color,true);label.Margin=new Thickness(8,0,16,0);
        state.Margin=new Thickness(12,0,16,0);
        name.TextWrapping=TextWrapping.NoWrap;name.TextTrimming=TextTrimming.CharacterEllipsis;
        var save=Ui.Btn("保存    Ctrl + S",()=>SaveNow(),true);
        Ui.Dock(layout,Ui.Card(Ui.Split((-1,label),(0,name),(-1,state),(-1,save)),"#142434",9),Dock.Top);
        editor=type.Edit(path);
        editor.Panel.Margin=new Thickness(10);
        layout.Children.Add(editor.Panel);
        PreviewKeyDown+=(_,e)=>{
            if(Keyboard.Modifiers!=ModifierKeys.Control)return;
            if(e.Key==Key.S){e.Handled=true;if(!e.IsRepeat)SaveNow();}
            if(e.Key==Key.W){e.Handled=true;Close();}
        };
        poll.Tick+=(_,_)=>RefreshTitle();
        Loaded+=(_,_)=>{RefreshTitle();poll.Start();};
        Closing+=(_,e)=>{
            if(!Dirty)return;
            var pick=MessageBox.Show(this,$"保存对「{Path.GetFileName(FilePath)}」的更改吗？","关闭资源",MessageBoxButton.YesNoCancel,MessageBoxImage.Question);
            e.Cancel=pick==MessageBoxResult.Cancel || (pick==MessageBoxResult.Yes&&!SaveNow());
        };
        Closed+=(_,_)=>{poll.Stop();editor.Dispose();};
        RefreshTitle();
    }
    public void RefreshTitle()
    {
        var actual=resolve();
        if(actual!=null)FilePath=actual;
        string marker=Dirty?" *":"";
        name.Text=Path.GetFileName(FilePath)+marker;
        Title=name.Text+"  ·  "+type.Title+"编辑器";
        name.ToolTip=FilePath;
        state.Text=actual==null?"源文件已移走":marker.Length>0?"有未保存的修改":"已保存";
    }
    public bool SaveNow()
    {
        try
        {
            string? path=resolve();
            if(path==null||!File.Exists(path))throw new IOException("资源已被移走，请先在项目内还原。");
            if(Version(path)!=version && MessageBox.Show(this,"磁盘上的资源已被更改。仍用当前内容覆盖吗？","资源有更新",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return false;
            editor.Save(path);
            version=Version(path);
            notify();RefreshTitle();return true;
        }
        catch(Exception ex){MessageBox.Show(this,ex.GetBaseException().Message,"资源保存失败",MessageBoxButton.OK,MessageBoxImage.Warning);return false;}
    }
    public void BringForward()
    {
        if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;
        Activate();Focus();
    }
}
