using CuiGuang.Core;
using System.Diagnostics;
using System.Numerics;

static class VirtualListChecks
{
    const float Height = 24;
    static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException("Virtual list: " + message);
    }

    static (Scene scene, GameObject panel, UiControllerComponent scroll) Viewport()
    {
        var (scene, scroll, _) = FrameBudgetBench.ListScene(0);
        var panel = scene.Objects[1];
        panel.Components.RemoveAll(c => c is UiControllerComponent && c != scroll);
        return (scene,panel,scroll);
    }

    public static void Run()
    {
        var (scene,panel,scroll) = Viewport();
        var original = scroll.ContentSize;
        var data = Enumerable.Range(0,5000).Select(i => $"Item {i}").ToList();
        using var game = new PlaySession(scene);
        game.Start();
        int clicked = -1;
        var list = new UiVirtualList(game,panel,data,Height,i => clicked=i);
        void Verify(float offset, int width, int height)
        {
            scroll.ScrollOffset = new(0,offset);
            var view = UiView.Game(scene,width,height);
            Check(UiLayout.TryResolve(panel,width,height,out var box), "viewport missing");
            var h = box.Height / box.Scale;
            float y = Math.Clamp(offset,0,Math.Max(0,Height*data.Count-h));
            Check(y == scroll.ScrollOffset.Y && scroll.ContentSize.Y == Height*data.Count, "extent or clamp");
            Check(list.RowCount == Math.Min(data.Count,1+(int)Math.Ceiling(h/Height)), "pool size");
            Check(panel.Children.Count == list.RowCount && scene.Objects.Count == list.RowCount + 2, "orphan row");
            int active = 0;
            for (int slot=0;slot<list.RowCount;slot++)
            {
                int i = list.FirstIndex + slot;
                var row = panel.Children[slot];
                var label = row.Get<HudComponent>()!;
                Check(label.Text == data[i], "stale row");
                Check(UiLayout.TryResolve(row,width,height,out var item) &&
                    Math.Abs(item.Y - box.Y - (i*Height-y)*box.Scale) < .02f &&
                    item.Height == Height*box.Scale, "row position");
                bool visible = i*Height < y+h && (i+1)*Height > y;
                Check(visible == label.Interactable,"hidden button enabled");
                if (!visible) continue;
                active++;
                Check(view.TryProject(row,out var quad) && quad.TryHit((quad.A+quad.C)/2,out _), "hit test");
                Check(game.ClickHud(row,label) && clicked == i, "wrong recycled click");
            }
            Check(active == (int)Math.Ceiling(Math.Min(data.Count*Height,y+h)/Height) - (int)Math.Floor(y/Height),
                "missing visible row");
        }
        Verify(0,800,600);
        int version = scene.StructureVersion;
        var owner = panel.Children[0];
        var button = owner.Get<HudComponent>()!;
        Check(UiInput.DeferScrollClick(game,owner,button,new(.5f)), "deferred click");
        clicked = -1;
        list.ScrollTo(301);
        _ = UiView.Game(scene,800,600);
        Check(list.FirstIndex==301, "jump");
        game.Step(1f/60);
        Check(clicked == -1, "recycled a pending click");
        data[301] = "edited";
        Verify(Height*301+3.5f,800,600);
        Verify(float.MaxValue,800,600);
        Check(owner == panel.Children[0] && version == scene.StructureVersion, "scroll rebuilt rows");
        panel.Get<RectTransformComponent>()!.Pivot = new(.2f,.8f);
        scene.Objects[0].Get<CanvasComponent>()!.ScaleFactor = 1.5f;
        Verify(2417,640,399);
        panel.Enabled = false;
        _ = UiView.Game(scene,640,399);
        Check(list.RowCount==0,"disabled panel");
        panel.Enabled = true;
        data.RemoveRange(2,data.Count-2);
        Verify(122,640,399);
        data.Clear();
        Verify(0,640,399);
        data.Add("back");
        Verify(0,640,399);
        list.Dispose();
        Check(scene.Objects.Count==2 && scroll.ContentSize==original && panel.Children.Count==0,"cleanup");
        var auto = new UiVirtualList(game,panel,data,Height);
        _ = UiView.Game(scene,800,600);
        scene.RemoveObject(panel);
        _ = UiView.Game(scene,800,600);
        Check(scene.Objects.Count==1 && auto.RowCount==0,"viewport removal");
        Console.WriteLine("PASS  Virtual list scrolling, fixed rows, reuse, clicks, resize, content edits and cleanup");
    }

    public static void Measure()
    {
        foreach (int count in new[] { 1000,5000 })
        {
            string[] items = Enumerable.Range(0,count).Select(i => $"Item {i}").ToArray();
            int expected = -1;
            foreach (bool pooled in new[] { false,true })
            {
                var (scene,panel,scroll) = Viewport();
                scroll.ContentSize = new(0,count*Height);
                if (!pooled)
                {
                    for (int i=0; i<count; i++)
                    {
                        var row = new GameObject("row") { Parent=panel };
                        row.Add(new RectTransformComponent { AnchorMin=new(0,1), AnchorMax=Vector2.One, Pivot=new(.5f,1),
                            SizeDelta=new(0,Height), AnchoredPosition=new(0,-i*Height) });
                        row.Add(new HudComponent { Kind=HudKind.Label, Text=items[i] });
                        scene.AddObject(row);
                    }
                }
                using var game = new PlaySession(scene);
                game.Start();
                using var list = pooled ? new UiVirtualList(game,panel,items,Height) : null;
                const int frames = 600;
                var times = new double[frames];
                long bytes=0;
                int visible=0;
                for(int i=-160;i<frames;i++)
                {
                    long before=GC.GetAllocatedBytesForCurrentThread();
                    long start=Stopwatch.GetTimestamp();
                    scroll.ScrollOffset = new(0,Math.Abs(i*57.5f) % (count*Height-600));
                    game.Step(1f/60);
                    var view=UiView.Game(scene,800,600);
                    var projector=new UiView.HudProjector(view);
                    int seen=0;
                    foreach (var owner in scene.Objects)
                        if (owner.Get<HudComponent>() != null &&
                            projector.TryVisible(owner,owner.Get<RectTransformComponent>()!,out var quad) &&
                            quad.Box.Y < 600 && quad.Box.Y + quad.Box.Height > 0) seen++;
                    if (i<0) continue;
                    times[i]=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    bytes+=GC.GetAllocatedBytesForCurrentThread()-before;
                    visible+=seen;
                }
                if (!pooled) expected=visible;
                Check(visible>0 && visible==expected,"projection mismatch");
                Array.Sort(times);
                Console.WriteLine($"List count={count} pool={pooled} rows={panel.Children.Count} p50={times[299]:F4}ms " +
                    $"p95={times[569]:F4}ms p99={times[593]:F4}ms alloc={bytes/frames}B visible={visible}");
            }
        }
    }
}
