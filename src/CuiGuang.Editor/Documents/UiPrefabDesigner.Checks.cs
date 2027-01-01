using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Editor;

internal sealed partial class UiPrefabDesigner
{
    // Called from --check --asset-host on a generated throwaway project.
    internal void Exercise()
    {
        if (!content.IsLoaded || surface.ActualWidth <= 0) throw new InvalidOperationException("画布预览未加载。");
        var viewNode = Root.Children.Single(o => o.Name == "View");
        Select(viewNode);
        Add("toggle");
        Edit(() => Current.Name = "DemoToggle");
        var toggle = Current.Get<HudComponent>()!.Widget!;
        var title = viewNode.Children.Single(n => n.Name == "Title");
        Edit(() => toggle.Calls = [new UiCall(ScriptLibrary.Reference(title),"SetActive",0,"")]);
        Select(Current);
        var grip = Editable().Single();
        Edit(() => Resize(grip,3,new Vector2(20,0)));
        if (grip.Rect.SizeDelta.X != 180 || Math.Abs(grip.Rect.AnchoredPosition.X-10) > .01f)
            throw new InvalidOperationException("拖动右侧手柄未保留左边界。");
        Duplicate();
        var n = Tree.Objects.Count;
        Step(false);
        if (Tree.Objects.Count != n-1) throw new InvalidOperationException("复制控件无法撤销。");
        Step(true);
        if (Tree.Objects.Count != n) throw new InvalidOperationException("无法重做复制。");
        Remove();
        Select(Tree.Objects.Single(o => o.Name == "DemoToggle"));
        Align(1);
        if (Math.Abs(Current.Get<RectTransformComponent>()!.AnchoredPosition.X) > .01f)
            throw new InvalidOperationException("无法相对父容器居中。");
        section = 2;
        Refresh();
        SetDevice(390,844);
        content.UpdateLayout();
        if (!view.TryProject(Current,out var q) || Math.Abs((q.A.X+q.C.X)*.5f-195) > .1f)
            throw new InvalidOperationException("切换预览画幅未重新布局。");
        SetDevice(1280,720);
        var canvas = Root.Get<CanvasComponent>()!;
        Edit(() => canvas.WindowMotion = new UiWindowMotion { OpenSeconds=.4f, Ease=UiWindowEase.Linear });
        section = 3;
        Refresh();
        var copy = prefab.Clone();
        var anim = new UiTransition(copy.Root);
        anim.Open();
        anim.Tick(.2f);
        if (Math.Abs(copy.Root.Children.Single(o => o.Name == "View").Scale.X - .95f) > .001)
            throw new InvalidOperationException("自定义进场时长或缓动未生效。");
        Select(Tree.Objects.Single(o => o.Name=="Close"));
        section = 1;
        Edit(() => Current.Get<HudComponent>()!.ButtonStyle = new UiButtonStyle { Hover="#3A849C" });
        buttonState = UiVisualState.Hover;
        Refresh();
        content.UpdateLayout();
        Redraw(true);
        if (board.ActualHeight * zoom.ScaleY > viewport.ActualHeight + 1 ||
            viewport.ActualHeight > content.ActualHeight || content.ActualHeight > WindowHeight())
            throw new InvalidOperationException("画布未适应设计器窗口。");
        double WindowHeight() => System.Windows.Window.GetWindow(content)?.ActualHeight ?? double.MaxValue;
    }

    internal static void VerifySaved(PrefabAsset file)
    {
        var root = file.Root;
        var toggle = file.Tree.Objects.Single(n => n.Name == "DemoToggle");
        if (root.UiClass != "PanelCheck" || root.Get<CanvasComponent>()!.WindowMotion?.OpenSeconds != .4f ||
            file.Tree.Objects.Single(n => n.Name=="Close").Get<HudComponent>()?.ButtonStyle?.Hover != "#3A849C" ||
            toggle.Get<HudComponent>()!.Widget!.Calls.Single().Target != "@g:" + file.Tree.Objects.Single(n=>n.Name=="Title").ScriptId ||
            toggle.Get<RectTransformComponent>()!.SizeDelta.X != 180)
            throw new InvalidOperationException("UI 预制体未保留窗口类型、事件、动画、颜色或尺寸。");
    }
}
