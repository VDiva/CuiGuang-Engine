internal static class FrameChecks
{
    // No GPU or image codecs required. Use the same test executable for both versions.
    public static void Compare(string before, string after)
    {
        var paths = Directory.GetFiles(before, "*.bgra");
        if (paths.Length == 0 || paths.Length != Directory.GetFiles(after, "*.bgra").Length)
            throw new InvalidDataException("Capture sets are empty or incomplete");
        int exact = 0, peak = 0;
        long pixels = 0, different = 0, changedAlpha = 0;
        double absolute = 0, squared = 0;
        foreach (var path in paths.Order())
        {
            string name = Path.GetFileName(path);
            byte[] a = File.ReadAllBytes(path), b = File.ReadAllBytes(Path.Combine(after, name));
            if (a.Length != b.Length || a.Length == 0 || a.Length % 4 != 0)
                throw new InvalidDataException(name);
            pixels += a.Length / 4;
            if (a.AsSpan().SequenceEqual(b)) { exact++; continue; }
            int worst = 0, changed = 0;
            for (int i = 0; i < a.Length; i += 4)
            {
                int delta = 0;
                for (int c = 0; c < 3; c++)
                {
                    int value = Math.Abs(a[i + c] - b[i + c]);
                    delta = Math.Max(delta, value);
                    absolute += value;
                    squared += value * value;
                }
                if (a[i + 3] != b[i + 3]) changedAlpha++;
                if (delta > 0) changed++;
                worst = Math.Max(worst, delta);
            }
            peak = Math.Max(peak, worst);
            different += changed;
            Console.WriteLine($"{name} changedPixels={changed} peak={worst}");
        }
        double mean = absolute / (pixels * 3);
        Console.WriteLine($"exact={exact}/{paths.Length} changedPixels={different}/{pixels} peak={peak} " +
            $"meanAbsRGB={mean:F9} rmsRGB={Math.Sqrt(squared / (pixels * 3)):F7} changedAlpha={changedAlpha}");
        if (changedAlpha != 0 || mean > .01 || peak > 3)
            throw new InvalidOperationException("Review captured image differences.");
    }
}
