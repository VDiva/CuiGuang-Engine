using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace CuiGuang.Runtime;

/// <summary>Encrypted ZIP for the WebAssembly player. The offline player carries the key material.</summary>
public static class PortablePackage
{
    static ReadOnlySpan<byte> Magic => "CGWEB001"u8;
    const int HeaderSize = 8 + 16, ChunkSize = 1024 * 1024, TagSize = 16;

    internal static byte[] DeriveKey(ReadOnlySpan<byte> header)
    {
        if (header.Length < HeaderSize || !header.StartsWith(Magic))
            throw new InvalidDataException("游戏数据包缺失、损坏或版本不受支持。");
        var key = new byte[32];
        HKDF.DeriveKey(HashAlgorithmName.SHA256,
            Convert.FromHexString("134B0BAADD1769808E7798B820798D9DDC54AD6E38B1A7CAE2BCEA788AA1A1C9"),
            key, header[Magic.Length..HeaderSize], Magic);
        return key;
    }

    // Each package uses a fresh salt and key. Authenticate chunk order and the end of the stream
    // so even removing a whole final chunk fails verification.
    static byte[] Nonce(int index, bool last)
    {
        byte[] nonce = new byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(nonce, index);
        nonce[4] = last ? (byte)1 : (byte)0;
        return nonce;
    }

    internal static IEnumerable<(Range Bytes, byte[] Nonce)> Chunks(int length)
    {
        int index = 0, start = HeaderSize;
        do
        {
            int size = Math.Min(ChunkSize + TagSize, length - start);
            if (size <= TagSize) throw new InvalidDataException("游戏数据包不完整。");
            int end = start + size;
            yield return (start..end, Nonce(index++, end == length));
            start = end;
        } while (start < length);
    }

    public static void Write(string dataDirectory, string outputFile)
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        Magic.CopyTo(header);
        RandomNumberGenerator.Fill(header[Magic.Length..]);
        using var file = new FileStream(outputFile, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(header);
        using var aes = new AesGcm(DeriveKey(header), TagSize);
        using var output = new PackageWriter(file, aes);
        ZipFile.CreateFromDirectory(dataDirectory, output, CompressionLevel.Fastest, false);
        output.Seal(true);
    }

    /// <summary>Read back the exported archive for the editor's build report.</summary>
    public static Stream Read(string file)
    {
        byte[] package = File.ReadAllBytes(file);
        using var aes = new AesGcm(DeriveKey(package), TagSize);
        var buffer = new byte[Math.Min(ChunkSize, package.Length)];
        int position = 0;
        foreach (var (range, nonce) in Chunks(package.Length))
        {
            var chunk = package.AsSpan(range);
            var plain = buffer.AsSpan(0, chunk.Length - TagSize);
            try { aes.Decrypt(nonce, chunk[..^TagSize], chunk[^TagSize..], plain); }
            catch (AuthenticationTagMismatchException e) { throw new InvalidDataException("游戏数据包校验失败。", e); }
            plain.CopyTo(package.AsSpan(position));
            position += plain.Length;
        }
        return new MemoryStream(package, 0, position, writable: false);
    }

    // Compress directly into the encrypted file without writing a separate ZIP to disk.
    sealed class PackageWriter(FileStream file, AesGcm aes) : Stream
    {
        readonly byte[] plain = new byte[ChunkSize], block = new byte[ChunkSize + TagSize];
        int index, count;

        public void Seal(bool last)
        {
            if (file.Position + count + TagSize > Array.MaxLength)
                throw new InvalidDataException("便携游戏数据包超过浏览器播放器的单个数组大小限制。");
            aes.Encrypt(Nonce(index++, last), plain.AsSpan(0, count), block.AsSpan(0, count), block.AsSpan(count, TagSize));
            file.Write(block, 0, count + TagSize);
            count = 0;
        }

        public override void Write(ReadOnlySpan<byte> bytes)
        {
            while (!bytes.IsEmpty)
            {
                if (count == ChunkSize) Seal(false);
                int part = Math.Min(bytes.Length, ChunkSize - count);
                bytes[..part].CopyTo(plain.AsSpan(count));
                count += part;
                bytes = bytes[part..];
            }
        }
        public override void Write(byte[] buffer, int offset, int length) => Write(buffer.AsSpan(offset, length));
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override bool CanRead => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => file.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
