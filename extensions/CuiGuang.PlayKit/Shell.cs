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

public sealed class Shell : Window
{
    readonly ContentControl body=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
    readonly Dictionary<string,Control> opened=[];
    readonly List<Button> tabs=[];
    readonly Workshop adventure;
    readonly string[] titles=["关卡工坊","角色动画","物理交互","特效编辑","导航网格","设置与声音"];
    readonly bool checking;
    readonly string? pack;
    readonly bool player;
    public Shell(bool check,string? path,bool playerMode=false)
    {
        checking=check;pack=path;player=playerMode;
        Title="淬光  ·  游戏制作工坊";Width=1370;Height=870;MinWidth=1060;MinHeight=700;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Background=Ui.Ink("#0A1420");FontFamily=new FontFamily("Microsoft YaHei UI");FontSize=14;
        var root=new DockPanel();Content=root;
        var mark=Ui.Text("◈   淬光    /    PLAY KIT",17,"#62E5C4",true);mark.Margin=new Thickness(8,0,32,0);
        var strip=Ui.Line(mark);
        for(int n=0;n<titles.Length;n++)
        {
            int page=n;
            var b=Ui.Btn(titles[n],()=>ShowPage(page));
            tabs.Add(b);strip.Children.Add(b);
        }
        var full=Ui.Btn("全屏  F11",Toggle);
        var top=Ui.Card(Ui.Split((0,strip),(-1,full)),"#101F30",10);
        Ui.Dock(root,top,Dock.Top);
        body.Margin=new Thickness(14);root.Children.Add(body);
        adventure=new Workshop(check?new Options():Options.Load(),check,player);
        if(player)
        {
            top.Visibility=Visibility.Collapsed;
            adventure.OpenSettings=()=>ShowPage(5);
            body.Margin=new Thickness(0);
            Title="星钥回廊  ·  淬光引擎";
        }
        opened.Add(titles[0],adventure);
        ShowPage(0);
        PreviewKeyDown+=(_,e)=>
        {
            if(e.Key==Key.F11){Toggle();e.Handled=true;}
            if(player&&e.Key==Key.Escape)
            {
                if(body.Content!=adventure)ShowPage(0);
                else adventure.Menu();
                e.Handled=true;return;
            }
            if(e.Key==Key.Escape&&WindowStyle==WindowStyle.None){Toggle();e.Handled=true;}
        };
        Closed+=(_,_)=>adventure.Dispose();
        Loaded+=async (_,_)=>{
            ApplyWindow(adventure.Settings);
            await adventure.Boot(pack);
            if(checking)await Smoke();
        };
    }
    void Toggle()
    {
        adventure.Settings.Full=WindowStyle!=WindowStyle.None;
        ApplyWindow(adventure.Settings);
    }
    void ApplyWindow(Options o)
    {
        if(o.Full){WindowState=WindowState.Normal;WindowStyle=WindowStyle.None;WindowState=WindowState.Maximized;}
        else if(WindowStyle==WindowStyle.None){WindowState=WindowState.Normal;WindowStyle=WindowStyle.SingleBorderWindow;}
    }
    void ShowPage(int i)
    {
        for(int n=0;n<tabs.Count;n++)
        {
            tabs[n].Background=Ui.Ink(n==i?"#203F49":"#101F30");
            tabs[n].Foreground=Ui.Ink(n==i?"#76E9D2":"#B6C7D7");
        }
        if(!opened.TryGetValue(titles[i],out var page))
        {
            page=i switch{
                1=>new Animation.AnimationPanel(),
                2=>new Physics.PhysicsPanel(),
                3=>new Effects.EffectsPanel(),
                4=>new NavPanel(),
                _=>new SettingsPanel(adventure,ApplyWindow)
            };
            opened[titles[i]]=page;
        }
        if(player && i==5)
        {
            var root=new DockPanel();
            var back=Ui.Btn("返回游戏   Esc",()=>ShowPage(0),true);
            back.HorizontalAlignment=HorizontalAlignment.Left;Ui.Dock(root,back,Dock.Top);
            root.Children.Add(page);body.Content=root;
        }
        else
        {
            if(player && body.Content is DockPanel old)old.Children.Clear();
            body.Content=page;
        }
        Keyboard.ClearFocus();
    }
    async Task Smoke()
    {
        try
        {
            var dir=Entry.Output;
            for(int n=0;n<(player?1:titles.Length);n++)
            {
                ShowPage(n);
                await Task.Delay(n==0?1200:420);
                UpdateLayout();
                if(n==0&&adventure.Frames==0)throw new Exception("关卡没有渲染帧 "+adventure.Status);
                var bmp=new RenderTargetBitmap((int)ActualWidth,(int)ActualHeight,96,96,PixelFormats.Pbgra32);
                bmp.Render((Visual)Content);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));
                using var file=File.Create(Path.Combine(dir,$"page-{n}.png"));encoder.Save(file);
            }
            ShowPage(0);
            if(player)adventure.Menu();
            int before=adventure.Frames;
            await Task.Delay(640);
            if(adventure.Frames<=before)throw new InvalidOperationException("未能继续关卡渲染");
            if(adventure.ToggleAtlasForCheck())
            {
                await Task.Delay(180);
                UpdateLayout();
                var atlas=new RenderTargetBitmap((int)ActualWidth,(int)ActualHeight,96,96,PixelFormats.Pbgra32);
                atlas.Render((Visual)Content);
                var map=new PngBitmapEncoder();
                map.Frames.Add(BitmapFrame.Create(atlas));
                using var file=File.Create(Path.Combine(dir,"map.png"));map.Save(file);
                adventure.ToggleAtlasForCheck();
            }
            await adventure.VerifySwitch();
            File.WriteAllText(Path.Combine(dir,"window.txt"),$"{(player?1:titles.Length)} pages · {adventure.Frames} frames · {adventure.Status}");
            Application.Current.Shutdown(0);
        }
        catch(Exception e){Entry.Fail(e);}
    }
}

