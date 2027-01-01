using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.Editor;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckToolWindows()
    {
        static WindowInteropHelper Warm(Window window)
        {
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth + 30;
            var helper = new WindowInteropHelper(window);
            helper.EnsureHandle();
            if (window.IsVisible) throw new InvalidOperationException("预热显示了工具窗口。");
            return helper;
        }
        var settings = new StudioSettingsWindow();
        var handle = Warm(settings);
        var id = handle.Handle;
        foreach (var page in new[] { SettingsPage.Preferences, SettingsPage.Build, SettingsPage.Project })
        {
            bool accept = page == SettingsPage.Preferences;
            settings.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (accept) settings.DialogResult = true;
                else settings.Close();
            });
            var result = settings.Edit(null,"测试场景",null,page,(_,_,_) => throw new NotSupportedException(),
                false,(_,_,_) => throw new NotSupportedException(),[],null);
            if (settings.IsVisible || handle.Handle != id || result.Saved != accept || result.Lighting != null)
                throw new InvalidOperationException("设置窗口未复用或保留了旧的保存状态。");
        }
        settings.Close();
        if (handle.Handle != 0) throw new InvalidOperationException("未释放设置窗口。");

        var workspace = new SettingsHost.WorkspaceWindow();
        handle = Warm(workspace);
        id = handle.Handle;
        foreach (var mode in new[] { "matrix","sequence","matrix" })
        {
            using var draft = new EditorPage(new TextBlock { Text = mode }, () => false, _ => {});
            workspace.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, workspace.Close);
            if (workspace.Edit(mode,draft) || workspace.IsVisible || handle.Handle != id || draft.Content.Parent != null)
                throw new InvalidOperationException("场景工具窗口未复用或未释放上个草稿。");
        }
        workspace.Close();
        if (handle.Handle != 0) throw new InvalidOperationException("未释放场景工具窗口。");
        Console.WriteLine("PASS hidden tool prewarm, settings result reset, workspace draft detachment and shutdown");
    }

    static int CheckWorkspaces(string folder)
    {
        Directory.CreateDirectory(folder);
        Exception? error=null;
        var thread=new Thread(()=>
        {
            try
            {
                CheckToolWindows();
                var doc=new StudioDocument();
                doc.Open("",true);
                var camera=new FlyCamera();
                int Make(string shape,string name)
                {
                    doc.Change("create",JsonSerializer.SerializeToElement(new {shape}),camera);
                    doc.Change("rename",JsonSerializer.SerializeToElement(new {name}),camera);
                    return doc.Selected;
                }
                int first=Make("cube","林间石台"), second=Make("sphere","引路光球"), cut=Make("camera","侧面机位");
                doc.Scene.Objects[first].Position=new(-.9f,0,0);
                doc.Scene.Objects[second].Position=new(1.1f,0,0);
                var side=doc.Scene.Objects[cut];
                side.GetComponent<CameraComponent>()!.IsMain=false;
                side.Position=new(4,1.6f,5);
                side.Rotation=new(-13,39,0);
                var primary=World.FindMainCamera(doc.Scene)!;
                if (primary==side) throw new InvalidDataException("切换镜头必须使用不同的机位。");
                primary.Position=new(0,1.8f,7); primary.Rotation=new(-12,0,0);
                void Draw(FrameworkElement view,string name)
                {
                    view.Resources.MergedDictionaries.Add(new ResourceDictionary {Source=new Uri("/CuiGuang.StudioBridge;component/Styles.xaml",UriKind.Relative)});
                    view.Measure(new Size(1220,660)); view.Arrange(new Rect(0,0,1220,660)); view.UpdateLayout();
                    var frame=new RenderTargetBitmap(1220,660,96,96,PixelFormats.Pbgra32);
                    frame.Render(view);
                    var png=new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(frame));
                    using var stream=File.Create(Path.Combine(folder,name+".png"));
                    png.Save(stream);
                }
                static IEnumerable<DependencyObject> All(DependencyObject parent)
                {
                    yield return parent;
                    for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
                        foreach(var child in All(VisualTreeHelper.GetChild(parent,i))) yield return child;
                }
                using(var page=doc.Workspace("matrix",[first,second],camera,true))
                {
                    Draw(page.Content,"matrix");
                    var grid=All(page.Content).OfType<DataGrid>().Single();
                    var rows=grid.Items.Cast<PropertyMatrix.Draft>().ToArray();
                    if(rows.Length!=2) throw new InvalidDataException("属性矩阵选择错误。");
                    grid.SelectAll();
                    var fields=All(page.Content).OfType<TextBox>().Where(t=>t.Width==88).ToArray();
                    fields.Single().Text="4";
                    var fill=All(page.Content).OfType<Button>().Single(b=>b.Content as string=="填入选中行");
                    fill.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(rows.Any(r=>r[2]!="4")) throw new InvalidDataException("属性矩阵填充错误。");
                    page.Undo!(); if(page.Dirty()) throw new InvalidDataException("矩阵撤销失败。"); page.Redo!();
                    rows[1][4]="NaN";
                    try {page.Save("");throw new Exception("接收了无效数值");}
                    catch(InvalidDataException) {}
                    if(doc.Scene.Objects[first].Layer!=0) throw new InvalidDataException("矩阵部分提交。");
                    rows[1][4]="1.5";
                    page.Save("");
                    if(doc.Scene.Objects[first].Layer!=4 || doc.Scene.Objects[second].Position.Y!=1.5f) throw new InvalidDataException("矩阵应用失败。");
                }
                doc.History(false);
                if(doc.Scene.Objects[first].Layer!=0) throw new InvalidDataException("矩阵跨文档撤销失败。");
                using(var sequence=doc.Workspace("sequence",[first],camera,true))
                {
                    Draw(sequence.Content,"sequence");
                    ((TimelinePanel)sequence.Content).ExerciseSequence(second,cut);
                    Draw(sequence.Content,"multitrack");
                    sequence.Save("");
                    if(doc.Scene.Objects.Count(o=>o.Get<TimelineComponent>()!=null)!=3) throw new InvalidDataException("未写入三个对象。");
                    var clip=World.FindMainCamera(doc.Scene)!.Get<TimelineComponent>()!;
                    if(clip.Track(TrackChannel.PositionX).At(.999f)!=0 || clip.Track(TrackChannel.PositionX).At(1)!=4)
                        throw new InvalidDataException("未写入镜头切换。");
                    sequence.Save(Path.Combine(folder,"多轨演示.cgtimeline"));
                }
                doc.History(false);
                if(doc.Scene.Objects.Any(o=>o.Get<TimelineComponent>()!=null)) throw new InvalidDataException("多轨撤销不完整。");
                foreach(var mode in new[]{"terrain","foliage","spline","blocks"})
                {
                    using var page=doc.Workspace(mode,[first],camera,true);
                    Draw(page.Content,mode);
                    if(mode!="spline") continue;
                    ((WorldDesigner)page.Content).CheckTools();
                    page.Save("");
                    if(doc.Object.Get<WorldKitComponent>()==null) throw new InvalidDataException("世界草图应用失败。");
                    doc.History(false);
                }
                Console.WriteLine("PASS matrix batch/validation/undo, sequence binding/camera cuts/undo and four world modes");
                using(var page=doc.Workspace("regions",[first],camera,true))
                {
                    Draw(page.Content,"regions");
                    var map=All(page.Content).OfType<RegionMap>().Single();
                    var cell=CuiGuang.Runtime.Cell.At(doc.Scene.Objects[first].WorldPosition,32);
                    map.Selection.Add(cell); map.Action("pin"); map.Action("unload");
                    if(!map.Loaded.Contains(cell))throw new InvalidDataException("常驻分区已丢失。");
                    map.Action("unpin"); map.Action("unload"); page.Save("");
                    if(!doc.RegionHides(doc.Scene.Objects[first]) || doc.RegionHides(doc.Scene.Objects[second]))
                        throw new InvalidDataException("分区可见性不匹配。");
                    doc.ClearRegions();
                }
                using(var page=doc.Workspace("changes",[first],camera,true)) page.Save("");
                string path=Path.Combine(folder,"Coop.cgs");
                doc.Save(path,false);
                var original=SceneFile.Load(path);
                var a=original.Clone(); var b=original.Clone();
                a.Objects[first].Position=new(7,0,0);
                b.Objects[first].Position=new(9,0,0);
                b.Objects[second].Name="新光球";
                var baseline=new SceneChanges(original,null);
                var local=new SceneChanges(a,null);
                var remote=new SceneChanges(b,null);
                var delta=remote.Since(baseline,true);
                string bundle=Path.Combine(folder,"changes.cgchanges");
                SceneChanges.Export(bundle,delta);
                var comparisons=local.Compare(SceneChanges.Import(bundle));
                if(comparisons.Count!=2 || comparisons.Count(c=>c.Conflict)!=1)
                    throw new InvalidDataException("属性三方合并冲突数错误。");
                var merged=local.Merge(comparisons);
                if(merged.Objects[second].Name!="新光球"||merged.Objects[first].Position.X!=7)
                    throw new InvalidDataException("三方合并误覆盖。");
                doc.Scene.Objects[first].Position=a.Objects[first].Position;
                using(var page=doc.Workspace("changes",[first],camera,true)) Draw(page.Content,"changes");
                Console.WriteLine("PASS region selection, pins, filtering, stable identities and per-object three-way merge");
                var test = new StudioDocument();
                test.CreateProject(Path.Combine(folder,"TileWorkshop"));
                void Change(string op, object arg) => test.Change(op,JsonSerializer.SerializeToElement(arg),camera);
                Change("create",new {shape="cube"});
                test.Object.Components.Add(new RotateComponent());
                var db = ProjectDatabase.Open(test.ProjectFile);
                Change("createAsset",new {type="prefab",directory=db.Folder("Prefabs"),name="码头"});
                test.Object.Layer=4;
                test.Object.Get<RotateComponent>()!.DegreesPerSecond = 80;
                test.Object.Components.Add(new BobComponent());
                db.Refresh();
                var prefabFile=db.Find(test.Object.PrefabId)!;
                var external=PrefabAsset.Load(prefabFile);
                external.Root.Get<RotateComponent>()!.DegreesPerSecond=44;
                PrefabAsset.Save(external.Tree,external.Root,prefabFile.Path);
                using (var review = test.Workspace("prefab",[test.Selected],camera,true))
                {
                    Draw(review.Content,"prefab");
                    var boxes=All(review.Content).OfType<CheckBox>().ToArray();
                    var conflict = boxes.Single(x=>x.Content.ToString()!.Contains("DegreesPerSecond"));
                    if (!conflict.Content.ToString()!.StartsWith("冲突")) throw new InvalidDataException("未保存的本地改动与外部冲突未识别。");
                    conflict.IsChecked=false;
                    review.Save("");
                }
                if(test.Object.Get<RotateComponent>()?.DegreesPerSecond!=44 || test.Object.Get<BobComponent>()==null ||
                    test.Object.Layer!=4) throw new InvalidDataException("选择性同步预制体失败。");
                test.History(false);
                if(test.Object.Get<RotateComponent>()?.DegreesPerSecond!=80) throw new InvalidDataException("预制体同步撤销失败。");
                Console.WriteLine("PASS prefab review, selective refresh and undo");

                var tiles = test.Object.Add(new TilemapComponent {AtlasColumns=4,AtlasRows=4,SolidLayer=1});
                tiles.Resize(6,4,2);
                tiles.Clear();
                test.Object.Position = new(8,3,0);
                test.Object.Scale = new(2,2,1);
                var view = new FlyCamera {Orthographic=true,OrthoHeight=8,Position=new(14,7,10)};
                view.Look(0,0);
                var stroke=JsonSerializer.SerializeToElement(new {id=test.Selected,layer=1,tile=0,
                    tool="brush",connect=true,samples=new[]{ new[]{.1875f,.875f},new[]{.8125f,.875f} }});
                if(!test.PaintTiles(stroke,view,2) || tiles.GetTile(0,0,1)!=2 || tiles.GetTile(1,0,1)!=10 ||
                    tiles.GetTile(5,0,1)!=8 || tiles.GetTile(0,0)!=-1)
                    throw new InvalidDataException("视口格子映射或自动拼接错误。");
                test.History(false);
                if (test.Object.Get<TilemapComponent>()!.GetTile(5,0,1)!=-1) throw new InvalidDataException("地图撤销错误。");
                test.History(true);
                tiles = test.Object.Get<TilemapComponent>()!;
                TilePainting.Paint(tiles,1,0,"erase",true,[(1,0)]);
                if (tiles.GetTile(0,0,1)!=0 || tiles.GetTile(2,0,1)!=2) throw new InvalidDataException("擦除未更新邻居。");
                TilePainting.Paint(tiles,0,3,"rect",false,[(2,0),(3,3)]);
                TilePainting.Paint(tiles,0,6,"fill",false,[(1,1)]);
                if (tiles.GetTile(0,3)!=6 || tiles.GetTile(3,3)!=3 || tiles.GetTile(4,3)!=-1)
                    throw new InvalidDataException("地图矩形和区域填充失败。");
                Console.WriteLine("PASS viewport Tilemap transformed plane, interpolation, layer, auto-tiling, undo, erase, rectangle and flood");
            }
            catch(Exception ex){error=ex;}
            finally{System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();}
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if(error!=null) {Console.Error.WriteLine(error);return 1;}
        return 0;
    }
}
