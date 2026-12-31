using System.Text.Json.Serialization;

namespace CuiGuang.Core
{
    public enum AnimationCondition { If, IfNot, Greater, Less, Equals, NotEqual, Trigger }
    public readonly record struct AnimationRule(string Parameter, AnimationCondition Condition, float Threshold = 0)
    {
        public bool Matches(float value, bool triggered) => Condition switch
        {
            AnimationCondition.If => value != 0, AnimationCondition.IfNot => value == 0,
            AnimationCondition.Greater => value > Threshold, AnimationCondition.Less => value < Threshold,
            AnimationCondition.Equals => value == Threshold, AnimationCondition.NotEqual => value != Threshold,
            AnimationCondition.Trigger => triggered, _ => false
        };
    }

    public sealed record ClipTransition(int From,int To,string Parameter,AnimationCondition Condition,float Threshold=0,float Fade=.16f)
    {
        // The first rule retains the original file format and six-argument constructor.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public AnimationRule[]? AdditionalConditions { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool MatchAny { get; init; }
        /// <summary>Minimum fraction of one cycle travelled before evaluating this edge.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public float? ExitTime { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool ExitOnly { get; init; }
        [JsonIgnore] public int RuleCount => ExitOnly ? 0 : 1 + (AdditionalConditions?.Length ?? 0);
        public AnimationRule Rule(int index) => index == 0 ? new(Parameter, Condition, Threshold) : AdditionalConditions![index - 1];
        public bool Matches(float value, bool triggered) => ExitOnly || Rule(0).Matches(value, triggered);
        internal ClipTransition Copy() => this with { AdditionalConditions = AdditionalConditions?.ToArray() };

        // Preview and playback share the predicate and trigger consumption order.
        // A rejected AND must not steal a trigger needed by a lower priority edge.
        internal bool TryMatch(Dictionary<int, float>? values, HashSet<int>? triggers, out int failed, float progress = 0)
        {
            failed = -1;
            if (ExitTime is float minimum && progress < minimum) return false;
            if (ExitOnly) return ExitTime.HasValue;
            for (int i = 0; i < RuleCount; i++)
            {
                var rule = Rule(i);
                if (string.IsNullOrWhiteSpace(rule.Parameter)) { failed = i; return false; }
                int id = AnimatorComponent.StringToHash(rule.Parameter);
                if (!rule.Matches(values?.GetValueOrDefault(id) ?? 0, triggers?.Contains(id) == true))
                {
                    failed = i;
                    if (!MatchAny) return false;
                }
                else if (MatchAny)
                {
                    if (rule.Condition == AnimationCondition.Trigger) triggers!.Remove(id);
                    failed = -1;
                    return true;
                }
            }
            if (MatchAny) return false;
            if (triggers is { Count: > 0 })
                for (int i = 0; i < RuleCount; i++)
                    if (Rule(i) is { Condition: AnimationCondition.Trigger } rule)
                        triggers.Remove(AnimatorComponent.StringToHash(rule.Parameter));
            return true;
        }
    }
    public sealed record ClipMarker(int Clip,float Time,string Function);

    public sealed partial class AnimatorComponent
    {
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        public ClipTransition[]? Transitions {get;set;}
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<int, BlendTree1D>? StateBlends { get; set; }
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        public ClipMarker[]? Markers {get;set;}
        Dictionary<int,float>? parameters;
        HashSet<int>? triggers;
        float? seek;
        [JsonIgnore] public float Length => duration;
        [JsonIgnore] public float NormalizedTime => duration > 0 ? time / duration : 0;
        [JsonIgnore] public bool Blending => prior >= 0 && fade < FadeSeconds;
        public float ClipDuration(int index) => (uint)index < Clips.Length && Data.Length > 0
            ? Source.Durations[index] : 0;

