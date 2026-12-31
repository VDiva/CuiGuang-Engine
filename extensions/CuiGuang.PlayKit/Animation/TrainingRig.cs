using System.Numerics;

namespace CuiGuang.PlayKit.Animation;

/// <summary>The preview generates keyframes once, then plays them through the same public sampler as imported data.</summary>
internal sealed class TrainingRig
{
    public static readonly string[] Sides = ["L", "R"];
    public static Skeleton MakeBody(bool tall)
    {
        float leg = tall ? .505f : .45f, trunk = tall ? .29f : .254f, arm = tall ? .325f : .287f;
        var bones = new List<Bone>();
        int Add(string name, int parent, float x, float y, float z = 0)
        {
            bones.Add(new(name, parent, new JointPose(new Vector3(x, y, z))));
            return bones.Count - 1;
        }
        int pelvis = Add("Pelvis", -1, 0, 2 * leg + .03f);
        int spine = Add("Spine", pelvis, 0, trunk * .62f);
        int chest = Add("Chest", spine, 0, trunk);
        int neck = Add("Neck", chest, 0, .134f);
        Add("Head", neck, 0, .14f, .018f);
        foreach (string side in Sides)
        {
            int sign = side == "L" ? -1 : 1;
            int hip = Add(side + "Hip", pelvis, sign * .115f, 0);
            int knee = Add(side + "Knee", hip, 0, -leg);
            int foot = Add(side + "Foot", knee, 0, -leg);
            Add(side + "Toe", foot, 0, -.06f, .157f);
            int shoulder = Add(side + "Shoulder", chest, sign * (tall ? .264f : .23f), .049f);
            int elbow = Add(side + "Elbow", shoulder, 0, -arm);
            Add(side + "Hand", elbow, 0, -arm * .92f);
        }
        return new Skeleton(bones);
    }

    static void Angle(Pose pose, string name, float pitch, float yaw = 0, float roll = 0)
    {
        int i = pose.Rig[name];
        pose.Local[i] = pose.Local[i] with { Rotation = Quaternion.CreateFromYawPitchRoll(yaw, pitch, roll) };
    }
    static MotionClip Bake(Skeleton rig, string name, float seconds, float distance, Action<Pose,float> build,
        params MotionEvent[] events)
    {
        var keys = Enumerable.Range(0, rig.Count).ToDictionary(i => rig[i].Name, i => new MotionKey[33]);
        var pose = new Pose(rig);
        for (int k = 0; k <= 32; k++)
        {
            float phase = k / 32f;
            pose.Reset();
            build(pose, phase);
            for (int i = 0; i < rig.Count; i++) keys[rig[i].Name][k] = new MotionKey(phase, pose.Local[i]);
        }
        return new(name, rig, seconds, new Vector3(0, 0, distance), keys, events);
    }
    static MotionClip Gait(Skeleton rig, float speed)
    {
        bool run = speed > 2;
        float seconds = speed == 0 ? 2.1f : run ? .66f : .98f;
        float stride = speed * seconds;
        return Bake(rig, speed == 0 ? "待机" : run ? "奔跑" : "行走", seconds, stride, (p, phase) =>
        {
            float wave = MathF.Cos(phase * MathF.Tau);
            float rise = speed == 0 ? wave * .009f : (1 - MathF.Cos(phase * MathF.Tau * 2)) * (run ? .039f : .023f);
            p.Local[0] = new(new Vector3(0, (speed == 0 ? .961f : run ? .883f : .9f) + rise, 0));
            Angle(p, "Spine", (run ? .26f : .055f) + .018f * wave, wave * speed * .036f);
            Angle(p, "Neck", run ? -.205f : -.035f, wave * speed * -.028f);
            foreach (string side in Sides)
            {
                int sign = side == "L" ? -1 : 1;
                float t = (phase + (sign > 0 ? .5f : 0)) % 1;
                float plant = run ? .32f : .5f;
                float swing = Math.Clamp((t - plant) / (1 - plant), 0, 1);
                float back = t < plant ? plant * .5f - t : -.5f * plant * MathF.Cos(swing * MathF.PI);
                float lift = speed == 0 ? 0 : MathF.Sin(swing * MathF.PI) * (run ? .31f : .128f);
                Angle(p, side + "Shoulder", wave * -sign * (run ? .865f : speed == 0 ? .037f : .44f) + .07f, 0, sign * .16f);
                Angle(p, side + "Elbow", run ? -1.2f : -.32f);
                p.Update();
                p.SolveTwoBone(side + "Foot", new Vector3(sign * .115f, .105f + lift, stride * back),
                    new Vector3(sign * .115f, .35f, 2), Quaternion.Identity);
            }
        }, speed > 0 ? [new MotionEvent(0, "左脚落地"), new MotionEvent(.5f, "右脚落地")] : []);
    }

