using System.Numerics;
using SharpGLTF.Schema2;

namespace CuiGuang.Modeling;

internal static partial class FbxWriter
{
    sealed partial class Export
    {
        int bakeBudget = 2_000_000;

        // glTF rotates by quaternion. FBX's default rotation order is XYZ.
        // Choose the equivalent Euler triple closest to the preceding key so
        // crossing +/-180 degrees does not introduce a full revolution.
        static Vector3 Euler(Quaternion rotation, Vector3? previous = null)
        {
            var m = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation));
            float cy = MathF.Sqrt(m.M11*m.M11 + m.M12*m.M12);
            const float deg = 180 / MathF.PI;
            Vector3 v;
            if (cy > 1e-5f)
                v = new Vector3(MathF.Atan2(m.M23,m.M33), MathF.Atan2(-m.M13,cy), MathF.Atan2(m.M12,m.M11)) * deg;
            else
            {
                float z = previous?.Z ?? 0;
                float sign = m.M13 < 0 ? 1 : -1;
                v = new(MathF.Atan2(-m.M32,m.M22) * deg + sign * z, 90 * sign, z);
            }
            if (previous is not { } p) return v;
            Vector3 Near(Vector3 a)
            {
                for (int i = 0; i < 3; i++) a[i] += 360 * MathF.Round((p[i]-a[i])/360);
                return a;
            }
            var first = Near(v);
            var second = Near(new(v.X+180,180-v.Y,v.Z+180));
            return Vector3.DistanceSquared(first,p) <= Vector3.DistanceSquared(second,p) ? first : second;
        }

        void WriteClip(Animation clip)
        {
            string name = clip.Name ?? $"Clip {clip.LogicalIndex + 1}";
            long stack = Id(), layer = Id();
            int fps = FrameRate(clip.Extras, FrameRate(model.Extras,24));
            var anim = objects.Add("AnimationStack",stack,Name(name,"AnimStack"),"");
            var p = anim.Add("Properties70");
            p.Property("LocalStart","KTime",0L,"Time");
            p.Property("LocalStop","KTime",Time(clip.Duration),"Time");
            p.Property("ReferenceStart","KTime",0L,"Time");
            p.Property("ReferenceStop","KTime",Time(clip.Duration),"Time");
            p.Property("cuiguangFps","int",fps,"Integer","U");
            var baseLayer = objects.Add("AnimationLayer",layer,Name("BaseLayer","AnimLayer"),"");
            baseLayer.Add("Properties70").Property("Weight","Number",100d,"","A");
            Link(layer,stack);
            foreach (var channel in clip.Channels)
            {
                var target = channel.TargetNode ?? throw new InvalidDataException("FBX 仅支持节点轨道。");
                var local = target.LocalTransform.GetDecomposed();
                switch (channel.TargetNodePath)
                {
                    case PropertyPath.translation:
                        Track(channel.GetTranslationSampler(),"Translation",local.Translation,(v,_)=>v);
                        break;
                    case PropertyPath.scale:
                        Track(channel.GetScaleSampler(),"Scaling",local.Scale,(v,_)=>v);
                        break;
                    case PropertyPath.rotation:
                        Track(channel.GetRotationSampler(),"Rotation",Euler(local.Rotation),Euler);
                        break;
                    default: throw new InvalidDataException("FBX 仅支持位移、旋转和缩放轨道。");
                }

                void Track<T>(IAnimationSampler<T> sampler, string property, Vector3 rest, Func<T,Vector3?,Vector3> convert)
                {
                    bool constant = sampler.InterpolationMode == AnimationInterpolationMode.STEP;
                    var keys = new SortedDictionary<float,T>();
                    var samples = new Lazy<SharpGLTF.Animations.ICurveSampler<T>>(() => sampler.CreateCurveSampler(true));
                    if (sampler.InterpolationMode == AnimationInterpolationMode.CUBICSPLINE)
                    {
                        foreach (var (time, value) in sampler.GetCubicKeys()) keys.Add(time,value.Item2);
                        SampleRange(0,clip.Duration,Math.Max(fps,120));
                    }
                    else
                    {
                        foreach (var (time,value) in sampler.GetLinearKeys()) keys.Add(time,value);
                        // Euler interpolation differs from spherical interpolation
                        // for multi-axis motion. Sample these segments at frame
                        // boundaries, leaving single-axis keys sparse.
                        if (!constant && property == "Rotation")
                        {
                            Vector3? prev = null;
                            float start = 0;
                            foreach (var (time,value) in keys.ToArray())
                            {
                                var angles = convert(value,prev);
                                if (prev is { } a)
                                {
                                    var delta = Vector3.Abs(angles-a);
                                    int changed = 0;
                                    for (int j = 0; j < 3; j++) if (delta[j] > .001f) changed++;
                                    if (changed > 1) SampleRange(start,time,fps);
                                }
                                start = time;
                                prev = angles;
                            }
                        }
                    }
                    void SampleRange(float start, float end, int rate)
                    {
                        int first = checked((int)Math.Floor((double)start*rate)+1);
                        int last = checked((int)Math.Ceiling((double)end*rate));
                        if (first >= last) return;
                        if ((bakeBudget -= last-first) < 0)
                            throw new InvalidDataException("FBX 动画烘焙超出上限，请缩短时间范围。");
                        var curve = samples.Value;
                        for (int i = first; i < last; i++)
                        {
                            float t = (float)i/rate;
                            if (t > start && t < end) keys[t] = curve.GetPoint(t);
                        }
                    }
                    if (keys.Count == 0) return;
                    var times = new long[keys.Count];
                    var values = new Vector3[keys.Count];
                    int k = 0;
                    foreach (var (time,value) in keys)
                    {
                        times[k] = Time(time);
                        values[k] = convert(value,k == 0 ? null : values[k-1]);
                        k++;
                    }
                    long id = Id();
                    var record = objects.Add("AnimationCurveNode",id,Name(property[..1],"AnimCurveNode"),"");
                    var channels = record.Add("Properties70");
                    Link(id,layer);
                    Link(id,nodes[target],"Lcl " + property);
                    for (int axis = 0; axis < 3; axis++)
                    {
                        string component = "d|" + "XYZ"[axis];
                        channels.Property(component,"Number",(double)rest[axis],"","A");
                        long curve = Id();
                        var data = objects.Add("AnimationCurve",curve,Name("","AnimCurve"),"");
                        data.Add("Default",(double)rest[axis]);
                        data.Add("KeyVer",4008);
                        data.Add("KeyTime",times);
                        data.Add("KeyValueFloat",values.Select(v=>v[axis]).ToArray());
                        data.Add("KeyAttrFlags",new[]{constant ? 2 : 4});
                        data.Add("KeyAttrDataFloat",new float[4]);
                        data.Add("KeyAttrRefCount",new[]{keys.Count});
                        Link(curve,id,component);
                    }
                }
            }
        }
    }
}