        public static int StringToHash(string name) => StringComparer.Ordinal.GetHashCode(name);
        public void SetFloat(string name, float value) => Set(StringToHash(name), value);
        public float GetFloat(string name) => Get(StringToHash(name));
        public void SetBool(string name, bool value) => SetFloat(name, value ? 1 : 0);
        public bool GetBool(string name) => GetFloat(name) != 0;
        public void SetTrigger(string name) => Trigger(StringToHash(name), true);
        public void ResetTrigger(string name) => Trigger(StringToHash(name), false);
        public void Play(string name, float fadeSeconds = 0, float normalizedTime = 0) =>
            Seek(FindClip(StringToHash(name)), normalizedTime, fadeSeconds);
        internal string ClipName(int index)=>root!=null && (uint)index<root.Clips.Length ?
            root.Clips[index].Name : "";
        internal void Set(int id,float value){if(float.IsFinite(value)) (parameters??=[])[id]=value;}
        internal float Get(int id)=>parameters?.GetValueOrDefault(id)??0;
        internal void Trigger(int id,bool set){if(set)(triggers??=[]).Add(id);else triggers?.Remove(id);}
        void ResetController(){parameters?.Clear();triggers?.Clear();seek=null;duration=0;markerState=-1;}
        internal int FindClip(int hash)
        {
            for(int i=0;root!=null && i<root.Clips.Length;i++)
                if(StringToHash(ClipName(i))==hash) return i;
            return -1;
        }
        internal void Seek(int clip,float offset,float seconds)
        {
            if(clip<0||root==null||clip>=root.Clips.Length)return;
            restartWindows=true;
            Clip=clip;
            FadeSeconds=Math.Max(0,seconds);
            if(float.IsFinite(offset))seek=Math.Clamp(offset,0,1);
            markerState=-1;
        }
        int Evaluate(int fallback)
        {
            if(Transitions==null || root==null)return fallback;
            int current = State < 0 ? fallback : State;
            for (int i = 0; i < Transitions.Length; i++)
            {
                var t = Transitions[i];
                if(t==null || t.From>=0 && t.From!=current || t.To==current || (uint)t.To>=root.Clips.Length ||
                    !t.ExitOnly && string.IsNullOrEmpty(t.Parameter))continue;
                if(t.TryMatch(parameters, triggers, out _, StateProgress))
                {
                    LastTransition = i;
                    // Update maps the old contacts into the new state. A matched
                    // phase is not elapsed time for the new state's exit gate.
                    Clip=t.To;
                    FadeSeconds=Math.Max(0,t.Fade);
                    seek=null;
                    markerState=-1;
                    return t.To;
                }
            }
            return fallback;
        }
        int markerState = -1;
        List<(double Distance,int Index)>? crossed;
        void QueueMarkers(GameObject owner,float from,float to)
        {
            if(Markers is not { Length: > 0 } || from==to || PlaySession.Current is not {} session)return;
            bool entering = markerState != State;
            markerState = State;
            crossed ??= [];
            crossed.Clear();
            bool forward = to > from;
            double travel = Math.Abs((double)to - from);
            if (!double.IsFinite(travel) || !float.IsFinite(duration) || duration <= 0) return;
            for (int i=0; i<Markers.Length; i++)
            {
                var marker = Markers[i];
                if(marker==null||marker.Clip!=State||marker.Time<0||marker.Time>duration||string.IsNullOrWhiteSpace(marker.Function)) continue;
                double distance = forward ? marker.Time - (double)from : from - (double)marker.Time;
                if (distance < 0 || distance == 0 && !entering)
                {
                    if (!PlaybackLoop) continue;
                    distance += duration;
                    if (distance == 0) distance += duration;
                }
                if (distance <= travel) crossed.Add((distance,i));
            }
            if (crossed.Count == 0) return;
            if (crossed.Count > 1) crossed.Sort();
            // A short loop can wrap more than once in one update. Repeat the sorted
            // sequence for each lap, including partial laps in either direction.
            for (double offset = 0; offset <= travel; offset += duration)
            {
                foreach (var hit in crossed)
                {
                    if (offset + hit.Distance > travel) return;
                    session.AnimationEvents.Enqueue((owner,Markers[hit.Index].Function));
                }
                if (!PlaybackLoop) break;
            }
        }
    }
}