    readonly Skeleton source = MakeBody(false), tall = MakeBody(true);
    readonly Pose basePose, layer;
    readonly MotionTree locomotion;
    readonly MotionClip slash;
    readonly int[] upper;
    readonly Pose small, large;
    double action = 1;
    public Pose Body { get; private set; }
    public bool Tall, FootIK = true, ExtractMotion = true;
    public float Speed = 1.52f, StepHeight = .137f, Weight = .94f;
    public Vector3 Travel { get; private set; }
    public float CycleSeconds => locomotion.Period;
    public string State => Fallen != null ? "布娃娃" : action < 1 ? "挥刃" : locomotion.Dominant;
    public Ragdoll? Fallen { get; private set; }
    public int EventCount { get; private set; }
    public string LastEvent { get; private set; } = "等待触发";
    public readonly AttachmentSet Gear = new([
        new Socket("Grip", "RHand", new JointPose(Vector3.Zero)),
        new Socket("Armor", "Chest", new JointPose(Vector3.Zero))
    ]);
    public TrainingRig()
    {
        Body = small = new Pose(source);
        large = new Pose(tall);
        basePose = new Pose(source);
        layer = new Pose(source);
        locomotion = new((0, Gait(source, 0)), (1.52f, Gait(source, 1.52f)), (3.6f, Gait(source, 3.6f)));
        upper = source.Branch("Spine");
        slash = Bake(source, "挥刃", .78f, 0, (p, t) =>
        {
            float stroke = Math.Clamp((t - .32f) * 3.5f, 0, 1);
            stroke = stroke * stroke * (3 - 2 * stroke);
            Angle(p, "Spine", .04f + stroke * .18f, .69f - 1.24f * stroke);
            Angle(p, "Neck", -.1f, -.52f + .88f * stroke);
            Angle(p, "RShoulder", -1.87f + stroke * 1.31f, -.15f, .38f - stroke * .52f);
            Angle(p, "RElbow", -.95f + .78f * stroke);
            Angle(p, "RHand", 1.04f - stroke * .56f);
            Angle(p, "LShoulder", .31f, 0, -.44f);
            Angle(p, "LElbow", -.62f);
        }, new MotionEvent(.34f, "挥刃开始"), new MotionEvent(.51f, "命中窗口"), new MotionEvent(.7f, "收刃"));
        Dress(true);
        Arm(true);
        Advance(0);
    }
    public void Dress(bool armored) => Gear.Equip(new("Chest", armored ? "翡翠甲" : "赤铜衣", "Armor", new JointPose(Vector3.Zero)));
    public void Arm(bool armed)
    {
        if (armed) Gear.Equip(new("Hand", "霜刃", "Grip", new JointPose(Vector3.Zero)));
        else Gear.Remove("Hand");
    }
    public void Attack() { Fallen = null; action = 0; }
    void Mark(string value) { LastEvent = value; EventCount++; }
    public void Rise() { Fallen = null; action = 1; Advance(0); }
    public void Fall()
    {
        Fallen = new Ragdoll(Body, ["Pelvis", "Spine", "Chest", "Neck", "LHip", "RHip", "LShoulder", "RShoulder"]);
        Fallen.SetRadius("Head", .133f);
        Fallen.SetRadius("Pelvis", .11f);
        Fallen.SetRadius("Chest", .14f);
        foreach (var side in Sides)
        {
            Fallen.SetRadius(side + "Foot", .09f);
            Fallen.LimitFold(side + "Hip", side + "Foot", .29f);
            Fallen.LimitFold(side + "Shoulder", side + "Hand", .187f);
        }
        Fallen.Kick("Chest", new Vector3(.13f, .8f, -5.15f));
        Fallen.Kick("Head", new Vector3(.16f, .45f, -2.75f));
        Mark("受击倒地");
    }
    public Vector3 Point(string name)
    {
        int index = Body.Rig[name];
        return Fallen != null ? Fallen.Positions[index] : Body.World[index].Position;
    }
    public void Advance(float dt)
    {
        if (Fallen != null) { Fallen.Advance(dt, (x, _) => x < 0 ? StepHeight : 0); return; }
        Body = Tall ? large : small;
        var delta = locomotion.Advance(basePose, Speed, dt, Mark);
        if (ExtractMotion) Travel += delta * (Tall ? 1.12f : 1);
        if (action < 1)
        {
            double previous = action;
            action = Math.Min(1, action + dt / slash.Seconds);
            slash.Sample(layer, action, false);
            if (Weight > 0) slash.Notify(previous, action, Mark);
            basePose.Layer(layer, upper, Weight * Math.Clamp((float)Math.Min(action, 1 - action) * 5, 0, 1));
        }
        Body.Retarget(basePose, Tall ? 1.12f : 1);
        if (FootIK)
        {
            foreach (string side in Sides)
            {
                Vector3 goal = basePose.World[source[side + "Foot"]].Position;
                if (Tall) goal.Z *= 1.12f;
                goal.Y = Math.Max(goal.Y, .105f) + (side == "L" ? StepHeight : 0);
                Body.SolveTwoBone(side + "Foot", goal, new Vector3(goal.X, .4f, 1.8f), Quaternion.Identity);
            }
        }
    }
}
