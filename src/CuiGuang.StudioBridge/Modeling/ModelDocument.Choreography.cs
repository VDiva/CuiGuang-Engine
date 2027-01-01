using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed record MotionCandidate(int Clip, int Frame, float Cost);
internal sealed record ModelEffector(int Bone, Vector3 Target, int Depth = 4, float Weight = 1, bool Aim = false);
internal sealed record ModelPair(int Partner, int TipA, int TipB, int At, int PartnerAt, int Blend,
    Vector3 Offset, float Yaw, bool Contact);

internal sealed partial class ModelDocument
{
    int RootOf(int id)
    {
        CheckJoint(id);
        while (Bones[id].Parent >= 0) id = Bones[id].Parent;
        return id;
    }

    static float Smooth(float t)
    {
        t = Math.Clamp(t, 0, 1);
        return t*t*(3-2*t);
    }

    // Compare the pose and a short motion window, independent of the model's world position.
    // The candidate limit also bounds search time for large libraries of imported sparse clips.
    public MotionCandidate[] MatchMotion(int frame, int focus, int lead, Vector3 desiredVelocity, float steering)
    {
        if (lead < 1 || steering is not (>=0 and <=1) || !(desiredVelocity.LengthSquared() <= 10000))
            throw new InvalidDataException("过渡至少一帧，方向权重范围 0 到 1，目标速度不超过 100。");
        int root = RootOf(focus);
        var source = Clips[ActiveClip];
        var clips = Enumerable.Range(0, Clips.Count).Where(i => i != ActiveClip && Clips[i].Keys.Count > 0).ToArray();
        if (clips.Length == 0) throw new InvalidOperationException("至少需要两个有关键帧的片段。");
        var p = SamplePose(frame);
        var previous = SamplePose(Math.Max(0,frame - Fps * .1f));
        var a = SkinMatrices(p);
        var b = SkinMatrices(previous);
        var size = Math.Max(.0001f, Bones.Max(j => Vector3.DistanceSquared(j.Tail, Bones[root].Head)));
        var pose = new Vector3[Bones.Count];
        var velocity = new Vector3[Bones.Count];
        var weights = new float[Bones.Count];
        for (int i = 0; i < Bones.Count; i++)
        {
            var point = Vector3.Transform(Bones[i].Tail,a[i]);
            pose[i] = point - p.Translations[root];
            velocity[i] = point - Vector3.Transform(Bones[i].Tail,b[i]);
            weights[i] = i == focus ? 3 : 1;
        }
        float total = weights.Sum();
        List<MotionCandidate> matches = [];
        int budget = Math.Clamp(400000 / Bones.Count, 500, 4000);
        foreach (int id in clips)
        {
            var clip = Clips[id];
            int last = clip.EndFrame - Math.Max(1,(int)MathF.Ceiling(lead*(float)clip.Fps/Fps));
            if (last < 0) continue;
            int stride = Math.Max(1, (int)Math.Ceiling((last+1d)*clips.Length / budget));
            MotionCandidate? best = null;
            for (int step = 0; ; step = Math.Min(last, step + stride))
            {
                var q = clip.Sample(step, Bones.Count);
                float window = Math.Min(.1f, (clip.EndFrame-step)/(float)clip.Fps);
                var next = clip.Sample(step + window*clip.Fps, Bones.Count);
                var x = SkinMatrices(q);
                var y = SkinMatrices(next);
                float cost = 0;
                for (int i = 0; i < Bones.Count; i++)
                {
                    var point = Vector3.Transform(Bones[i].Tail, x[i]);
                    var delta = Vector3.Transform(Bones[i].Tail, y[i]) - point;
                    float rotation = Math.Max(0,1-Math.Abs(Quaternion.Dot(p.Rotations[i], q.Rotations[i])));
                    float distance = Vector3.DistanceSquared(point-q.Translations[root],pose[i]);
                    float speed = Vector3.DistanceSquared(delta*(.1f/window),velocity[i]);
                    cost += weights[i] * (rotation + (distance + (frame == 0 ? 0 : speed*2))/size);
                }
                var trajectory = (next.Translations[root] - q.Translations[root]) / window;
                cost = cost / total + steering * Vector3.DistanceSquared(desiredVelocity, trajectory) / size;
                if (float.IsFinite(cost) && (best == null || cost < best.Cost)) best = new(id, step, cost);
                if (step >= last) break;
            }
            if (best != null) matches.Add(best);
        }
        return matches.OrderBy(c => c.Cost).Take(12).ToArray();
    }

