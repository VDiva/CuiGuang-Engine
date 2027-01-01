using System.Numerics;
using System.Windows;
using System.Windows.Media;
using SharpGLTF.Schema2;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelExpressions
{
    public Vector3[]? SampleExpressions(ModelDocument model, ModelAction action, float frame)
    {
        if (action.Expressions.Count == 0 || shapes.Count == 0 || model.Vertices.Count != neutral.Length ||
            !model.Indices.SequenceEqual(indices)) return null;
        Vector3[]? vertices = null;
        foreach (var (name, offsets, _) in shapes)
        {
            if (!action.Expressions.ContainsKey(name)) continue;
            vertices ??= [..neutral];
            float amount = action.Expression(name, frame);
            if (amount == 0) continue;
            for (int i = 0; i < vertices.Length; i++) vertices[i] += amount * offsets[i];
        }
        return vertices;
    }

    void WriteExpressionTracks(ModelDocument doc, ModelRoot glb, Node node)
    {
        int index = 0;
        foreach (var action in doc.Clips.Where(a => a.Keys.Count > 0))
        {
            var clip = glb.LogicalAnimations[index++];
            if (action.Expressions.Count == 0) continue;
            if (action.Expressions.Keys.Except(Names).Any())
                throw new InvalidDataException($"「{action.Name}」含有缺失的形态键，请重新记录对应表情。");
            var frames = action.Expressions.Values.SelectMany(c => c.Keys).Distinct().Order().ToArray();
            if (frames.Length > ModelDocument.MaxKeys)
                throw new InvalidOperationException("表情曲线的独立时间点超过上限，请先缩短动作。");
            var samples = new Dictionary<float, float[]>();
            foreach (int f in frames)
                samples.Add((float)f / action.Fps, shapes.Select(shape => action.Expression(shape.Name, f)).ToArray());
            clip.CreateMorphChannel(node, samples, shapes.Count, true);
        }
    }
}

internal sealed partial class ModelView
{
    public Vector3[]? ExpressionVertices;
    public Matrix4x4[]? PreviousPose, FollowingPose;
    public Vector3? IkGoal;
    void DrawPoseHints(DrawingContext dc)
    {
        if (doc == null) return;
        void Ghost(Matrix4x4[]? pose, string color)
        {
            if (pose == null || pose.Length != doc.Bones.Count) return;
            var pen = new Pen(B(color), 2.5);
            for (int i = 0; i < pose.Length; ++i)
            {
                var b = doc.Bones[i];
                var start = Project(Vector3.Transform(b.Head, pose[i]));
                var end = Project(Vector3.Transform(b.Tail, pose[i]));
                dc.DrawLine(pen, start, end);
                dc.DrawEllipse(null, pen, end, 2.5, 2.5);
            }
        }
        Ghost(PreviousPose, "#AF73C3FB");
        Ghost(FollowingPose, "#AFEE9D68");
        if (IkGoal is Vector3 target)
            dc.DrawEllipse(null, new Pen(B("#FFDB7A"), 2.5), Project(target), 9, 9);
    }
}

internal sealed partial class ModelStudio
{
    Point poseOrigin;
    bool onion, useIk;
    int ghostStep = 3, ikDepth = 2;
    int previousPlaybackFrame = -1;

    void DragPose(ModelDocument basis, Point point)
    {
        if (!useIk)
        {
            RotateBone(new(0, 0, -(float)dragAngle * .75f), basis.Sample(frame));
            return;
        }
        var pose = basis.SamplePose(frame);
        var target = basis.Tip(pose, view.Bone) + view.Delta(point - poseOrigin);
        basis.SolveIk(pose, view.Bone, target, ikDepth);
        view.IkGoal = target;
        model.SetPose(frame, pose);
    }

    void PreparePosePreview()
    {
        view.GoalPoints = [];
        view.PartnerPose = null;
        view.Cue = null;
        view.CueParticles = [];
        view.PreviousPose = view.FollowingPose = null;
        view.ExpressionVertices = null;
        if (drag != Gesture.Pose || !useIk) view.IkGoal = null;
        if (!FullTimeline) return;
        if (onion)
        {
            if (frame > 0) view.PreviousPose = model.SkinMatrices(model.SamplePose(Math.Max(0, frame - ghostStep)));
            if (frame < endFrame) view.FollowingPose = model.SkinMatrices(model.SamplePose(Math.Min(endFrame, frame + ghostStep)));
        }
        view.ExpressionVertices = expressions?.SampleExpressions(model, CurrentAction, frame);
        PrepareCues();
        if (Playing && previousPlaybackFrame >= 0)
        {
            var events = CurrentAction.Events.Where(e => previousPlaybackFrame <= frame
                ? e.Frame > previousPlaybackFrame && e.Frame <= frame
                : e.Frame > previousPlaybackFrame || e.Frame <= frame).ToArray();
            if (events.Length > 0) Tell("事件  ·  " + string.Join("、", events.Select(e => e.Name)));
            PreviewCueAudio(events);
        }
        previousPlaybackFrame = frame;
    }
}
