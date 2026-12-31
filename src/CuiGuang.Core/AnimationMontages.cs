using System.Text.Json.Serialization;

namespace CuiGuang.Core;

public sealed partial class AnimatorComponent
{
    // One active interval set per clock. Cross both boundaries even if a short
    // damage window begins and ends between two rendered frames.
    sealed class NotificationClock
    {
        readonly List<NotifyWindow> active = [];
        readonly List<(float At,int Index,bool Leaving)> boundaries = [];
        List<NotifyWindow>? previous;
        internal void Clear(AnimatorComponent animator)
        {
            foreach (var window in active) animator.Emit(window.Exit);
            active.Clear();
            previous = null;
        }
        void Set(AnimatorComponent animator, NotifyWindow window, bool on)
        {
            if (on)
            {
                if (active.Contains(window)) return;
                active.Add(window);
                animator.Emit(window.Enter);
            }
            else if (active.Remove(window)) animator.Emit(window.Exit);
        }
        internal void Sample(AnimatorComponent animator, List<NotifyWindow> windows, float from, float to)
        {
            if (previous == windows && from == to) return;
            if (previous != windows) Clear(animator);
            previous = windows;
            bool reverse = to < from;
            boundaries.Clear();
            for (int i=0; i<windows.Count; ++i)
            {
                var w = windows[i];
                float start = reverse ? w.End : w.Start, end = reverse ? w.Start : w.End;
                Set(animator,w,reverse ? from > end && from <= start : from >= start && from < end);
                if (reverse ? start < from && start >= to : start > from && start <= to)
                    boundaries.Add((Math.Abs(start-from),i,false));
                if (reverse ? end < from && end >= to : end > from && end <= to)
                    boundaries.Add((Math.Abs(end-from),i,true));
            }
            if (boundaries.Count > 1) boundaries.Sort();
            foreach (var (_,index,leaving) in boundaries) Set(animator,windows[index],!leaving);
            if (from != to)
                foreach (var window in active) animator.Emit(window.Tick);
        }
    }

    GameObject? animationOwner;
    NotificationClock? stateClock;
    bool restartWindows;
    void Emit(string? method)
    {
        if (!PreviewOnly && !string.IsNullOrEmpty(method) && animationOwner != null)
            PlaySession.Current?.AnimationEvents.Enqueue((animationOwner, method));
    }
    void StateWindows(float from,float to,bool loop)
    {
        if (restartWindows) { stateClock?.Clear(this); restartWindows=false; }
        if (Tracks == null || !Tracks.Windows.TryGetValue(State,out var windows) || windows.Count == 0)
        {
            stateClock?.Clear(this);
            return;
        }
        if (!(duration > 0) || !float.IsFinite(to)) return;
        var clock=stateClock ??= new();
        from /= duration;
        to /= duration;
        if (loop && to > from)
        {
            while (to >= 1)
            {
                clock.Sample(this,windows,from,1);
                clock.Clear(this);
                from=0;
                float next=to-1;
                if (next==to) return;
                to=next;
            }
        }
        else if (loop && to < from)
        {
            while (to < 0)
            {
                clock.Sample(this,windows,from,0);
                clock.Clear(this);
                from=1;
                float next=to+1;
                if (next==to) return;
                to=next;
            }
        }
        clock.Sample(this,windows,from,Math.Clamp(to,0,1));
    }

    sealed class ActionPlayer(AnimationMontage asset)
    {
        public readonly AnimationMontage Asset=asset;
        public readonly AnimationLayer Layer = new() { RootBoneMask=asset.RootBone, LocalSpace=true, Loop=false, Speed=0 };
        public readonly NotificationClock Clock=new();
        public int Index;
        public MontageSection Step => Asset.Sections[Index];
        public float Progress, Age, Release=-1, ReleaseWeight;
        public MontageStatus Snapshot => new(Asset.Name,Asset.Slot,Step.Name,Progress,Layer.Weight,Release>=0);
    }
    List<ActionPlayer>? actions;
    [JsonIgnore] public bool PlayingMontage => actions is { Count: >0 };

