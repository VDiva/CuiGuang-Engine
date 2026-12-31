using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.Editor;

static class SettingsChecks
{
    public static void Run(string root, string output)
    {
        Directory.CreateDirectory(output);
        var file = Path.Combine(root,"Library","test-prefs.json");
        var prefs = new EditorPreferences { AutoBackup=false, RotateStep=30, InvertY=true };
        prefs.Save(file);
        Require(EditorPreferences.Load(out _,file) == prefs, "personal settings round trip");
        File.WriteAllText(file,"{ bad");
        Require(EditorPreferences.Load(out var warning,file) == new EditorPreferences() && warning != null,
            "invalid preferences fall back without overwriting");
        ExceptionDispatchInfo? failure = null;
        // Exercise the same dispatcher and resource lifetime as a bridge without a WPF Application.
        foreach (var page in new[] { SettingsPage.Project, SettingsPage.Preferences, SettingsPage.Build, SettingsPage.Run })
        {
            var thread = new Thread(() =>
            {
                try
                {
                    string? scene = null;
                    var window = new StudioSettingsWindow(root,"Main",null,page,(folder,choice) =>
                    {
                        scene=choice;
                        return Task.FromResult(folder);
                    },includeScripts:false)
                    {
                        ShowActivated=false, ShowInTaskbar=false, WindowStartupLocation=WindowStartupLocation.Manual,
                        Left=SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth-1, Top=0
                    };
                    T Find<T>(string name) where T : FrameworkElement => Walk(window).OfType<T>()
                        .Single(el => AutomationProperties.GetName(el)==name);
                    void Click(string text) => Walk(window).OfType<Button>().Single(b => Equals(b.Content,text))
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    window.ContentRendered += (_,_) =>
                    {
                        try
                        {
                            window.UpdateLayout();
                            using (var stream = File.Create(Path.Combine(output,page+".png")))
                            {
                                var bitmap = new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32);
                                bitmap.Render(window);
                                var encoder = new PngBitmapEncoder();
                                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                                encoder.Save(stream);
                            }
                            if (page == SettingsPage.Project)
                            {
                                Find<TextBox>("产品名称").Text="山海";
                                Find<ComboBox>("默认启动场景").SelectedIndex=1;
                                Find<TextBox>("搜索设置").Text="窗口宽度";
                                var width=Find<TextBox>("窗口宽度");
                                Require(width.IsVisible && !Find<TextBox>("产品名称").IsVisible,"settings search across categories");
                                width.Text="1";
                                Click("保存");
                                Require(window.IsVisible && ProjectSettings.Load(root)==new ProjectSettings(),"reject invalid width");
                                width.Text="1234";
                                Click("保存");
                                Require(ProjectSettings.Load(root) is { Width:1234, ProductName:"山海", StartScene:"Assets/Scenes/Main.cgs" },
                                    "save project settings and selected startup scene");
                            }
                            else if (page == SettingsPage.Preferences)
                            {
                                Click("恢复默认值");
                                Require(Find<TextBox>("备份间隔（秒）").Text=="90","reset preference draft");
                                Click("取消");
                            }
                            else
                            {
                                var choices=Find<ListBox>("启动场景");
                                Require(choices.SelectedIndex==1,"build preselects project default");
                                if (page==SettingsPage.Run) choices.SelectedIndex=0;
                                var folder=Find<TextBox>("输出目录");
                                folder.Text=Path.Combine(root,"Assets","Bad");
                                Click("构建");
                                Require(scene==null,"reject output under Assets");
                                folder.Text=Path.Combine(root,"Build");
                                Walk(window).OfType<CheckBox>().Single().IsChecked=false;
                                Click("构建");
                                Require(scene==(page==SettingsPage.Run ? "" : "Assets/Scenes/Main.cgs") && window.ResultMessage.Length>0,
                                    "build callback receives selected scene");
                            }
                        }
                        catch (Exception e) { failure=ExceptionDispatchInfo.Capture(e); }
                        finally { if (window.IsVisible) window.Close(); }
                    };
                    window.ShowDialog();
                }
                catch (Exception e) { failure=ExceptionDispatchInfo.Capture(e); }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            failure?.Throw();
        }
    }

    static void Require(bool ok,string test)
    {
        if (!ok) throw new InvalidOperationException(test);
        Console.WriteLine("PASS "+test);
    }

    static IEnumerable<DependencyObject> Walk(DependencyObject parent)
    {
        yield return parent;
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var child in Walk(VisualTreeHelper.GetChild(parent,i))) yield return child;
    }
}
