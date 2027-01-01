using System.Numerics;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    void ReduceAnimation()
    {
        var clip=CurrentAction;
        var remove=RedundantFrames(clip);
        if(remove.Length==0)throw new InvalidOperationException("当前片段没有可安全精简的线性关键帧。");
        Edit(()=>{foreach(int f in remove)model.RemoveKey(f);},$"已精简 {remove.Length} 帧，保留首尾和非线性曲线。");
    }
    // Limit segments to 128 keys so even a noisy recording has bounded work.
    // Test all original samples in a proposed span instead of accumulating drift
    // by discarding frames one at a time. Sparse and step/cubic keys are anchors.
    internal static int[] RedundantFrames(ModelAction clip)
    {
        var times=clip.Frames;
        if(times.Length<3)return [];
        var keep=new HashSet<int>{times[0],times[^1]};
        foreach(var track in clip.Tracks.Values)
        {
            if(track.Mode!=AnimationInterpolationMode.LINEAR && track.Frames==null)return [];
            if(track.Frames!=null && (track.Mode!=AnimationInterpolationMode.LINEAR || track.Frames.Length!=times.Length))
                keep.UnionWith(track.Frames);
        }
        int start=0;
        while(start<times.Length-1)
        {
            int end=Math.Min(start+128,times.Length-1);
            for(int k=start+1;k<end;k++)if(keep.Contains(times[k])){end=k;break;}
            Simplify(start,end);keep.Add(times[end]);start=end;
        }
        return times.Where(f=>!keep.Contains(f)).ToArray();
        void Simplify(int a,int b)
        {
            if(b<=a+1)return;
            var first=clip.At(times[a]);var last=clip.At(times[b]);
            float worst=1;int pivot=-1;
            for(int i=a+1;i<b;i++)
            {
                float t=(times[i]-times[a])/(float)(times[b]-times[a]);
                var actual=clip.At(times[i]);
                for(int j=0;j<actual.Rotations.Length;j++)
                {
                    // 0.2 degrees, 0.0001 model units or scale units.
                    var q=Quaternion.Slerp(first.Rotations[j],last.Rotations[j],t);
                    float error=(1-Math.Abs(Quaternion.Dot(q,actual.Rotations[j])))/1.52e-6f;
                    error=Math.Max(error,Vector3.DistanceSquared(actual.Translations[j],Vector3.Lerp(first.Translations[j],last.Translations[j],t))*1e8f);
                    error=Math.Max(error,Vector3.DistanceSquared(actual.Scales[j],Vector3.Lerp(first.Scales[j],last.Scales[j],t))*1e8f);
                    if(error>worst){pivot=i;worst=error;}
                }
            }
            if(pivot==-1)return;
            keep.Add(times[pivot]);Simplify(a,pivot);Simplify(pivot,b);
        }
    }
}
