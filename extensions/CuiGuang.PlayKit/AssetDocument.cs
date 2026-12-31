using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace CuiGuang.PlayKit;

// The editor and the standalone resource browser use the same file handlers.
internal sealed record AssetType(string Suffix,string Title,string Icon,string Color,Action<string> Create)
{
    public static readonly AssetType[] All=[
        new(".cgmat","材质","material","#8ECB97",MaterialPanel.CreateAsset),
        new(".cgfx","粒子特效","sun","#FFB957",Effects.EffectsPanel.CreateAsset),
        new(".cganim","角色动画","play","#84BEFF",Animation.AnimationPanel.CreateAsset),
        new(".cgphys","物理场景","cube","#FE9365",Physics.PhysicsPanel.CreateAsset),
        new(".cgnav","导航网格","grid","#8FE3DC",NavPanel.CreateAsset),
        new(".cgplay","关卡集","scene","#B8A2FE",path=>Campaign.Generate(2718,1,4,4).Pack(path)),
        new(".cginput","输入映射","game","#FFABA6",path=>SettingsPanel.CreateAsset(path)),
        new(".cgaudio","音频混音","bars","#BBABFF",path=>SettingsPanel.CreateAsset(path)),
        new(".cgdisplay","画面与辅助","sliders","#8DBBEA",path=>SettingsPanel.CreateAsset(path))
    ];
    public static AssetType? Find(string ext)=>All.FirstOrDefault(t=>string.Equals(ext,t.Suffix,StringComparison.OrdinalIgnoreCase));
    public void CreateNew(string path)
    {
        var folder=Path.GetDirectoryName(path)!;
        string temp=Path.Combine(folder,"."+Guid.NewGuid().ToString("N")+Suffix);
        try { Create(temp); File.Move(temp,path,false); }
        finally { if(File.Exists(temp))File.Delete(temp); }
    }
    public AssetContent Edit(string path)
    {
        switch(Suffix)
        {
            case ".cgfx":
                var fx=new Effects.EffectsPanel(path);return new(fx,()=>fx.IsDirty,fx.SaveAsset);
            case ".cganim":
                var motion=new Animation.AnimationPanel(path);return new(motion,()=>motion.IsDirty,motion.SaveAsset);
            case ".cgphys":
                var phys=new Physics.PhysicsPanel(path);return new(phys,()=>phys.IsDirty,phys.SaveAsset);
            case ".cgnav":
                var nav=new NavPanel(path);return new(nav,()=>nav.IsDirty,nav.SaveAsset);
            case ".cgmat":
                var mat=new MaterialPanel(path);return new(mat,()=>mat.IsDirty,mat.SaveAsset);
            case ".cgplay":
                var levels=new Workshop(Options.Load(),false,documentMode:true);
                try { levels.LoadDocument(path); }
                catch { levels.Dispose(); throw; }
                return new(levels,()=>levels.IsDirty,levels.SaveAsset);
            default:
                var settings=new SettingsPanel(path);return new(settings,()=>settings.IsDirty,settings.SaveAsset);
        }
    }
}
internal sealed record AssetContent(Control Panel,Func<bool> Dirty,Action<string> Save) : IDisposable
{
    public void Dispose() => (Panel as IDisposable)?.Dispose();

    // Keep the content independent from the toolbar templates of its host.
    public static void Configure(Control host)
    {
        host.Background=Ui.Ink("#0C1621");host.FontSize=14;
        host.FontFamily=new System.Windows.Media.FontFamily("Microsoft YaHei UI");
        host.UseLayoutRounding=true;host.Foreground=Ui.Ink("#DCE9F5");
        foreach(Type control in new[]{typeof(Button),typeof(ComboBox),typeof(ComboBoxItem),typeof(TextBox),typeof(CheckBox),typeof(Slider),typeof(ScrollViewer),typeof(System.Windows.Controls.Primitives.ScrollBar)})
            host.Resources[control]=new Style(control);
    }
}
