using System.Buffers.Binary;
using CuiGuang.Core;
using CuiGuang.Runtime;
using Vortice.Direct3D11;
using Vortice.Mathematics;
using Vortice.MediaFoundation;
using static Vortice.MediaFoundation.MediaFactory;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // Media Foundation workers share our immediate context. Pay the cost of
    // D3D11 serialization only while at least one decoder is using this device.
    int videoUsers;
    ID3D11Multithread? videoThreads;
    bool wasProtected;

    void StartVideo()
    {
        if (videoUsers == 0)
        {
            videoThreads = _context.QueryInterface<ID3D11Multithread>();
            wasProtected = videoThreads.SetMultithreadProtected(true);
        }
        videoUsers++;
    }

    void StopVideo()
    {
        if (--videoUsers != 0) return;
        videoThreads!.SetMultithreadProtected(wasProtected);
        videoThreads.Dispose();
        videoThreads = null;
    }

    public sealed partial class WindowOutput
    {
        /// <summary>Open a local MP4 on this output's D3D device. Other inputs use the host decoder.</summary>
        public TexturePlayback? OpenTexturePlayback(VideoPlayerComponent clip, VideoPlayerComponent.VideoPlayback request, string root)
        {
            if (!owner._videoSupport || request.HasStream) return null;
            if (request.Data is { } data)
            {
                if (data.Length < 12 || !data.AsSpan(4,4).SequenceEqual("ftyp"u8)) return null;
            }
            else if (Path.GetExtension(request.Source).ToLowerInvariant() is not (".mp4" or ".m4v")) return null;

            var decoder = new TexturePlayback(this,clip,request);
            try
            {
                decoder.Open(root);
                return decoder;
            }
            catch { decoder.Dispose(); throw; }
        }

        /// <summary>Media Engine frame server. Call on the viewport thread, dispose before the output.</summary>
        public sealed class TexturePlayback : IDisposable
        {
            readonly WindowOutput output;
            readonly VideoPlayerComponent clip;
            readonly VideoPlayerComponent.VideoPlayback request;
            IMFDXGIDeviceManager? manager;
            IMFMediaEngine engine = null!;
            MFByteStream? input;
            Stream? stream;
            bool started, sharing, disposed, playing, muted;
            double volume = 1, rate = 1;
            long deadline, seekStarted;
            volatile int error;
            RectI destination;
            public bool NeedsTick => destination.Width == 0 || seekStarted != 0;
            public double? PendingSeek { get; private set; }

            internal TexturePlayback(WindowOutput output, VideoPlayerComponent clip, VideoPlayerComponent.VideoPlayback request)
            {
                this.output = output;
                this.clip = clip;
                this.request = request;
            }

            internal void Open(string root)
            {
                var file = request.Data == null ? VideoPlayerComponent.ResolveFile(root,request.Source)
                    ?? throw new FileNotFoundException("找不到项目视频  ·  " + request.Source) : null;
                stream = file != null ? GameFiles.OpenRead(file) : new MemoryStream(request.Data!,writable:false);
                if (!SupportedAvc(stream)) throw new NotSupportedException("MP4 未使用受支持的 H.264 编码配置");
                stream.Position = 0;
                stream = Stream.Synchronized(stream);
                MFStartup().CheckError();
                started = true;
                output.owner.StartVideo();
                sharing = true;
                manager = MFCreateDXGIDeviceManager();
                manager.ResetDevice(output.owner._device).CheckError();
                using var attributes = MFCreateAttributes(3);
                attributes.Set(MediaEngineAttributeKeys.DxgiManager.Guid,manager).CheckError();
                attributes.Set(MediaEngineAttributeKeys.VideoOutputFormat.Guid,(uint)RenderTexture.PixelFormat).CheckError();
                using var factory = new IMFMediaEngineClassFactory();
                engine = factory.CreateInstance(MediaEngineCreateFlags.None,attributes,Notify);
                engine.Preload = MediaEnginePreload.Automatic;
                // Use a byte stream for loose and packed files alike. Only the
                // validated project stream is readable, never an external URL.
                input = new MFByteStream(stream);
                using var extended = engine.QueryInterface<IMFMediaEngineEx>();
                extended.SetSourceFromByteStream(input,"video.mp4");
                deadline = Environment.TickCount64 + 5000;
            }

            // Some drivers hang even in IMFMediaEngine.Shutdown after opening
            // High 4:4:4. Check the sample description before creating the engine.
            // Skip mdat by seeking, including in archives with moov at the end.
            static bool SupportedAvc(Stream source)
            {
                int remaining = 512;
                bool Find(ReadOnlySpan<byte> type, ref long end)
                {
                    Span<byte> header = stackalloc byte[8];
                    while (end - source.Position >= 8 && --remaining >= 0)
                    {
                        long start = source.Position;
                        source.ReadExactly(header);
                        bool match = header[4..].SequenceEqual(type);
                        long size = BinaryPrimitives.ReadUInt32BigEndian(header);
                        if (size == 1)
                        {
                            if (end - start < 16) return false;
                            source.ReadExactly(header);
                            size = BinaryPrimitives.ReadInt64BigEndian(header);
                        }
                        if (size < source.Position - start || size > end - start) return false;
                        if (match) { end = start + size; return true; }
                        source.Position = start + size;
                    }
                    return false;
                }

                long movie = source.Length;
                if (!Find("moov"u8,ref movie)) return false;
                Span<byte> config = stackalloc byte[4];
                while (source.Position < movie)
                {
                    long track = movie;
                    if (!Find("trak"u8,ref track)) break;
                    long end = track;
                    if (Find("mdia"u8,ref end) && Find("minf"u8,ref end) &&
                        Find("stbl"u8,ref end) && Find("stsd"u8,ref end) && end-source.Position >= 8)
                    {
                        source.Position += 8; // FullBox header and entry count
                        if (Find("avc1"u8,ref end) && end-source.Position >= 78)
                        {
                            source.Position += 78; // VisualSampleEntry
                            if (!Find("avcC"u8,ref end) || end-source.Position < 4) return false;
                            source.ReadExactly(config);
                            return config[0] == 1 && config[1] is 66 or 77 or 100 && config[3] <= 51;
                        }
                    }
                    source.Position = track;
                }
                return false;
            }

            void Notify(MediaEngineEvent kind, nuint param1, int param2)
            {
                // Worker callbacks never access the render context or the scene.
                if (kind is MediaEngineEvent.Error or MediaEngineEvent.StreamRenderingError or MediaEngineEvent.ResourceLost)
                    error = param2 != 0 ? param2 : unchecked((int)0x80004005);
            }

            void Sync()
            {
                if (muted != clip.Mute) engine.Muted = muted = clip.Mute;
                if (volume != clip.Volume) engine.Volume = volume = clip.Volume;
                if (rate != clip.PlaybackRate) engine.PlaybackRate = rate = clip.PlaybackRate;
                if (playing == clip.IsPlaying) return;
                playing = clip.IsPlaying;
                (playing ? engine.Play() : engine.Pause()).CheckError();
            }

            void Seek(double seconds,bool notify)
            {
                PendingSeek = notify ? seconds : null;
                engine.CurrentTime = seconds;
                seekStarted = Environment.TickCount64;
                deadline = seekStarted + 5000;
            }

            void Transfer()
            {
                bool first = destination.Width == 0;
                int w=0,h=0;
                if (first)
                {
                    engine.GetNativeVideoSize(out w,out h);
                    if (w is < 1 or > 16384 || h is < 1 or > 16384 || (long)w*h > 4096L*8192)
                        throw new InvalidDataException("无效的视频尺寸");
                    int edge = Math.Max(w,h), limit = request.MaxTextureSize;
                    int Scale(int n) => limit == 0 || edge <= limit ? n : Math.Max(1,(n*limit + edge/2)/edge);
                    destination = new RectI(0,0,Scale(w),Scale(h));
                }
                var frame = output.VideoTarget(clip,destination.Width,destination.Height);
                engine.TransferVideoFrame(frame.Texture,destination);
                if (!first) return;
                // The host can recreate the window/device while this request is paused.
                if (request.Prepared && request.Position > 0) Seek(request.Position,false);
                else request.Opened(w,h,engine.Duration);
            }

            // S_FALSE is a successful HRESULT but means "keep the old frame".
            // The bool overload in Vortice 3.6.2 treats both statuses as true.
            public bool Tick()
            {
                if (error != 0) throw new InvalidDataException($"Media Engine 0x{error:X8}");
                if (NeedsTick && Environment.TickCount64 > deadline)
                    throw new TimeoutException("Media Engine 视频帧超时");
                bool opening = destination.Width == 0;
                if (opening && engine.ReadyState >= MediaEngineReady.HaveMetadata && !engine.HasVideo())
                    throw new InvalidDataException("没有视频轨道");
                if (!opening)
                {
                    Sync();
                    if (request.TryGetSeek(out var seconds)) Seek(seconds,true);
                    if (!playing && !NeedsTick) return false;
                }
                var result = engine.OnVideoStreamTick_(out _);
                result.CheckError();
                bool ready = result.Code == 0;
                if (ready) Transfer();
                if (!request.Current || destination.Width == 0) return ready;

                if (!opening && seekStarted != 0 && !engine.IsSeeking &&
                    (ready || Environment.TickCount64 - seekStarted >= 250))
                {
                    // Seeking to the current frame can finish without a fresh sample.
                    seekStarted = 0;
                    if (PendingSeek is double target) request.ReportPosition(target,true);
                    PendingSeek = null;
                    if (!request.Current) return ready;
                }
                if (playing && !NeedsTick && engine.IsEnded)
                {
                    playing = false;
                    if (!request.Ended()) return ready;
                    Seek(0,false);
                }
                else if (playing && !NeedsTick)
                {
                    double time = engine.CurrentTime;
                    request.ReportPosition(request.Duration > 0 ? Math.Min(time,request.Duration) : time);
                }
                // Preparation and loop callbacks may pause, seek, or replace the source.
                if (!request.Current) return ready;
                if (request.TryGetSeek(out var targetTime)) Seek(targetTime,true);
                Sync();
                return ready;
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                try
                {
                    engine?.Shutdown();
                    engine?.Dispose();
                    try { input?.Close(); }
                    catch (SharpGen.Runtime.SharpGenException) { } // Already closed by Shutdown.
                    input?.Dispose();
                    stream?.Dispose();
                    manager?.Dispose();
                }
                finally
                {
                    if (started) MFShutdown();
                    if (sharing) output.owner.StopVideo();
                }
            }
        }
    }
}
