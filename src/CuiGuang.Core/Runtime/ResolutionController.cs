namespace CuiGuang.Core;

// Consume only completed GPU samples. The CPU frame interval includes simulation,
// window scheduling and v-sync waits which lowering the resolution cannot fix.
internal struct ResolutionController
{
    RenderPipelineAsset? pipeline;
    int lastSample, overBudget, spare, cooldown;
    float scale;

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
            overBudget = spare = cooldown = 0;
        }
        if (sampleFrame <= lastSample || !(gpuMs > 0) || !double.IsFinite(gpuMs)) return scale;
        lastSample = sampleFrame;
        if (cooldown > 0)
        {
            cooldown--;
            return scale;
        }
        double budget = 1000d / options.TargetFps;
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
            scale = next;
            lastSample = frame;
            cooldown = 30;
        }
        return scale;
    }
}
