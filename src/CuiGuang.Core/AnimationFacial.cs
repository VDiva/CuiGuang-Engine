using System.Numerics;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using SharpGLTF.Animations;
using SharpGLTF.Schema2;

namespace CuiGuang.Core;

public sealed partial class AnimatorComponent
{
    // Animated morph target weights are in local mesh space, before the skin.
    // Curves and deltas are immutable; only actor-local weights may be overridden.
    sealed class ShapeSet
    {
        public readonly string[] Names;
        readonly float[] defaults;
        readonly Vector3[]?[] positions,normals;
        readonly ICurveSampler<float[]>?[] samplers;
        public ShapeSet(Node node,MeshPrimitive prim,ModelRoot model)
        {
            int count=prim.MorphTargetsCount;
            var labels=(node.Mesh.Extras as JsonObject)?["targetNames"] as JsonArray;
            Names=new string[count];
            defaults=new float[count];
            var weights=node.MorphWeights;
            positions=new Vector3[count][];
            normals=new Vector3[count][];
            for(int k=0;k<count;k++)
            {
                Names[k]=labels!=null && k<labels.Count && labels[k] is JsonValue item && item.TryGetValue<string>(out var text)
                    ? text : $"Shape {k+1}";
                if(weights!=null && k<weights.Count)defaults[k]=weights[k];
                var attrs=prim.GetMorphTargetAccessors(k);
                if(attrs.TryGetValue("POSITION",out var p))positions[k]=p.AsVector3Array().ToArray();
                if(attrs.TryGetValue("NORMAL",out var n))normals[k]=n.AsVector3Array().ToArray();
            }
            samplers=model.LogicalAnimations.Select(clip=>clip.FindMorphChannel(node)?.GetMorphSampler().CreateCurveSampler(true)).ToArray();
        }
        public SkinAttributes Sample(AnimatorComponent actor,Binding binding,bool fading,out bool changed)
        {
            var now=actor.MotionLibrary==null?samplers[actor.State]?.GetPoint(actor.time)??defaults:defaults;
            var previous=fading && actor.MotionLibrary==null?samplers[actor.prior]?.GetPoint(actor.previousTime)??defaults:null;
            changed=binding.LastWeights==null;
            var values=binding.LastWeights??=new float[Names.Length];
            bool any=false;
            for(int k=0;k<Names.Length;k++)
            {
                float value=previous==null?now[k]:float.Lerp(previous[k],now[k],actor.fade/actor.FadeSeconds);
                if(actor.shapeOverrides?.TryGetValue(Names[k],out var custom)==true)value=custom;
                if(!float.IsFinite(value))value=0;
                any|=value!=0;changed|=value!=values[k];values[k]=value;
            }
            var source=binding.Attributes;
            if(!any){binding.Morphed=null;return source;}
            if(!changed && binding.Morphed!=null)return binding.Morphed;
            var points=(Vector3[])source.Positions.Clone();
            var axes=source.Normals?.ToArray();
            for(int k=0;k<values.Length;k++)
            {
                var w=values[k];if(w==0)continue;
                if(positions[k] is {} delta)
                    for(int i=0;i<points.Length;i++)points[i]+=delta[i]*w;
                if(axes==null)continue;
                if(normals[k] is {} normal)
                    for(int i=0;i<axes.Length;i++)axes[i]+=normal[i]*w;
                else if(positions[k]!=null)axes=null;
            }
            return binding.Morphed=new SkinAttributes(points,axes,source.Joints,source.Weights,
                binding.Skin?.Bones.Length??0,source.ExtraJoints,source.ExtraWeights){CpuOnly=true};
        }
    }

    Dictionary<string,float>? shapeOverrides;
    [JsonIgnore] public IEnumerable<string> BlendShapeNames=>bindings.Where(b=>b.Shapes!=null)
        .SelectMany(b=>b.Shapes!.Names).Distinct(StringComparer.Ordinal);
    /// <summary>Override one target on this actor. Pass null to resume the source curve.</summary>
    public bool SetBlendShape(string name,float? value)
    {
        if(string.IsNullOrWhiteSpace(name) || (value is {} v && !float.IsFinite(v)) || !BlendShapeNames.Contains(name))return false;
        if(value is {} weight)(shapeOverrides??=new(StringComparer.Ordinal))[name]=Math.Clamp(weight,-1,1);
        else shapeOverrides?.Remove(name);
        cachedState=-1;
        return true;
    }

    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool FullRatePose { get; set; }
    internal float PoseInterval;
    float poseElapsed;
    // State progression, markers, transition checks and action windows always
    // run at simulation frequency. Only the expensive visual sampling is gated.
    bool HoldDistantPose(float dt,bool force)
    {
        if(force || FullRatePose || dt<=0 || PoseInterval<=0 || PreviewOnly || sockets.Count!=0 ||
            cachedState!=State || !Loop && (time<=0 || time>=duration))
        {poseElapsed=0;return false;}
        poseElapsed+=dt;
        if(poseElapsed+1e-6f<PoseInterval)return true;
        poseElapsed%=PoseInterval;
        return false;
    }
}
