using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.Runtime;

// A pack is a sequence of independently encrypted records. The directory MAC binds their
// order and membership, while each block can be authenticated without reading the entire file.
// Signed updates reuse these records byte-for-byte. No loose asset or key file is installed.
internal sealed class GameArchive
{
    internal const string FileName = "Game_Data/resources.cgdata";
    const int BlockSize = 256 * 1024, Tag = 16, Prefix = 20, MaxMetadata = 128 * 1024;
    static ReadOnlySpan<byte> Magic => "CGDATA01"u8;
    // Offline players must contain the same key material as the packager. This deters
    // casual extraction only. Update authenticity still comes from the publisher's signature.
    static readonly byte[] PlayerKey = Convert.FromHexString("D36A1C84863DB459F8537A61AE85B7C343999E91463D6DE862895F37F1714B96");
    static readonly byte[] CatalogKey = HMACSHA256.HashData(PlayerKey, "catalog-v1"u8);
    static readonly byte[] IdentityKey = HMACSHA256.HashData(PlayerKey, "update-id-v1"u8);
    static AesGcm Cipher(ReadOnlySpan<byte> salt) =>
        new(HKDF.DeriveKey(HashAlgorithmName.SHA256,PlayerKey,32,salt.ToArray(),"CGDATA01/file"u8.ToArray()),Tag);
    static InvalidDataException Invalid() => new("游戏资源包不完整或已损坏，请重新获取游戏。");

    internal sealed record Metadata(string Path, string Id, string? ScriptType, long Length);
    internal sealed record Record(Metadata File, long Start, long Data, byte[] Salt, byte[] HeaderTag)
    {
        public long End => checked(Data + File.Length + ((File.Length + BlockSize - 1) / BlockSize) * Tag);
    }

    readonly Dictionary<string,Record> files = new(StringComparer.OrdinalIgnoreCase);
    internal readonly string Root, PathOnDisk;
    internal IEnumerable<Record> Records => files.Values;
    internal Record? Find(string name) => files.GetValueOrDefault(name);
    internal Stream Open(Record record) => new BlockStream(PathOnDisk, record);

