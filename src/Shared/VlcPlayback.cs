using System.IO;
using System.Runtime.InteropServices;
using CuiGuang.Core;
using CuiGuang.Runtime;
using LibVLCSharp.Shared;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace CuiGuang;

// A single local file or seekable stream. All public calls and events run on the
// host's owning thread. Decoder threads only update flags and the frame buffers.
internal sealed class VlcPlayback : IDisposable
{
    /// <summary>Enable automatic LibVLC hardware decoding (with software fallback). Set before first video open.</summary>
    public static bool HardwareDecoding { get; set; } =
        !string.Equals(Environment.GetEnvironmentVariable("CUIGUANG_VLC_HW"), "none", StringComparison.OrdinalIgnoreCase);

    static readonly Lazy<LibVLC> engine = new(() =>
    {
        string root = AppContext.BaseDirectory;
        // The all-in-one Studio bundle keeps one copy in the export template.
        // Standalone hosts load only their own adjacent runtime.
        if (!Directory.Exists(Path.Combine(root, "libvlc")))
        {
            root = typeof(VlcPlayback).Assembly.GetName().Name switch
            {
                "CuiGuang.StudioBridge" => Path.GetFullPath(Path.Combine(root, "..", "classic", "Player")),
                "CuiGuang.Editor" => Path.Combine(root, "Player"),
                _ => root
            };
        }
        string folder = Path.Combine(root, "libvlc", "win-x64");
        if (!File.Exists(Path.Combine(folder, "libvlc.dll")))
            throw new FileNotFoundException("播放器缺少 libvlc/win-x64，请使用完整的发布包。");
        LibVLCSharp.Shared.Core.Initialize(folder);
        string hwArg = HardwareDecoding ? "--avcodec-hw=any" : "--avcodec-hw=none";
        return new LibVLC("--no-video-title-show", "--no-sub-autodetect-file", "--no-osd",
            "--no-plugins-cache", hwArg, "--quiet");
    });

    readonly Frames frames = new();
    volatile bool failed, reachedEnd;
    bool opening;
    VlcPlayer? player;
    Media? media;
    Stream? stream;
    StreamMediaInput? input;
    bool disposed, prepared, playing, ended, muted;
    double volume=1, rate=1, pausedAt;
    long started;

    public event Action? Opened, Ended;
    public event Action<Exception>? Failed;
    public int VideoWidth { get; private set; }
    public int VideoHeight { get; private set; }
    public bool HasVideo => VideoWidth > 0;
    public bool IsPrepared => prepared;
    public double Duration { get; private set; }
    public double Position
    {
        get
        {
            if (!playing || opening || player == null) return pausedAt;
            double seconds = Math.Max(0,player.Time) / 1000d;
            return Duration > 0 ? Math.Min(Duration,seconds) : seconds;
        }
    }
    public double Volume
    {
        get => volume;
        set
        {
            if (volume == value) return;
            volume = Math.Clamp(value,0,1);
            if (player != null) player.Volume = (int)Math.Round(volume*100);
        }
    }
    public bool IsMuted
    {
        get => muted;
        set
        {
            if (muted == value) return;
            muted = value;
            if (player != null && playing) player.Mute = muted;
        }
    }
    public double SpeedRatio
    {
        get => rate;
        set
        {
            if (rate == value) return;
            rate = value;
            player?.SetRate((float)rate);
        }
    }

    public void Open(string file)
    {
        if (GameFiles.IsPacked(file)) Open(GameFiles.OpenRead(file));
        else Open(new Media(engine.Value,file,FromType.FromPath));
    }
    public void Open(VideoPlayerComponent.VideoPlayback request,string? root)
    {
        frames.MaxTextureSize = (uint)request.MaxTextureSize;
        if (request.HasStream) Open(request.BindStream(this));
        else if (request.Data is { } data) Open(new MemoryStream(data,writable:false));
        else Open(VideoPlayerComponent.ResolveFile(root,request.Source)
            ?? throw new FileNotFoundException("找不到项目视频  ·  " + request.Source));
    }