    public ModelAction JoinMatch(string name, MotionCandidate entry, int frame, int fade)
    {
        var source = Clips[entry.Clip];
        var next = source.Extract(source.Name, entry.Frame, source.EndFrame, Bones.Count);
        var start = SamplePose(frame);
        var first = next.At(0);
        for (int i = 0; i < Bones.Count; i++)
        {
            if (Bones[i].Parent != -1) continue;
            var offset = start.Translations[i] - first.Translations[i];
            foreach (var key in next.Translations.Values) key[i] += offset;
            var track = next.Track(i, SharpGLTF.Schema2.PropertyPath.translation);
            if (track.Frames is { Length:0 }) track.Frames = [0,next.EndFrame];
        }
        return Combine(name, next, 1, -1, false, frame, fade);
    }

    /// <summary>Distributed CCD with one sweep per goal, bounded root correction and alternating solve order.</summary>
    public void SolveBodyPose(ModelPose pose, IEnumerable<ModelEffector> targets, float rootFreedom)
    {
        var goals = targets.ToArray();
        if (goals.Length is <1 or >12 || rootFreedom is not (>=0 and <=1)) throw new InvalidOperationException("请设置 1 到 12 个目标，根移动权重 0 到 1。");
        var rest = SkinMatrices(pose);
        var anchors = new Vector3[goals.Length];
        var roots = new int[goals.Length];
        for (int k=0;k<goals.Length;k++)
        {
            var goal = goals[k];
            CheckJoint(goal.Bone);
            CheckPosition(goal.Target);
            if (goal.Weight is not (>=0 and <=1) || goal.Depth is <1 or >32) throw new InvalidDataException("IK 权重 0 到 1，链长 1 到 32。");
            int id = goal.Bone;
            anchors[k] = Vector3.Lerp(Vector3.Transform(Bones[id].Tail,rest[id]), goal.Target, goal.Weight);
            roots[k] = RootOf(id);
        }
        if (rootFreedom > 0)
        {
            foreach (int root in roots.Distinct())
            {
                var delta = Vector3.Zero;
                int count = 0;
                for (int k=0; k<goals.Length; ++k)
                {
                    if (goals[k].Aim || goals[k].Weight == 0 || roots[k] != root) continue;
                    int i = goals[k].Bone;
                    delta += anchors[k] - Vector3.Transform(Bones[i].Tail, rest[i]);
                    count++;
                }
                if (count > 0) pose.Translations[root] += delta * (rootFreedom/count);
            }
        }

        // Retain the best solution reached if two conflicting targets oscillate.
        var best = (Quaternion[])pose.Rotations.Clone();
        float error = float.PositiveInfinity;
        for (int pass = 0; pass < 10; pass++)
        {
            for (int n = 0; n < goals.Length; n++)
            {
                int k = (pass & 1) == 0 ? n : goals.Length-1-n;
                var g = goals[k];
                if (g.Weight == 0 || g.Aim) continue;
                SolveIk(pose, g.Bone, anchors[k], g.Depth, 1);
            }
            var skin = SkinMatrices(pose);
            float sum = 0;
            for (int k = 0; k < goals.Length; k++)
            {
                if (goals[k].Aim) continue;
                int i = goals[k].Bone;
                sum += goals[k].Weight * Vector3.DistanceSquared(Vector3.Transform(Bones[i].Tail,skin[i]), anchors[k]);
            }
            if (sum < error)
            {
                error = sum;
                pose.Rotations.CopyTo(best,0);
            }
            if (sum < 1e-8f) break;
        }
        best.CopyTo(pose.Rotations,0);
        foreach (var goal in goals.Where(g => g.Aim && g.Weight > 0))
        {
            int i = goal.Bone;
            var at = pose.Rotations[i];
            SolveIk(pose, i, goal.Target, 1, 1);
            pose.Rotations[i] = Quaternion.Slerp(at, pose.Rotations[i], goal.Weight);
        }
    }

    public ModelAction ConstrainMotion(string name, int first, int last, ModelEffector[] targets, float rootFreedom)
    {
        int end = Clips[ActiveClip].EndFrame;
        if (first < 0 || last < first || last > end || (long)(last-first+1) * Bones.Count * targets.Length > 700000)
            throw new InvalidDataException("目标范围无效或计算量过大，请缩短选区或减少目标。");
        return BakeMotion(name, end, f =>
        {
            var pose = SamplePose(f);
            if (f >= first && f <= last) SolveBodyPose(pose, targets, rootFreedom);
            return pose;
        });
    }

