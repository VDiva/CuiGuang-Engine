using System.Numerics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PropertyPath = SharpGLTF.Schema2.PropertyPath;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    void CheckTimeline(string folder)
    {
        static void Require(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("时间轴交互测试失败 · " + why);
        }
        Replace(Demo(), "时间轴交互");
        ChooseBone(1);
        UpdateLayout();
        Require(FullTimeline && timeline.ActualWidth > 220 && ink.Height == timeline.Height, "展开多轨");
        SelectBetween(0,24);
        CopySelected();
        MoveSelected(2, .5);
        Require(model.Keys.Keys.SequenceEqual([2,14,48]) && frameSelection.SetEquals([2,14]), "缩放两帧");
        History(false);
        Scrub(36);
        PasteSelected();
        Require(endFrame == 60 && model.Keys.ContainsKey(36) && model.Keys.ContainsKey(60), "多帧粘贴");
        History(false);
        Require(model.Keys.Keys.SequenceEqual([0,24,48]) && endFrame == 48, "批量编辑单次撤销");
        Scrub(24);
        curves = true;
        curvePath = PropertyPath.rotation;
        curveAxis = 2;
        RefreshPanel();
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen()) DrawTimeline(context);
        var a = CurveValue(model.SamplePose(24));
        var pt = new Point(TimeX(24), ValueY(a));
        BeginTime(pt, MouseButton.Left, 1);
        MoveTime(new Point(pt.X, pt.Y - 7));
        FinishTime(false);
        Require(Math.Abs(CurveValue(model.SamplePose(24)) - a) > .001, "拖动曲线分量");
        History(false);
        curves = false;
        onion = true;
        Render();
        Require(view.PreviousPose?.Length == 2 && view.FollowingPose?.Length == 2, "前后残影");
        motionTab = 1;
        eventName = "抓取";
        AddEvent();
        BeginTime(new Point(TimeX(24), 31), MouseButton.Left, 1);
        MoveTime(new Point(TimeX(31), 31));
        FinishTime(false);
        Require(CurrentAction.Events is [{ Frame:31, Name:"抓取" }], "事件拖动");
        if (projectRoot != null)
        {
            string asset = Path.Combine(projectRoot, "Assets", $"火花-{Guid.NewGuid():N}.cgfx");
            File.WriteAllText(asset, "{}");
            DropTimelineAsset(asset, TimeX(9));
            Require(CurrentAction.Events.Last().Asset == "Assets/" + Path.GetFileName(asset) &&
                CurrentAction.Events.Last().Frame == 9, "资源拖入时间轴并使用相对路径");
            bool rejected = false;
            try { DropTimelineAsset(Path.Combine(projectRoot,"outside.wav"), TimeX(2)); }
            catch (InvalidOperationException) { rejected = true; }
            Require(rejected && CurrentAction.Events.Count == 2, "拒绝项目目录外事件");
        }
        expressions = new(model);
        model.Vertices[0] += Vector3.UnitX;
        expressions.Store(model,"表情测试",.2f);
        expressions.Show(model,-1);
        CurrentAction.SetExpression("表情测试",0,0);
        CurrentAction.SetExpression("表情测试",24,1);
        CurrentAction.SetExpression("表情测试",48,0);
        selectedExpression = "表情测试";
        RefreshTimeline();
        BeginTime(new Point(TimeX(24),133),MouseButton.Left,1);
        MoveTime(new Point(TimeX(27),148));
        FinishTime(false);
        Require(CurrentAction.Expressions["表情测试"].GetValueOrDefault(27)==.75f, "表情键拖动");
        History(false);
        Scrub(12);
        Require(view.ExpressionVertices != null &&
            Vector3.Distance(view.ExpressionVertices[0],model.Vertices[0] + Vector3.UnitX*.5f)<1e-5f, "表情预览");
        var destination = Path.Combine(folder, "骨骼加表情.glb");
        File.WriteAllBytes(destination, expressions.Export(model));
        var glb = ModelFiles.ReadSource(destination);
        Require(glb.LogicalAnimations[0].Channels.Any(c => c.TargetNodePath == PropertyPath.weights) &&
            glb.LogicalAnimations[0].Channels.Any(c => c.TargetNodePath == PropertyPath.rotation), "骨骼和表情同片段导出");
        motionTab = 2;
        CreateMotion("循环",model.CloseLoop);
        Require(model.ActiveClip == 1 && model.Clips.Count == 2, "生成独立动作");
        motionTab = 3;
        RefreshPanel();
        motionTab = 0;
        Console.WriteLine("PASS timeline UI, curve and event drags, ghost rig and facial channel export");
    }
}
