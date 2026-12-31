using System.IO.Compression;
using CuiGuang.Runtime;

static class AssetPackChecks
{
    public static async Task Run(string folder, Action<bool,string> check)
    {
        const string key = "Assets/视频/片头.MP4";
        string file = Path.Combine(folder, "video.bin");
        string current = Path.Combine(folder, "video.cgpack");
        string legacy = Path.Combine(folder, "legacy.cgpack");
        var data = new byte[256 * 1024 + 91];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(i % 251);
        File.WriteAllBytes(file, data);
        await AssetPack.BuildAsync(current, new Dictionary<string,string> { [key] = file, ["after.bin"] = file });
        using (var zip = ZipFile.OpenRead(current))
            check(zip.GetEntry(key)!.CompressedLength == data.Length && zip.GetEntry("after.bin")!.CompressedLength < data.Length,
                "video stored for direct seeks while ordinary entries retain compression");
        using (var zip = ZipFile.Open(legacy, ZipArchiveMode.Create))
        using (var output = zip.CreateEntry(key, CompressionLevel.Fastest).Open())
            output.Write(data);
        File.Delete(file);

        foreach (string path in new[] { current, legacy })
        {
            string name = Path.GetFileName(path);
            var pack = new AssetPack(path);
            using (var first = pack.OpenStream(key))
            {
                using var second = pack.OpenStream(key);
                check(first.CanRead && first.CanSeek && !first.CanWrite && first.Length == data.Length &&
                    first.Seek(195000, SeekOrigin.Begin) == 195000 && first.ReadByte() == data[195000] &&
                    second.Position == 0 && second.ReadByte() == data[0], name + " independent readers");
                first.Position = 87;
                var buffer = new byte[37];
                await first.ReadExactlyAsync(buffer);
                check(buffer.SequenceEqual(data[87..124]) && first.Seek(-1, SeekOrigin.Current) == 123 &&
                    first.ReadByte() == data[123], name + " backward drag and relative seek");
                check(first.Seek(-5, SeekOrigin.End) == data.Length - 5 && first.Read(buffer, 2, 20) == 5 &&
                    buffer[2..7].SequenceEqual(data[^5..]) && first.ReadByte() == -1 &&
                    first.Seek(0, SeekOrigin.End) == data.Length, name + " bounded read at EOF");
                try { first.Seek(long.MaxValue, SeekOrigin.Current); throw new Exception("accepted overflow"); }
                catch (IOException) { }
                try { first.Seek(-1, SeekOrigin.Begin); throw new Exception("accepted negative offset"); }
                catch (IOException) { }
                first.Dispose();
                check(!first.CanRead && second.ReadByte() == data[1], name + " independent disposal");
            }
            try { using var bad = pack.OpenStream("../bad"); throw new Exception("accepted invalid entry"); }
            catch (InvalidDataException) { }
            try { using var missing = pack.OpenStream("missing"); throw new Exception("accepted missing entry"); }
            catch (FileNotFoundException) { }
            using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            check(exclusive.Length > 0, name + " all streams released");
        }
    }
}