    void MoveRoots(ModelPose pose, Vector3 pivot, Vector3 offset, float yaw)
    {
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw * MathF.PI / 180);
        for (int i = 0; i < Bones.Count; i++)
        {
            var b = Bones[i];
            if (b.Parent >= 0) continue;
            var start = b.Head + pose.Translations[i];
            pose.Translations[i] = Vector3.Transform(start-pivot, q) + pivot + offset - b.Head;
            pose.Rotations[i] = Rotation(Quaternion.Inverse(b.RestRotation) * q * b.RestRotation * pose.Rotations[i]);
        }
    }

    public ModelAction Warp(string name, int bone, int first, int last, Vector3 goal, float yaw)
    {
        CheckPosition(goal);
        int end = Clips[ActiveClip].EndFrame;
        if (first < 0 || last <= first || last > end || yaw is not (>=-360 and <=360))
            throw new InvalidOperationException("请选择有效的起止帧与 ±360° 以内的朝向变化。");
        int root = RootOf(bone);
        var pivot = Bones[root].Head + SamplePose(last).Translations[root];
        return BakeMotion(name, end, f =>
        {
            var pose = SamplePose(f);
            if (f <= first) return pose;
            float t = Smooth((f-first)/(float)(last-first));
            var current = Bones[root].Head + pose.Translations[root];
            MoveRoots(pose, f < last ? current : pivot, (goal-pivot)*t, yaw*t);
            return pose;
        });
    }

    float PartnerTime(ModelPair pair, int f)
    {
        int end = Clips[ActiveClip].EndFrame;
        int last = Clips[pair.Partner].EndFrame;
        if (pair.At <= 0 || pair.At >= end || pair.PartnerAt <= 0 || pair.PartnerAt >= last ||
            pair.Blend is <1 or >10000 || pair.Yaw is not (>= -360 and <=360))
            throw new InvalidOperationException("两人的同步点需在首末帧之间，接触过渡至少一帧，朝向在 ±360° 以内。");
        return f <= pair.At ? (float)f*pair.PartnerAt/pair.At :
            pair.PartnerAt + (float)(f-pair.At)*(last-pair.PartnerAt)/(end-pair.At);
    }

    public (ModelPose A, ModelPose B) PairAt(ModelPair pair, int f)
    {
        CheckJoint(pair.TipA);
        CheckJoint(pair.TipB);
        var a = SamplePose(f);
        var b = Clips[pair.Partner].Sample(PartnerTime(pair, f), Bones.Count);
        MoveRoots(b, default, pair.Offset, pair.Yaw);
        float t = Smooth(1 - Math.Abs(pair.At-f)/(float)pair.Blend);
        if (pair.Contact && t > 0)
        {
            var shared = (Tip(a,pair.TipA) + Tip(b,pair.TipB)) / 2;
            Contact(a,pair.TipA);
            Contact(b,pair.TipB);
            void Contact(ModelPose p, int tip)
            {
                var destination = Vector3.Lerp(Tip(p,tip), shared, t);
                SolveIk(p,tip,destination,3);
                // Share the residual with each actor's root if an arm cannot quite reach the other.
                var left = destination - Tip(p,tip);
                MoveRoots(p,default,left,0);
            }
        }
        return (a,b);
    }

    public (ModelAction A, ModelAction B) BakePair(string prefix, ModelPair pair)
    {
        int end = Clips[ActiveClip].EndFrame;
        if ((Clips.Sum(c => (long)c.Keys.Count) + (end + 1L)*2)*Bones.Count > MaxRotations || end >= MaxKeys)
            throw new InvalidOperationException("两个逐帧动作超出工作台容量，请缩短片段。");
        var partner = Clips[pair.Partner];
        var b = new ModelAction { Name = prefix+"_B", EndFrame = end, Fps = Fps };
        var a = BakeMotion(prefix+"_A", end, f =>
        {
            var poses = PairAt(pair, f);
            b.Store(f, poses.B);
            foreach (var shape in partner.Expressions.Keys)
                b.SetExpression(shape, f, partner.Expression(shape, PartnerTime(pair,f)));
            return poses.A;
        });
        foreach (var e in partner.Events)
        {
            float f = e.Frame <= pair.PartnerAt ? (float)e.Frame*pair.At/pair.PartnerAt :
                pair.At + (float)(e.Frame-pair.PartnerAt)*(end-pair.At)/(partner.EndFrame-pair.PartnerAt);
            b.Events.Add(e with { Frame = (int)MathF.Round(f) });
        }
        var mark = new ModelActionEvent(pair.At,"PairSync");
        if (!a.Events.Contains(mark)) a.Events.Add(mark);
        if (!b.Events.Contains(mark)) b.Events.Add(mark);
        b.Events = b.Events.Distinct().ToList();
        return (a,b);
    }
}
