using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    int _stillSample;

    static class StillColor
    {
        // 16-bit linear light leaves enough room for 64 alpha-weighted samples
        // in a signed 32-bit accumulator, including the rounding bias.
        internal static readonly int[] Decode = new int[256];
        internal static readonly byte[] Encode = new byte[65536];
        static StillColor()
        {
            for (int i=0; i<Decode.Length; i++)
            {
                double s = i/255d;
                Decode[i] = (int)Math.Round(65535*(s<=.04045 ? s/12.92 : Math.Pow((s+.055)/1.055,2.4)));
            }
            for (int i=0; i<Encode.Length; i++)
            {
                double x = i/65535d;
                Encode[i] = (byte)Math.Round(255*(x<=.0031308 ? x*12.92 : 1.055*Math.Pow(x,1/2.4)-.055));
            }
        }
    }

    /// <summary>
    /// Render a frozen view at 4, 16 or 64 subpixel positions. Returns owned straight-alpha
    /// BGRA8. This blocking operation resets view history. Use a dedicated renderer and a
    /// RenderSnapshot for background export. Do not modify the scene during the call.
    /// </summary>
    public byte[] RenderStill(Scene scene, RenderFrame frame, int samples=16,
        IProgress<int>? progress=null, CancellationToken cancellationToken=default)
    {
        ObjectDisposedException.ThrowIf(_disposed,this);
        if (_drawing || _stillSample!=0) throw new InvalidOperationException("不能在绘制过程中导出静帧。");
        if (frame.Width is <1 or >16384 || frame.Height is <1 or >16384)
            throw new ArgumentOutOfRangeException(nameof(frame));
        int side = samples switch { 4=>2, 16=>4, 64=>8, _=>throw new ArgumentOutOfRangeException(nameof(samples)) };
        cancellationToken.ThrowIfCancellationRequested();
        int[] sums = new int[checked(frame.Width*frame.Height*4)];
        int[] linear = StillColor.Decode;
        var pipeline = frame.Pipeline ?? Pipeline.Asset;
        if (pipeline.AdaptiveShading || pipeline.PerformanceMode!=RenderPerformance.Quality || pipeline.RenderScale!=1)
            frame = frame with { Pipeline = pipeline with { AdaptiveShading=false, PerformanceMode=RenderPerformance.Quality, RenderScale=1 } };
        _viewKey = null;
        try
        {
            // Stratified rotated grid. One sample per cell, with every row
            // and column also covering all of their finer subpixel intervals.
            for (int i=0; i<samples; i++)
            {
                _stillSample = i+1;
                cancellationToken.ThrowIfCancellationRequested();
                int x = i%side, y = i/side;
                float dx = (x*side+y+.5f)/samples-.5f;
                float dy = (y*side+side-x-.5f)/samples-.5f;
                var shift = Matrix4x4.CreateTranslation(2*dx/frame.Width,2*dy/frame.Height,0);
                byte[] pixels = Render(scene,frame with { Projection=frame.Projection*shift });
                for (int j=0; j<sums.Length; j+=4)
                {
                    int alpha = pixels[j+3];
                    sums[j] += linear[pixels[j]]*alpha;
                    sums[j+1] += linear[pixels[j+1]]*alpha;
                    sums[j+2] += linear[pixels[j+2]]*alpha;
                    sums[j+3] += alpha;
                }
                progress?.Report((i+1)*99/samples);
            }
            cancellationToken.ThrowIfCancellationRequested();
            var result = new byte[sums.Length];
            byte[] encode = StillColor.Encode;
            for (int j=0; j<sums.Length; j+=4)
            {
                int alpha = sums[j+3];
                int coverage = (alpha+samples/2)/samples;
                if (coverage==0) continue;
                result[j+3] = (byte)coverage;
                for (int k=0; k<3; k++) result[j+k] = encode[(sums[j+k]+alpha/2)/alpha];
            }
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(100);
            return result;
        }
        finally
        {
            _stillSample = 0;
            _viewKey = null;
        }
    }
}