    void Open(Stream data)
    {
        stream = data;
        Span<byte> header = stackalloc byte[12];
        data.Position = 0;
        int read = data.ReadAtLeast(header,header.Length,throwOnEndOfStream:false);
        data.Position = 0;
        input = new StreamMediaInput(data);
        var source = new Media(engine.Value,input);
        // For callback inputs, avformat avoids AVI read-ahead timestamps and
        // stale paused frames after an MP4 seek in an archive.
        if (read == header.Length && (header[4..8].SequenceEqual("ftyp"u8) ||
            header.StartsWith("RIFF"u8) && header[8..].SequenceEqual("AVI "u8)))
            source.AddOption(":demux=avformat");
        Open(source);
    }

    void Open(Media source)
    {
        media = source;
        player = new VlcPlayer(engine.Value);
        player.SetVideoFormatCallbacks(frames.Format,frames.Cleanup);
        player.SetVideoCallbacks(frames.Lock,null,frames.Display);
        player.EncounteredError += (_,_) => failed = true;
        player.EndReached += (_,_) => reachedEnd = true;
        Start();
    }

    public void Tick(Action<nint,int,int,int> present)
    {
        if (disposed || player == null) return;
        if (failed) { Fail(); return; }
        // LibVLC can rescale an H.264 picture into a taller, aligned buffer.
        // Query the visible dimensions outside the frame lock, before presenting.
        if (frames.Pending)
        {
            if (!HasVideo)
            {
                uint width=0, height=0;
                player.Size(0,ref width,ref height);
                if (width is > 0 and <= 16384 && height is > 0 and <= 16384)
                {
                    VideoWidth=(int)width;
                    VideoHeight=(int)height;
                }
            }
            frames.Present(present,out int w,out int h);
            if (!HasVideo) { VideoWidth=w; VideoHeight=h; }
        }
        if (opening) CheckOpened();
        if (!disposed && reachedEnd) Finish();
    }

    void Start()
    {
        if (ended)
        {
            player!.Stop();
            if (stream != null) stream.Position = 0;
        }
        ended = reachedEnd = false;
        opening = true;
        pausedAt = 0;
        started = Environment.TickCount64;
        player!.Mute = muted || !playing;
        player.Volume = (int)Math.Round(volume*100);
        player.SetRate((float)rate);
        if (!player.Play(media!)) throw new InvalidDataException("LibVLC 无法打开媒体。");
    }

    void CheckOpened()
    {
        if (player == null || !opening) return;
        if (Environment.TickCount64-started > 10000) { Fail(); return; }
        if (player.State != VLCState.Playing) return;
        if (!HasVideo && (player.VideoTrackCount > 0 || player.AudioTrackCount <= 0)) return;
        opening = false;
        if (!playing) player.SetPause(true);
        if (!playing || pausedAt > 0) player.Time = (long)Math.Round(pausedAt*1000);
        player.Mute = muted || !playing;
        player.Volume = (int)Math.Round(volume*100);
        if (prepared) return;
        Duration = Math.Max(0,player.Length)/1000d;
        prepared = true;
        Opened?.Invoke();
    }

    public void Play()
    {
        if (player == null) return;
        playing = true;
        if (ended) { Start(); return; }
        if (Duration > 0 && pausedAt >= Duration) Seek(0);
        player.Mute = muted;
        if (!opening) player.SetPause(false);
    }

    public void Pause()
    {
        if (player == null || !playing) return;
        pausedAt = Position;
        playing = false;
        if (!opening) player.SetPause(true);
        player.Mute = true;
    }

    public void Seek(double seconds)
    {
        if (player == null || !prepared) return;
        if (ended && seconds < Duration) Start();
        pausedAt = Math.Clamp(seconds,0,Duration);
        if (!opening) player.Time = (long)Math.Round(pausedAt*1000);
    }

    void Finish()
    {
        reachedEnd = false;
        if (!prepared) { Fail(); return; }
        opening = false;
        playing = false;
        ended = true;
        pausedAt = Duration;
        Ended?.Invoke();
    }

