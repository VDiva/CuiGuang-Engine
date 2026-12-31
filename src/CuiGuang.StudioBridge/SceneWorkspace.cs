using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.Editor;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    internal void ApplyWorkspace(Action change)
    {
        var previous = Capture(true);
        try { change(); }
        catch { Restore(previous); throw; }
        Commit(previous);
    }

    internal EditorPage Workspace(string mode, int[] ids, FlyCamera view, bool software)
    {
        if(mode=="regions") return RegionPage(view);
        if(mode=="changes") return ChangesPage();
        if (ids.Any(i => (uint)i >= Scene.Objects.Count)) throw new InvalidOperationException("对象列表已变更，请重新选择。");
        int index = ids.FirstOrDefault(Selected);
        var item = Scene.Objects[index];
        if (mode == "prefab") return PrefabPage(index);
        if (mode == "matrix") return PropertyMatrix.Open(Scene, ids, change=> {
            ApplyWorkspace(change);
            affected = ids;
        });
        if (mode == "sequence") return new TimelinePanel(Scene, item, view, software).Page(ApplyWorkspace);
        if (mode is not ("terrain" or "foliage" or "blocks" or "spline")) throw new ArgumentException("未知编辑模式。");
        GameObject? root = item;
        while (root != null && !root.Components.OfType<WorldKitComponent>().Any()) root = root.Parent;
        var plan = root?.Components.OfType<WorldKitComponent>().First().Plan ?? new WorldPlan();
        var weather = root == null ? null : Scene.ChildrenOf(root).SelectMany(o => o.Components.OfType<ClimateComponent>()).FirstOrDefault();
        return new WorldDesigner(root?.Name ?? "新建草图", new(plan,weather), null, mode).Document(draft =>
        {
            var bake = WorldBuilder.Prepare(Scene,draft.Plan,draft.Sky,root);
            ApplyWorkspace(() => Selected = Scene.Objects.IndexOf(bake()));
            view.Orthographic = false;
            view.Look(0,-.58f);
            view.Position = Object.WorldPosition - view.Forward*42;
        });
    }
}

internal static partial class SettingsHost
{
    internal static bool OpenWorkspace(nint viewport, JsonElement data, StudioDocument doc, FlyCamera camera, bool software)
    {
        var owner = GetParent(viewport);
        if (owner == 0 || owner != (nint)data.GetProperty("owner").GetInt64()) throw new InvalidOperationException("编辑器窗口已关闭。");
        var mode = data.GetProperty("mode").GetString()!;
        var ids = data.GetProperty("ids").Deserialize<int[]>() ?? [];
        bool applied = false;
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var page = doc.Workspace(mode, ids, camera, software);
                var window = new Window
                {
                    Title = "淬光引擎   /   " + (mode switch { "prefab" => "预制体同步与覆写", "regions"=>"分区地图与图层","changes"=>"场景差异与合并","matrix" => "属性矩阵", "sequence" => "多轨时间轴与运镜", _ => "世界搭建" }),
                    FontFamily = new FontFamily("Microsoft YaHei UI"), Background = B(Dark), Foreground = B(Fg),
                    Width = Math.Min(1360, SystemParameters.WorkArea.Width * .95), Height = Math.Min(890, SystemParameters.WorkArea.Height * .94),
                    MinWidth = 820, MinHeight = 480, WindowStartupLocation = WindowStartupLocation.CenterOwner
                };
                window.Resources.MergedDictionaries.Add(new ResourceDictionary {
                    Source = new Uri("/CuiGuang.StudioBridge;component/Styles.xaml", UriKind.Relative)
                });
                var info = Text("应用后可在主编辑器撤销整次修改", Muted);
                void Apply()
                {
                    try
                    {
                        Keyboard.ClearFocus();
                        page.Save("");
                        applied = true;
                        window.DialogResult = true;
                    }
                    catch (Exception e) { info.Text = e.GetBaseException().Message; info.Foreground = B("#FFA584"); info.ToolTip = info.Text; }
                }
                var accept = Btn("应用到场景","Ctrl+S",Apply);
                accept.Background = B(FocusBlue);
                var bar = Box(Docked(Row(Tool("undo","撤销",()=>page.Undo?.Invoke()),Tool("redo","重做",()=>page.Redo?.Invoke())),
                    Row(Btn("取消","关闭草稿",window.Close), accept), info.Margin(14)).Margin(10),Bg,42);
                window.Content = Below(bar, page.Content);
                window.PreviewKeyDown += (_,e) =>
                {
                    if (Keyboard.Modifiers != ModifierKeys.Control) return;
                    if (e.Key == Key.S) Apply();
                    else if (e.OriginalSource is TextBox) return;
                    else if (e.Key == Key.Z) page.Undo?.Invoke();
                    else if (e.Key == Key.Y) page.Redo?.Invoke();
                    else return;
                    e.Handled = true;
                };
                window.Closing += (_,e) =>
                {
                    if (!applied && page.Dirty()) e.Cancel = MessageBox.Show(window,"放弃未应用的修改？","淬光引擎",
                        MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes;
                };
                new WindowInteropHelper(window).Owner = owner;
                EnableWindow(owner,false);
                window.ShowDialog();
            }
            catch (Exception e) { error = ExceptionDispatchInfo.Capture(e); }
            finally
            {
                if (GetParent(viewport) == owner) { EnableWindow(owner,true); SetForegroundWindow(owner); }
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        }) { IsBackground = true, Name = "Scene workspace" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
        return applied;
    }
}
