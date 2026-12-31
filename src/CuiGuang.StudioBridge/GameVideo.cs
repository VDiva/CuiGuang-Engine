using CuiGuang.Core;
using CuiGuang.Rendering;

namespace CuiGuang.StudioBridge;

// Both the game callbacks and the D3D texture upload run on the viewport thread.
// Decoder threads never access the scene or the swap chain.
internal sealed class GameVideo(PlaySession session, string root, Renderer.WindowOutput chain) : IDisposable
{
    readonly Dictionary<VideoPlayerComponent,Frame> frames = [];
    int? uiVersion;
    public bool NeedsTick { get; private set; }

    public void Tick(bool game, bool paused)
    {
        var scene = session.Scene;
        if (uiVersion != FrameWork.FrameworkLauncher.UiVersion)
        {
            uiVersion = FrameWork.FrameworkLauncher.UiVersion;
            foreach (var owner in scene.Objects)
                foreach (var component in owner.Components)
                    if (component is VideoPlayerComponent clip && !frames.ContainsKey(clip))
                        frames.Add(clip,new Frame(owner,clip,chain));
        }

        NeedsTick = false;
        foreach (var (clip,frame) in frames)
        {
            if (!frame.Attached(scene))
            {
                frame.Close();
                frames.Remove(clip);
                continue;
            }
            NeedsTick |= frame.Tick(root,game,paused || session.Paused);
        }
    }

    public void Dispose()
    {
        foreach (var frame in frames.Values) frame.Close();
        frames.Clear();
        NeedsTick = false;
    }

    sealed class Frame(GameObject owner, VideoPlayerComponent clip, Renderer.WindowOutput chain)
    {
        readonly Action<nint,int,int,int> present = (buffer,width,height,stride) =>
            chain.UpdateVideo(clip,buffer,width,height,stride);
        VideoPlayerComponent.VideoPlayback? playback;
        VlcPlayback? player;
        bool playing;
        long seekUntil;

        public bool Attached(Scene scene) => owner.Components.Contains(clip) && scene.Objects.Contains(owner);

        public void Close()
        {
            if (player == null) return;
            if (playback is { Current:true, HasStream:true }) clip.Stop();
            if (playback != null) playback.Suspended = true;
            playback = null;
            playing = false;
            seekUntil = 0;
            var decoder = player;
            player = null;
            chain.ClearVideo(clip);
            decoder.Dispose();
        }

        void Open(VideoPlayerComponent.VideoPlayback request, string root)
        {
            playback = request;
            var decoder = player = new VlcPlayback
            {
                IsMuted=clip.Mute, Volume=clip.Volume, SpeedRatio=clip.PlaybackRate
            };
            decoder.Opened += () => request.Opened(decoder.VideoWidth,decoder.VideoHeight,decoder.Duration);
            decoder.Failed += error => request.Failed("视频解码失败  ·  " + error.GetBaseException().Message);
            decoder.Ended += () =>
            {
                playing = false;
                request.Ended();
            };
            decoder.Open(request,root);
        }

        void SyncPlayback(VlcPlayback decoder)
        {
            if (playing == clip.IsPlaying) return;
            playing = clip.IsPlaying;
            if (playing) decoder.Play(); else decoder.Pause();
        }

        public bool Tick(string root, bool game, bool paused)
        {
            var request = clip.Playback;
            if (request != playback) Close();
            if (request == null) return false;
            bool visible = game && clip.Enabled && owner.ActiveInHierarchy;
            request.Suspended = !visible || paused;
            try
            {
                if (player == null && visible) Open(request,root);
                if (player is not { } decoder) return false;
                decoder.Volume = clip.Volume;
                decoder.IsMuted = clip.Mute;
                decoder.SpeedRatio = clip.PlaybackRate;
                SyncPlayback(decoder);
                decoder.Tick(present);
                // A preparation or loop callback may have paused, stopped or replaced the clip.
                if (!request.Current) { Close(); return false; }
                SyncPlayback(decoder);
                if (request.TryGetSeek(out var seconds))
                {
                    decoder.Seek(seconds);
                    request.ReportPosition(seconds,true);
                    // Paused views otherwise sleep indefinitely after this command.
                    seekUntil = Environment.TickCount64 + 500;
                }
                else if (request.Prepared && playing) request.ReportPosition(decoder.Position);
                if (!request.Current) { Close(); return false; }
                return !request.Prepared || Environment.TickCount64 < seekUntil;
            }
            catch (Exception error)
            {
                request.Failed(error.GetBaseException().Message);
                Close();
                return false;
            }
        }
    }
}