    void Fail()
    {
        Dispose();
        Failed?.Invoke(new InvalidDataException("LibVLC 无法解码此媒体。"));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        opening = false;
        player?.Stop();
        player?.Dispose();
        player = null;
        media?.Dispose();
        input?.Dispose();
        stream?.Dispose();
        frames.Dispose();
        media = null;
        input = null;
        stream = null;
    }

    // RV32 triple-buffered with aligned pitch so the host uploads outside the lock
    // without stalling LibVLC's decoder thread or risking concurrent buffer reuse/free.
    sealed unsafe class Frames : IDisposable
    {
        readonly object gate = new();
        nint write, ready, front;
        List<nint>? retired;
        int w, h, stride;
        bool presenting;
        volatile bool pending;
        public bool Pending => pending;
        public uint MaxTextureSize { get; set; }

        public uint Format(ref nint opaque, nint chroma, ref uint width, ref uint height, ref uint pitch, ref uint lines)
        {
            if (width is 0 or > 16384 || height is 0 or > 16384 || (long)width * height > 4096L * 8192) return 0;
            // Let VLC scale when converting to RV32, before allocating all three
            // host buffers. Natural video dimensions still come from player.Size.
            uint edge = Math.Max(width,height);
            if (MaxTextureSize > 0 && edge > MaxTextureSize)
            {
                width = Math.Max(1u,(width * MaxTextureSize + edge / 2) / edge);
                height = Math.Max(1u,(height * MaxTextureSize + edge / 2) / edge);
            }
            pitch = (width * 4 + 31) & ~31u;
            lines = (height + 31) & ~31u;
            "RV32"u8.CopyTo(new Span<byte>((void*)chroma, 4));
            nuint bytes = (nuint)pitch * lines;
            lock (gate)
            {
                FreeLocked();
                w = (int)width; h = (int)height; stride = (int)pitch;
                try
                {
                    write = (nint)NativeMemory.AlignedAlloc(bytes, 32);
                    ready = (nint)NativeMemory.AlignedAlloc(bytes, 32);
                    front = (nint)NativeMemory.AlignedAlloc(bytes, 32);
                }
                catch (OutOfMemoryException) { FreeLocked(); return 0; }
                return 1;
            }
        }

        public nint Lock(nint opaque, nint planes)
        {
            lock (gate)
            {
                Marshal.WriteIntPtr(planes, write);
                return write;
            }
        }

        public void Display(nint opaque, nint picture)
        {
            lock (gate)
            {
                if (write == 0 || ready == 0) return;
                (ready, write) = (write, ready);
                pending = true;
            }
        }

        public void Present(Action<nint, int, int, int> present, out int width, out int height)
        {
            nint buffer;
            int localW, localH, localStride;
            lock (gate)
            {
                width = height = 0;
                if (!pending || ready == 0 || front == 0) return;
                pending = false;
                (front, ready) = (ready, front);
                buffer = front;
                localW = w;
                localH = h;
                localStride = stride;
                presenting = true;
            }
            width = localW;
            height = localH;
            try
            {
                // Invoke D3D11/WPF texture upload completely outside the lock.
                present(buffer, localW, localH, localStride);
            }
            finally
            {
                List<nint>? toFree = null;
                lock (gate)
                {
                    presenting = false;
                    if (retired is { Count: > 0 })
                    {
                        toFree = retired;
                        retired = null;
                    }
                }
                if (toFree != null)
                {
                    for (int i = 0; i < toFree.Count; i++)
                        NativeMemory.AlignedFree((void*)toFree[i]);
                }
            }
        }

        public void Cleanup(ref nint opaque) => Dispose();
        public void Dispose() { lock (gate) FreeLocked(); }
        void FreeLocked()
        {
            if (write != 0) { NativeMemory.AlignedFree((void*)write); write = 0; }
            if (ready != 0) { NativeMemory.AlignedFree((void*)ready); ready = 0; }
            if (front != 0)
            {
                if (presenting) (retired ??= []).Add(front);
                else NativeMemory.AlignedFree((void*)front);
                front = 0;
            }
            pending = false;
        }
    }
}