    internal static string Location(string root) => ProjectDatabase.Inside(root,Path.Combine(root,FileName));
    internal GameArchive(string root)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        PathOnDisk = Location(Root);
        using var stream = File.OpenRead(PathOnDisk);
        using var catalog = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256,CatalogKey);
        try
        {
            Span<byte> header = stackalloc byte[40];
            stream.ReadExactly(header);
            if (!header[..8].SequenceEqual(Magic)) throw Invalid();
            Span<byte> prefix = stackalloc byte[Prefix+Tag];
            Span<byte> nonce = stackalloc byte[12];
            nonce.Clear();
            while (stream.Position < stream.Length)
            {
                long start = stream.Position;
                stream.ReadExactly(prefix);
                int count = BinaryPrimitives.ReadInt32LittleEndian(prefix[16..]);
                if (count is < 1 or > MaxMetadata || count > stream.Length-stream.Position) throw Invalid();
                var encrypted = new byte[count];
                var json = new byte[count];
                stream.ReadExactly(encrypted);
                byte[] salt = prefix[..16].ToArray();
                using (var aes = Cipher(salt))
                    aes.Decrypt(nonce,encrypted,prefix[Prefix..],json,prefix[..Prefix]);
                catalog.AppendData(prefix[Prefix..]);
                var item = JsonSerializer.Deserialize<Metadata>(json) ?? throw Invalid();
                if (item.Length < 0 || item.Length > stream.Length || !Valid(item) ||
                    !files.TryAdd(item.Path,new(item,start,stream.Position,salt,prefix[Prefix..].ToArray()))) throw Invalid();
                long end = files[item.Path].End;
                if (end > stream.Length) throw Invalid();
                stream.Position = end;
            }
            if (!CryptographicOperations.FixedTimeEquals(header[8..],catalog.GetHashAndReset()) ||
                !files.ContainsKey("Game.cgs")) throw Invalid();
        }
        catch (Exception e) when (e is CryptographicException or EndOfStreamException or JsonException or OverflowException)
        { throw Invalid(); }
    }

    static bool Valid(Metadata file)
    {
        if (file.Path is "Game.cgs" or "Game.scene" or "Scripts.dll" or "ProjectSettings/Player.json")
            return file.Id == "" && file.ScriptType == null;
        return !string.IsNullOrEmpty(file.Path) && RuntimeAssets.IsRuntimePath(file.Path) &&
            AssetIndex.KindOf(Path.GetExtension(file.Path)) is { } kind &&
            (kind == typeof(DataAsset)) == !string.IsNullOrWhiteSpace(file.ScriptType) &&
            (file.Id == "" || Guid.TryParseExact(file.Id,"N",out _));
    }

    // This opaque identifier lets a delta match unchanged plaintext against a prior
    // signed release even though every new encrypted record uses fresh randomness.
    internal static string Identity(Metadata file, Stream input)
    {
        using var hash = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256,IdentityKey);
        hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(file));
        hash.AppendData(SHA256.HashData(input));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    internal static IEnumerable<(Metadata File, string Source)> Sources(string snapshot, IEnumerable<AssetIndex.Entry> assets)
    {
        foreach (string name in new[] { "Game.cgs","Game.scene","Scripts.dll","ProjectSettings/Player.json" })
        {
            var path = Path.Combine(snapshot,name);
            if (File.Exists(path)) yield return (new(name,"",null,new FileInfo(path).Length),path);
        }
        foreach (var item in assets.OrderBy(a => a.Relative, StringComparer.Ordinal))
            yield return (new(item.Relative,item.Id,item.ScriptType,new FileInfo(item.FullName).Length),item.FullName);
    }

    internal sealed class Writer : IDisposable
    {
        readonly FileStream output;
        readonly IncrementalHash catalog = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256,CatalogKey);
        internal Writer(string root)
        {
            string path = Location(root);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            output = new FileStream(path,FileMode.CreateNew, FileAccess.Write);
            output.Write(Magic);
            output.Write(new byte[32]);
        }

        internal void Add(Metadata file, Stream input) => Encode(file,input,output,catalog);

        // Install already encrypted records, whether downloaded or reused from the last pack.
        internal void Copy(Stream input, long size)
        {
            if (size <= Prefix+Tag) throw Invalid();
            Span<byte> prefix = stackalloc byte[Prefix+Tag];
            input.ReadExactly(prefix);
            catalog.AppendData(prefix[Prefix..]);
            output.Write(prefix);
            CopyExactly(input,output,size-prefix.Length);
        }

        internal void Finish()
        {
            output.Position = Magic.Length;
            output.Write(catalog.GetHashAndReset());
        }
        public void Dispose() { catalog.Dispose(); output.Dispose(); }
    }

    internal static void CopyExactly(Stream input,Stream output,long size)
    {
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            while (size > 0)
            {
                int count = (int)Math.Min(size,buffer.Length);
                input.ReadExactly(buffer.AsSpan(0,count));
                output.Write(buffer,0,count);
                size -= count;
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal static void Encode(Metadata file, Stream input, Stream output, IncrementalHash? catalog = null)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(file);
        if (!Valid(file) || json.Length > MaxMetadata || file.Length != input.Length) throw Invalid();
        Span<byte> prefix = stackalloc byte[Prefix+Tag];
        RandomNumberGenerator.Fill(prefix[..16]);
        BinaryPrimitives.WriteInt32LittleEndian(prefix[16..],json.Length);
        using var aes = Cipher(prefix[..16]);
        Span<byte> nonce = stackalloc byte[12];
        nonce.Clear(); // zero is reserved for metadata, data blocks start at one
        var encrypted = new byte[Math.Max(json.Length,(int)Math.Min(file.Length,BlockSize))];
        aes.Encrypt(nonce,json,encrypted.AsSpan(0,json.Length),prefix[Prefix..],prefix[..Prefix]);
        catalog?.AppendData(prefix[Prefix..]);
        output.Write(prefix);
        output.Write(encrypted,0,json.Length);
        var plain = new byte[Math.Min(file.Length,BlockSize)];
        Span<byte> tag = stackalloc byte[Tag];
        long block = 0;
        for (long remaining=file.Length; remaining>0; remaining-=BlockSize)
        {
            int count = (int)Math.Min(remaining,BlockSize);
            input.ReadExactly(plain.AsSpan(0,count));
            BinaryPrimitives.WriteInt64LittleEndian(nonce,++block);
            aes.Encrypt(nonce,plain.AsSpan(0,count),encrypted.AsSpan(0,count),tag,prefix[Prefix..]);
            output.Write(encrypted,0,count);
            output.Write(tag);
        }
    }

    // One cursor and one authenticated block per open stream, including for video seeks.
    sealed class BlockStream(string path, Record record) : Stream
    {
        readonly FileStream file = File.OpenRead(path);
        readonly AesGcm aes = Cipher(record.Salt);
        readonly byte[] plain = new byte[Math.Min(record.File.Length,BlockSize)];
        readonly byte[] cipher = new byte[Math.Min(record.File.Length,BlockSize)+Tag];
        long position, loaded = -1;
        bool disposed;
        public override bool CanRead => !disposed;
        public override bool CanSeek => !disposed;
        public override bool CanWrite => false;
        public override long Length => record.File.Length;
        public override long Position { get => position; set => Seek(value,SeekOrigin.Begin); }
        public override long Seek(long offset, SeekOrigin origin)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            long next = checked(offset + (origin switch
            {
                SeekOrigin.Begin => 0, SeekOrigin.Current => position, SeekOrigin.End => Length,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            }));
            if (next < 0) throw new IOException("资源流定位越界。");
            return position = next;
        }

        void Load(long block)
        {
            int size = (int)Math.Min(BlockSize,Length-block*BlockSize);
            file.Position = record.Data + block*(BlockSize+Tag);
            file.ReadExactly(cipher.AsSpan(0,size+Tag));
            Span<byte> nonce = stackalloc byte[12];
            nonce.Clear();
            BinaryPrimitives.WriteInt64LittleEndian(nonce,block+1);
            loaded = -1;
            try { aes.Decrypt(nonce,cipher.AsSpan(0,size),cipher.AsSpan(size,Tag),plain.AsSpan(0,size),record.HeaderTag); }
            catch (CryptographicException) { throw Invalid(); }
            loaded = block;
        }

        public override int Read(byte[] buffer,int offset,int count) => Read(buffer.AsSpan(offset,count));
        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            int done = 0;
            while (position < Length && done < buffer.Length)
            {
                long block = position / BlockSize;
                if (loaded != block) Load(block);
                int offset = (int)(position % BlockSize);
                int count = (int)Math.Min(Length-position,Math.Min(BlockSize-offset,buffer.Length-done));
                plain.AsSpan(offset,count).CopyTo(buffer[done..]);
                position += count;
                done += count;
            }
            return done;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) { disposed = true; file.Dispose(); aes.Dispose(); CryptographicOperations.ZeroMemory(plain); }
            base.Dispose(disposing);
        }
    }
}
