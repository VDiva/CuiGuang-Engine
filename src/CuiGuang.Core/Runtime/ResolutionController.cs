namespace CuiGuang.Core;

// Consume only completed GPU samples. The CPU frame interval includes simulation,
// window scheduling and v-sync waits which lowering the resolution cannot fix.
internal struct ResolutionController
{
    RenderPipelineAsset? pipeline;
    int lastSample, overBudget, spare, cooldown;
    float scale;
    const int Samples = 24;
    [System.Runtime.CompilerServices.InlineArray(Samples)]
    struct Window { double value; }
    Window times;
    int cursor, count;
    internal double P90 { get; private set; }
    internal string? Decision { get; private set; }

    internal float Update(RenderPipelineAsset asset, int frame, int sampleFrame, double gpuMs)
    {
        if (asset.DynamicResolution is not { } options)
        {
            this = default;
            return asset.RenderScale;
        }
        if (pipeline != asset)
        {
            pipeline = asset;
            scale = asset.RenderScale;
            lastSample = frame;
            overBudget = spare = cooldown = count = cursor = 0;
            P90 = 0;
        }
        Decision = "waiting";
        if (sampleFrame <= lastSample || !(gpuMs > 0) || !double.IsFinite(gpuMs)) return scale;
        lastSample = sampleFrame;
        Decision = "cooldown";
        if (cooldown > 0)
        {
            cooldown--;
            return scale;
        }
        double budget = 1000d / options.TargetFps;
        if (options.AdaptiveBudget) return Adaptive(frame,gpuMs,budget,options.MinimumScale,asset.RenderScale);
        Decision = "hold";
        overBudget = gpuMs > budget ? overBudget + 1 : 0;
        spare = gpuMs < budget * .6 ? spare + 1 : 0;
        if (overBudget < 6 && spare < 90) return scale;

        // A resize rebuilds the scene targets. Change one tier at a time and
        // discard any delayed samples from the previous size.
        ReadOnlySpan<float> tiers = [.5f, 2f/3f, .75f, .85f, 1f];
        float next = scale;
        if (overBudget >= 6)
        {
            for (int i = tiers.Length - 1; i >= 0; i--)
                if (tiers[i] < scale) { next = tiers[i]; break; }
        }
        else
        {
            foreach (float tier in tiers)
                if (tier > scale) { next = tier; break; }
        }
        next = Math.Clamp(next, options.MinimumScale, asset.RenderScale);
        overBudget = spare = 0;
        if (next != scale)
        {
            Decision = next<scale ? "legacy_down" : "legacy_up";
            scale = next;
            lastSample = frame;
            cooldown = 30;
        }
        return scale;
    }

    float Adaptive(int frame,double ms,double budget,float min,float max)
    {
        // Short spikes are common at first visibility. A single outlier
        // must never force a resize, even when the sample window is cold.
        times[cursor] = ms;
        cursor = (cursor+1)%Samples;
        count = Math.Min(count+1,Samples);
        Decision = "warming";
        overBudget = ms>budget*1.15 ? overBudget+1 : 0;
        if (count<12 && overBudget<5) return scale;
        Span<double> sorted = stackalloc double[Samples];
        sorted = sorted[..count];
        ((ReadOnlySpan<double>)times)[..count].CopyTo(sorted);
        sorted.Sort();
        P90 = sorted[(count*9-1)/10];

        bool drop = overBudget>=5 || (count>=12 && P90>budget*.95 && sorted[count*2/3]>budget*.88);
        // Predict the upper cost of the next tier assuming pixel-bound
        // shading. Require sustained room after that increase as well.
        ReadOnlySpan<float> tiers = [.5f,.60f,2f/3f,.70f,.75f,.80f,.85f,.90f,.95f,1];
        float next = drop ? min : max;
        foreach (float tier in tiers)
        {
            if (drop && tier<scale) next = Math.Max(tier,min);
            if (!drop && tier>scale) { next = Math.Min(tier,max); break; }
        }
        Decision = drop ? "floor" : "hold";
        spare = !drop && count==Samples && P90*next*next < budget*.83*scale*scale ? spare+1 : 0;
        if (next==scale || !drop && spare<48) return scale;
        Decision = !drop ? "headroom_up" : overBudget>=5 ? "overload_down" : "p90_down";
        lastSample = frame;
        count = cursor = overBudget = spare = 0;
        cooldown = drop ? 12 : 30;
        return scale = next;
    }
}
