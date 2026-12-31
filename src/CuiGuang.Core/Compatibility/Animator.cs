using System.Text.Json.Serialization;
using C=CuiGuang.Core;

namespace CuiGuang.Core
{
    public enum AnimationCondition { If, IfNot, Greater, Less, Equals, NotEqual, Trigger }
    public sealed record ClipTransition(int From,int To,string Parameter,AnimationCondition Condition,float Threshold=0,float Fade=.16f);
    public sealed record ClipMarker(int Clip,float Time,string Function);

    public sealed partial class AnimatorComponent
    {
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        public ClipTransition[]? Transitions {get;set;}
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        public ClipMarker[]? Markers {get;set;}
        Dictionary<int,float>? parameters;
        HashSet<int>? triggers;
        float? seek;
        internal float Length=>duration;
        internal float Normalized=>duration>0 ? time/duration : 0;
        internal bool Blending=>prior>=0 && fade<FadeSeconds;
        internal string ClipName(int index)=>root!=null && (uint)index<root.LogicalAnimations.Count ?
            root.LogicalAnimations[index].Name??"Clip" : "";
        internal void Set(int id,float value){if(float.IsFinite(value)) (parameters??=[])[id]=value;}
        internal float Get(int id)=>parameters?.GetValueOrDefault(id)??0;
        internal void Trigger(int id,bool set){if(set)(triggers??=[]).Add(id);else triggers?.Remove(id);}
        void ResetController(){parameters?.Clear();triggers?.Clear();seek=null;duration=0;}
        internal int FindClip(int hash)
        {
            for(int i=0;root!=null && i<root.LogicalAnimations.Count;i++)
                if(UnityEngine.Animator.StringToHash(ClipName(i))==hash) return i;
            return -1;
        }
        internal void Seek(int clip,float offset,float seconds)
        {
            if(clip<0||root==null||clip>=root.LogicalAnimations.Count)return;
            Clip=clip;
            FadeSeconds=Math.Max(0,seconds);
            if(float.IsFinite(offset))seek=Math.Clamp(offset,0,1);
        }
        int Evaluate(int fallback)
        {
            if(Transitions==null || root==null)return fallback;
            foreach(var t in Transitions)
            {
                if(t==null || t.From>=0 && t.From!=State || t.To==State || (uint)t.To>=root.LogicalAnimations.Count ||
                    string.IsNullOrEmpty(t.Parameter))continue;
                int id=UnityEngine.Animator.StringToHash(t.Parameter);
                float v=Get(id);
                if(t.Condition switch {
                    AnimationCondition.If=>v!=0, AnimationCondition.IfNot=>v==0,
                    AnimationCondition.Greater=>v>t.Threshold,AnimationCondition.Less=>v<t.Threshold,
                    AnimationCondition.Equals=>v==t.Threshold,AnimationCondition.NotEqual=>v!=t.Threshold,
                    AnimationCondition.Trigger=>triggers?.Remove(id)==true,_=>false})
                {
                    Seek(t.To,0,t.Fade);
                    return t.To;
                }
            }
            return fallback;
        }
        void QueueMarkers(GameObject owner,float from,float to)
        {
            if(Markers==null || from==to || PlaySession.Current is not {} session)return;
            foreach(var marker in Markers)
            {
                if(marker==null||marker.Clip!=State||marker.Time<0||marker.Time>duration||string.IsNullOrWhiteSpace(marker.Function)) continue;
                float at=marker.Time;
                if(Loop && to>from && at<=from) at+=duration;
                if(Loop && to<from && at>=from) at-=duration;
                if(to>from ? at>from && at<=to : at<from && at>=to)
                    session.AnimationEvents.Enqueue((owner,marker.Function));
            }
        }
    }
}

namespace UnityEngine
{
    public readonly struct AnimatorStateInfo
    {
        internal AnimatorStateInfo(C.AnimatorComponent state)
        {
            shortNameHash=Animator.StringToHash(state.ClipName(state.State));
            normalizedTime=state.Normalized;length=state.Length;loop=state.Loop;speed=state.Speed;
        }
        public int shortNameHash {get;}
        public float normalizedTime {get;}
        public float length {get;}
        public float speed {get;}
        public bool loop {get;}
        public bool IsName(string name)=>shortNameHash==Animator.StringToHash(name.Split('.').Last());
    }

    [DisallowMultipleComponent]
    public sealed class Animator:Behaviour
    {
        C.AnimatorComponent Data=>(C.AnimatorComponent)Backing!;
        public float speed {get=>Data.Speed;set=>Data.Speed=value;}
        public static int StringToHash(string name)=>StringComparer.Ordinal.GetHashCode(name);
        public void SetFloat(string name,float value)=>SetFloat(StringToHash(name),value);
        public void SetFloat(int id,float value)=>Data.Set(id,value);
        public float GetFloat(string name)=>GetFloat(StringToHash(name));
        public float GetFloat(int id)=>Data.Get(id);
        public void SetInteger(string name,int value)=>SetInteger(StringToHash(name),value);
        public void SetInteger(int id,int value)=>Data.Set(id,value);
        public int GetInteger(string name)=>GetInteger(StringToHash(name));
        public int GetInteger(int id)=>(int)Data.Get(id);
        public void SetBool(string name,bool value)=>SetBool(StringToHash(name),value);
        public void SetBool(int id,bool value)=>Data.Set(id,value?1:0);
        public bool GetBool(string name)=>GetBool(StringToHash(name));
        public bool GetBool(int id)=>Data.Get(id)!=0;
        public void SetTrigger(string name)=>SetTrigger(StringToHash(name));
        public void SetTrigger(int id)=>Data.Trigger(id,true);
        public void ResetTrigger(string name)=>ResetTrigger(StringToHash(name));
        public void ResetTrigger(int id)=>Data.Trigger(id,false);
        public bool HasState(int layerIndex,int stateID)=>layerIndex==0 && Data.FindClip(stateID)>=0;
        public AnimatorStateInfo GetCurrentAnimatorStateInfo(int layerIndex)=>layerIndex==0?new(Data):default;
        public bool IsInTransition(int layerIndex)=>layerIndex==0 && Data.Blending;
        public void Play(string stateName,int layer=-1,float normalizedTime=float.NegativeInfinity)=>
            Play(StringToHash(stateName.Split('.').Last()),layer,normalizedTime);
        public void Play(int stateNameHash,int layer=-1,float normalizedTime=float.NegativeInfinity)
        {
            if(layer is -1 or 0)Data.Seek(Data.FindClip(stateNameHash),normalizedTime,0);
        }
        public void CrossFade(string stateName,float normalizedTransitionDuration,int layer=-1,float normalizedTimeOffset=float.NegativeInfinity)=>
            CrossFadeInFixedTime(stateName,normalizedTransitionDuration*Data.Length,layer,normalizedTimeOffset*Data.Length);
        public void CrossFadeInFixedTime(string stateName,float fixedTransitionDuration,int layer=-1,float fixedTimeOffset=0)
        {
            if(layer is -1 or 0)Data.Seek(Data.FindClip(StringToHash(stateName.Split('.').Last())),
                fixedTimeOffset/Math.Max(.001f,Data.Length),fixedTransitionDuration);
        }
    }
}
