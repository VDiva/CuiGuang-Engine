using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CuiGuang.Art;
using CuiGuang.Studio2D;
using CuiGuang.Tables;

namespace CuiGuang.Toolbox;

static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var check=args.Contains("--check");
        string? results=check?Path.GetFullPath(args.SkipWhile(x=>x!="--check").Skip(1).FirstOrDefault()??"work/toolbox-check"):null;
        if(results!=null) Directory.CreateDirectory(results);
        try
        {
            var app=new Application();
            app.Resources.MergedDictionaries.Add(new ResourceDictionary {Source=new Uri("/CuiGuang.Toolbox;component/Theme.xaml",UriKind.Relative)});
            var window=new Shell();
            if (results!=null)
            {
                window.ShowActivated=false; window.ShowInTaskbar=false; window.WindowStartupLocation=WindowStartupLocation.Manual;
                window.Left=SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth-1;
                window.Top=SystemParameters.VirtualScreenTop;
                window.Width=1250;window.Height=810;
                bool started=false;
                window.ContentRendered+=async (_,_)=>{
                    if(started) return; started=true;
                    try
                    {
                        await Checks.Run(window,results,args);
                        app.Shutdown(0);
                    }
                    catch(Exception e) {File.AppendAllText(Path.Combine(results,"checks.txt"),"FAIL  "+e+"\n"); app.Shutdown(1);}
                };
            }
            return app.Run(window);
        }
        catch(Exception ex)
        {
            if(results==null) Alert(ex.GetBaseException().Message);
            else File.AppendAllText(Path.Combine(results,"checks.txt"),"FAIL  "+ex+"\n");
            return 1;
        }
    }
}

sealed class Shell : Window
{
    readonly (string Key,string Text,string Hint,string Icon,Func<UserControl> Create)[] pages=[
        ("versions","版本管理","管理 Git 仓库和 SVN 工作副本，查看资源差异与提交历史。","\uE8AB",()=>new VersionPanel()),
        ("projects","项目工具","比较场景和预制体，备份项目或生成脚本接口文档。","\uE8B7",()=>new ProjectPanel()),
        ("art","美术资产","转换模型、生成材质、处理网格与 UV。","\uE790",()=>new ArtPanel()),
        ("studio2d","2D 工作区","绘制地图，编辑精灵与骨骼动画。按 F5 试玩。","\uE7FC",()=>new Studio2DPanel()),
        ("tables","游戏数据表","校验工作簿与跨表引用，导出运行时代码并模拟数值变化。","\uE80A",()=>new TablesPanel()),
        ("releases","游戏发布","制作完整包与增量包，安装、校验、切换版本并启动游戏。","\uE896",()=>new ReleasePanel()),
        ("logs","运行日志","查看游戏退出记录、异常信息和日志统计。","\uE9D9",()=>new LogPanel())
    ];
    readonly Dictionary<int,UserControl> cache=[];
    readonly List<Button> nav=[];
    readonly TextBlock heading=Label("",23,"#182B47"),hint=Label("",13,"#61728A");
    readonly Border body=new(){Background=Brushes.White,CornerRadius=new(10), Padding=new(16), Margin=new(0,13,0,0),
        BorderThickness=new(1),BorderBrush=ColorOf("#DBE4F0")};
    public Shell()
    {
        Title="淬光工具箱  ·  CuiGuang Engine";
        FontFamily=new FontFamily("Microsoft YaHei UI"); FontSize=13;
        Foreground=ColorOf("#1F3249"); Background=ColorOf("#F1F5FA");
        MinWidth=1000; MinHeight=650;
        Width=Math.Clamp(SystemParameters.WorkArea.Width*.93,MinWidth,1480);
        Height=Math.Clamp(SystemParameters.WorkArea.Height*.94,MinHeight,960);
        WindowStartupLocation=WindowStartupLocation.CenterScreen; UseLayoutRounding=true;
        var root=new DockPanel { Background=Background };
        var menu=new StackPanel { Margin=new(12,20,12,8) };
        var brand=Label("淬光工具箱",19,"#FFFFFF"); brand.FontWeight=FontWeights.SemiBold;
        brand.Margin=new(12,3,0,0);
        menu.Children.Add(brand);
        var sub=Label("C U I G U A N G",11,"#85A6DB"); sub.Margin=new(14,4,0,15); menu.Children.Add(sub);
        for(int i=0;i<pages.Length;i++)
        {
            int page=i;
            if(i is 0 or 2 or 5)
            {
                var group=Label(i==0?"项目协作":i==2?"内容制作":"发布与诊断",11,"#91A8C7");
                group.Margin=new(13,15,0,6); menu.Children.Add(group);
            }
            var item=Click("",()=>Select(page));
            var row=new StackPanel {Orientation=Orientation.Horizontal};
            row.Children.Add(new TextBlock { Text=pages[i].Icon, FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),FontSize=16,VerticalAlignment=VerticalAlignment.Center,Width=28});
            row.Children.Add(new TextBlock {Text=pages[i].Text,FontSize=14,Width=94});
            item.Content=row; item.Margin=new(0,2,0,2);item.Padding=new(10,10,10,10);
            menu.Children.Add(item);nav.Add(item);
        }
        var side=new Border { Width=178, Background=ColorOf("#13243F"), Child=menu };
        DockPanel.SetDock(side,Dock.Left); root.Children.Add(side);
        heading.FontWeight=FontWeights.SemiBold;
        root.Children.Add(new Border {Padding=new(22,16,22,22),Child=Layout(body,heading,hint)});
        Content=root; Select(0);
    }
    void Select(int page)
    {
        if(!cache.TryGetValue(page,out var panel)) cache[page]=panel=pages[page].Create();
        heading.Text=pages[page].Text; hint.Text=pages[page].Hint;
        for(int i=0;i<pages.Length;i++)
        {
            nav[i].Background=i==page?ColorOf("#2764D5"):Brushes.Transparent;
            nav[i].Foreground=i==page?Brushes.White:ColorOf("#D6E1F0");
        }
        body.Child=panel;
    }
    internal async Task Screenshots(string dir,string workingCopy)
    {
        for(int i=0;i<=pages.Length;i++)
        {
            bool svn=i==pages.Length;
            Select(svn?0:i);
            if (svn)
            {
                var vcs=(VersionPanel)cache[0];
                await vcs.Select(workingCopy);
                vcs.SelectPath("山谷.cgs");
            }
            await Task.Delay(i==0 || svn?650:160);
            await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            UpdateLayout();
            var view=(FrameworkElement)Content;
            var bitmap=new RenderTargetBitmap((int)view.ActualWidth,(int)view.ActualHeight,96,96,PixelFormats.Pbgra32);
            bitmap.Render(view);
            var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream=File.Create(Path.Combine(dir,(svn?"svn":pages[i].Key)+".png")); png.Save(stream);
        }
    }
}
