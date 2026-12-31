using System.Numerics;
using CuiGuang;
using CuiGuang.Core;

static class ScrollViewChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception("ScrollView: " + reason);
    }

    public static void Run()
    {
        var scene = new Scene();
        var frame = SceneObjectFactory.Create(scene, "scrollView");
        var scroll = frame.Get<UiControllerComponent>()!;
        var button = SceneObjectFactory.Create(scene, "button", frame);
        var rect = button.Get<RectTransformComponent>()!;
        var hud = button.Get<HudComponent>()!;
        int clicks = 0;
        hud.Clicked += () => clicks++;
        using var game = new PlaySession(scene);
        game.Start();
        var view = UiView.Game(scene,800,600);
        UiQuad Project(GameObject node)
        {
            Check(view.TryProject(node, out var quad), "missing projection");
            return quad;
        }
        void Sample(Vector2 point, bool down = false, float wheel = 0)
        {
            Input.Sample(down ? ["Mouse0"] : [], point, new Vector2(0,wheel), []);
            game.Step(1f/60);
        }
        static bool Near(Vector2 a, Vector2 b) => Vector2.Distance(a,b) < .01f;
        var start = Project(button);
        var center = (start.A + start.C) / 2;
        var position = rect.AnchoredPosition;
        Check(Near(start.A, Project(frame).A), "new child starts inside the viewport");
        Sample(new(10,10),wheel:-1);
        Check(scroll.ScrollOffset == default, "ignore outside wheel");
        Sample(center,wheel:-1);
        Check(scroll.ScrollOffset == new Vector2(0,40) && Near(Project(button).A,start.A-new Vector2(0,40))
            && rect.AnchoredPosition == position, "wheel translates content only");
        Check(!view.InsideScrollViews(button,Project(button).A), "clipped button");
        Sample(center,wheel:-20);
        Check(scroll.ScrollOffset.Y == 200, "stops at bottom");
        Sample(center,wheel:20);
        Check(scroll.ScrollOffset == default, "stops at top");

        Input.PointerMoved(center);
        Check(UiInput.DeferScrollClick(game, button, hud, new(.5f)), "deferred press");
        Sample(center,true);
        Sample(center - new Vector2(0,60),true);
        Sample(center - new Vector2(0,60));
        Check(clicks == 0 && Near(scroll.ScrollOffset,new(0,60)), "drag can leave mask without a click");
        scroll.ScrollOffset = default;
        Input.PointerMoved(center);
        UiInput.DeferScrollClick(game,button,hud,new(.5f));
        Sample(center,true);
        Sample(center+new Vector2(1,1));
        Check(clicks == 1 && scroll.ScrollOffset == default, "small jitter remains a click");
        scroll.Horizontal = true;
        scroll.Vertical = false;
        scroll.ContentSize = new(640,400);
        Sample(center,wheel:-1);
        Check(scroll.ScrollOffset == new Vector2(40,0), "wheel on horizontal-only list");
        var group = frame.Add(new UiControllerComponent { Kind = UiControllerKind.CanvasGroup, BlocksRaycasts=false });
        Sample(center,wheel:-1);
        Check(scroll.ScrollOffset.X == 40, "canvas group blocks input");
        group.BlocksRaycasts = true;
        scroll.Vertical = true;
        scroll.ScrollOffset = default;
        var inner = SceneObjectFactory.Create(scene,"scrollView",frame);
        var innerScroll = inner.Get<UiControllerComponent>()!;
        Sample(center,wheel:-1);
        Check(innerScroll.ScrollOffset.Y == 40 && scroll.ScrollOffset == default, "inner list takes precedence");
        innerScroll.ScrollOffset = new(0,200);
        Sample(center,wheel:-1);
        Check(scroll.ScrollOffset.Y == 40, "inner boundary forwards wheel to parent");
        inner.Enabled = false;
        scroll.ScrollOffset = default;
        frame.Parent!.Get<CanvasComponent>()!.ScaleFactor = 1.5f;
        frame.Rotation = new(0,0,30);
        var projected = Project(frame);
        var origin = (projected.A + projected.C) / 2;
        var end = origin - .25f * (projected.D - projected.A);
        Sample(origin,true);
        Sample(end,true);
        Sample(end);
        Check(Near(scroll.ScrollOffset, new(0,50)), "rotated and scaled local drag distance");
        frame.Rotation = default;
        frame.Parent!.Get<CanvasComponent>()!.ScaleFactor = 1;
        var layout = frame.Add(new UiControllerComponent { Kind = UiControllerKind.VerticalLayoutGroup });
        layout.Update(frame,0);
        Check(rect.SizeDelta == scroll.ContentSize, "layout uses full content extent");
        scroll.Enabled = false;
        layout.Update(frame,0);
        Check(rect.SizeDelta == new Vector2(320,200) && view.InsideScrollViews(button,Vector2.Zero),
            "disabled viewport restores ordinary layout");
        Console.WriteLine("PASS  Scroll view wheel, drag, clicks, nested masks, scale, rotation and layout");
    }
}
