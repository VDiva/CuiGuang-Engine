using CuiGuang.Core;
using CuiGuang.Rendering;

namespace CuiGuang.StudioBridge;

// Game callbacks and frame presentation run on the viewport thread. The
// Media Engine and LibVLC paths are mutually exclusive, including audio.
internal sealed class GameVideo(PlaySession session, string root, Renderer.WindowOutput chain) : IDisposable
{
    readonly Dictionary<VideoPlayerComponent,Frame> frames = [];
    readonly bool preferTextures = VlcPlayback.HardwareDecoding &&
        !string.Equals(Environment.GetEnvironmentVariable("CUIGUANG_VIDEO_BACKEND"),"vlc",StringComparison.OrdinalIgnoreCase);
    int? uiVersion;
    public bool NeedsTick { get; private set; }
    internal long TextureTransfers { get; private set; }
    internal long UploadBytes { get; private set; }
    internal string? FallbackReason { get; private set; }

    public void Tick(bool game, bool paused)
    {
        var scene = session.Scene;
        if (uiVersion != PlaySession.UiVersion)
        {
            uiVersion = PlaySession.UiVersion;
            for (int index=0;index<scene.Objects.Count;index++)
            {
                var owner = scene.Objects[index];
                foreach (var component in owner.Components)
                    if (component is VideoPlayerComponent clip && !frames.ContainsKey(clip))
                        frames.Add(clip,new Frame(this,owner,clip,chain,index));
            }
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

    sealed class Frame(GameVideo host, GameObject owner, VideoPlayerComponent clip, Renderer.WindowOutput chain, int ownerIndex)
    {
        readonly Action<nint,int,int,int> present = (buffer,width,height,stride) =>
        {
            chain.UpdateVideo(clip,buffer,width,height,stride);
            host.UploadBytes += (long)width*height*4;
        };
        VideoPlayerComponent.VideoPlayback? playback;
        Renderer.WindowOutput.TexturePlayback? texture;
        VlcPlayback? player;
        bool playing;
        long seekUntil;

        public bool Attached(Scene scene)
        {
            if (!owner.Components.Contains(clip)) return false;
            // Scripts can reorder and replace list entries without notifying the session.
            var objects = scene.Objects;
            if ((uint)ownerIndex < (uint)objects.Count && ReferenceEquals(objects[ownerIndex],owner)) return true;
            ownerIndex = objects.IndexOf(owner);
            return ownerIndex >= 0;
        }

        public void Close()
        {
            if (playback == null) return;
            if (playback is { Current:true, HasStream:true }) clip.Stop();
            playback.Suspended = true;
            playback = null;
            playing = false;
            seekUntil = 0;
            texture?.Dispose();
            texture = null;
            player?.Dispose();
            player = null;
            chain.ClearVideo(clip);
        }

        void OpenVlc(VideoPlayerComponent.VideoPlayback request, string root, double? pendingSeek)
        {
            var decoder = player = new VlcPlayback
            {
                IsMuted=clip.Mute, Volume=clip.Volume, SpeedRatio=clip.PlaybackRate
            };
            decoder.Opened += () =>
            {
                // A device or codec failure after preparation must not restart the movie.
                if (!request.Prepared) request.Opened(decoder.VideoWidth,decoder.VideoHeight,decoder.Duration);
                else
                {
                    decoder.Seek(pendingSeek ?? request.Position);
                    if (pendingSeek is double seconds) request.ReportPosition(seconds,true);
                    seekUntil = Environment.TickCount64 + 500;
                }
            };
            decoder.Failed += error => request.Failed("视频解码失败  ·  " + error.GetBaseException().Message);
            decoder.Ended += () =>
            {
                playing = false;
                request.Ended();
            };
            decoder.Open(request,root);
        }

        bool TickTexture(VideoPlayerComponent.VideoPlayback request, string root)
        {
            try
            {
                texture ??= chain.OpenTexturePlayback(clip,request,root);
                if (texture == null) return false;
                if (texture.Tick()) host.TextureTransfers++;
                return true;
            }
            catch (Exception error)
            {
                host.FallbackReason = error.GetBaseException().Message;
                var pendingSeek = texture?.PendingSeek;
                texture?.Dispose();
                texture = null;
                chain.ClearVideo(clip);
                if (!request.Current) return true;
                OpenVlc(request,root,pendingSeek);
                return false;
            }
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
                if (playback == null && !visible) return false;
                playback = request;
                if (player == null && host.preferTextures && TickTexture(request,root))
                {
                    if (!request.Current) { Close(); return false; }
                    return texture!.NeedsTick;
                }
                if (player == null) OpenVlc(request,root,null);
                var decoder = player!;
                decoder.Volume = clip.Volume;
                decoder.IsMuted = clip.Mute;
                decoder.SpeedRatio = clip.PlaybackRate;
                SyncPlayback(decoder);
                decoder.Tick(present);
                // A preparation or loop callback may have paused, stopped or replaced the clip.
                if (!request.Current) { Close(); return false; }
                SyncPlayback(decoder);
                if (decoder.IsPrepared && request.TryGetSeek(out var seconds))
                {
                    decoder.Seek(seconds);
                    request.ReportPosition(seconds,true);
                    // Paused views otherwise sleep indefinitely after this command.
                    seekUntil = Environment.TickCount64 + 500;
                }
                else if (decoder.IsPrepared && playing) request.ReportPosition(decoder.Position);
                if (!request.Current) { Close(); return false; }
                return !decoder.IsPrepared || Environment.TickCount64 < seekUntil;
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