    /// <summary>Start an ordered action sequence. Another action in the same slot is interrupted.</summary>
    public bool PlayMontage(string name,string? section=null)
    {
        var asset=Tracks?.Montages.Find(m=>m.Name==name);
        if (asset == null || asset.Sections.Count == 0 || Data.Length == 0) return false;
        int first = section == null ? 0 : asset.Sections.FindIndex(s=>s.Name==section);
        if (first < 0 || asset.Sections.Any(s=>(uint)s.Clip >= Clips.Length)) return false;
        actions ??= [];
        StopMontage(asset.Slot, true);
        var player=new ActionPlayer(asset) { Index=first };
        actions.Add(player);
        SetActionPose(player);
        return true;
    }

    public bool JumpToSection(string slot,string section)
    {
        var player=actions?.Find(p=>p.Asset.Slot==slot && p.Release<0);
        int index=player?.Asset.Sections.FindIndex(s=>s.Name==section) ?? -1;
        if (player==null || index<0) return false;
        player.Clock.Clear(this);
        player.Index=index;
        player.Progress=0;
        SetActionPose(player);
        return true;
    }

    public MontageStatus? GetMontage(string slot) => actions?.Find(p=>p.Asset.Slot==slot)?.Snapshot;

    public bool StopMontage(string slot,bool immediate=false)
    {
        var player=actions?.Find(p=>p.Asset.Slot==slot);
        if (player==null) return false;
        if (player.Release<0) BeginRelease(player);
        if (immediate || player.Asset.FadeOut <= 0) actions!.Remove(player);
        cachedState=-1;
        return true;
    }

    internal void ClearActions()
    {
        if (actions != null)
        {
            foreach(var player in actions) player.Clock.Clear(this);
            actions.Clear();
        }
        stateClock?.Clear(this);
        cachedState=-1;
    }

    void BeginRelease(ActionPlayer player)
    {
        player.Clock.Clear(this);
        player.Release=0;
        player.ReleaseWeight=player.Layer.Weight;
    }

    void SetActionPose(ActionPlayer p)
    {
        var step=p.Step;
        p.Layer.Clip=step.Clip;
        p.Layer.Time=(step.Start + p.Progress*(step.End-step.Start))*ClipDuration(step.Clip);
        p.Layer.Weight=p.Release<0 ? p.Asset.FadeIn>0 ? Math.Min(1,p.Age/p.Asset.FadeIn) : 1 :
            p.Asset.FadeOut>0 ? p.ReleaseWeight*Math.Max(0,1-p.Release/p.Asset.FadeOut) : 0;
    }

    void ApplyMontages(float dt)
    {
        if (actions == null) return;
        for(int i=0; i<actions.Count; ++i)
        {
            var p=actions[i];
            float remaining=Math.Max(0,dt);
            // Prevent a malformed, near-zero looping range from hanging playback.
            for(int guard=0; p.Release<0 && guard<1024; ++guard)
            {
                var step=p.Step;
                float length=ClipDuration(step.Clip)*(step.End-step.Start)/step.Speed;
                if (!float.IsFinite(length) || length<=0) { BeginRelease(p); break; }
                float left=(1-p.Progress)*length;
                float advance=Math.Min(remaining,left);
                float end=advance>=left ? 1 : Math.Min(1,p.Progress+advance/length);
                p.Clock.Sample(this,step.Windows,p.Progress,end);
                p.Progress=end;
                p.Age+=advance;
                remaining-=advance;
                SetActionPose(p);
                if (end<1) break;
                p.Clock.Clear(this);
                if (!step.Loop && p.Index+1==p.Asset.Sections.Count) { BeginRelease(p); break; }
                if (!step.Loop) p.Index++;
                p.Progress=0;
            }
            if (p.Release>=0)
            {
                p.Release+=remaining;
                if (p.Release>=p.Asset.FadeOut) { actions.RemoveAt(i--); continue; }
            }
            SetActionPose(p);
            ApplyAnimationLayer(p.Layer,0);
        }
    }
}
