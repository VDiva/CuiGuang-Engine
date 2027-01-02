using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.Intrinsics;
using ICSharpCode.SharpZipLib.Checksum;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

// Decode plain RGBA8 PNGs directly into the final atlas. Leave colour metadata,
// interlacing, palettes, other filters and malformed data to the platform codec.
internal static class AtlasPng
{
    static uint Word(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset));

    public static TextureMap? TryDecode(byte[] bytes, string address)
    {
        if (bytes.Length < 57 || Word(bytes,0) != 0x89504e47 || Word(bytes,4) != 0x0d0a1a0a ||
            Word(bytes,8) != 13 || Word(bytes,12) != 0x49484452 || Word(bytes,24) != 0x08060000 || bytes[28] != 0 ||
            Word(bytes,bytes.Length-12) != 0 || Word(bytes,bytes.Length-8) != 0x49454e44 || Word(bytes,bytes.Length-4) != 0xae426082)
            return null;
        int width = (int)Word(bytes,16), height = (int)Word(bytes,20);
        if (width is < 1 or > 4096 || height is < 1 or > 4096) return null;
        var crc = new Crc32();
        crc.Update(new ArraySegment<byte>(bytes,12,17));
        if (crc.Value != Word(bytes,29)) return null;
        // Accept only IHDR, consecutive IDAT chunks, IEND. Check each CRC
        // before reserving potentially tens of MiB for the output.
        int end = bytes.Length-12;
        for (int chunk=33; chunk<end;)
        {
            if (end-chunk < 12 || Word(bytes,chunk+4) != 0x49444154 || Word(bytes,chunk) > end-chunk-12) return null;
            int length = (int)Word(bytes,chunk);
            crc.Reset();
            crc.Update(new ArraySegment<byte>(bytes,chunk+4,4+length));
            if (crc.Value != Word(bytes,chunk+8+length)) return null;
            chunk += 12+length;
        }
        try
        {
            using var input = new IdatStream(bytes,end);
            using var z = new ZLibStream(input,CompressionMode.Decompress);
            int stride = 4*width;
            Span<byte> line = stackalloc byte[stride+1];
            z.ReadExactly(line);
            if (line[0] is not (0 or 2)) return null;
            byte[] pixels = GC.AllocateUninitializedArray<byte>(stride*height);
            for (int offset=0; offset<pixels.Length; offset+=stride)
            {
                if (offset != 0) z.ReadExactly(line);
                if (line[0] is not (0 or 2)) return null;
                // None and Up operate independently on each channel. Swizzle
                // the residual first so the previous BGRA row is the predictor.
                var previous = line[0] == 2 && offset > 0 ? pixels.AsSpan(offset-stride,stride) : default;
                WriteRow(line[1..], previous, pixels.AsSpan(offset,stride));
            }
            if (z.ReadByte() != -1) return null;
            return new(address,width,height,pixels);
        }
        catch (Exception e) when (e is InvalidDataException or IOException) { return null; }
    }

    static void WriteRow(ReadOnlySpan<byte> rgba, ReadOnlySpan<byte> previous, Span<byte> bgra)
    {
        var swap = Vector128.Create((byte)2,1,0,3,6,5,4,7,10,9,8,11,14,13,12,15);
        int i = 0;
        for (; i<=bgra.Length-16; i+=16)
        {
            var value = Vector128.Shuffle(Vector128.Create<byte>(rgba[i..]),swap);
            if (!previous.IsEmpty) value += Vector128.Create<byte>(previous[i..]);
            value.CopyTo(bgra[i..]);
        }
        for (; i<bgra.Length; i+=4)
        {
            bgra[i] = rgba[i+2];
            bgra[i+1] = rgba[i+1];
            bgra[i+2] = rgba[i];
            bgra[i+3] = rgba[i+3];
            if (!previous.IsEmpty)
                for (int j=i; j<i+4; j++) bgra[j] = unchecked((byte)(bgra[j]+previous[j]));
        }
    }

    // The zlib stream may straddle any number of consecutively stored IDATs.
    // Never concatenate them or copy the full encoded image a second time.
    sealed class IdatStream(byte[] png, int end) : Stream
    {
        int next = 33, position, remaining;
        public override int Read(byte[] buffer,int offset,int count) => Read(buffer.AsSpan(offset,count));
        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty) return 0;
            while (remaining == 0)
            {
                // A completed stream sees the zlib trailer before asking for
                // more input. Otherwise even a missing trailer must fail.
                if (next == end) throw new EndOfStreamException();
                remaining = (int)Word(png,next);
                position = next+8;
                next += remaining+12;
            }
            int count = Math.Min(buffer.Length,remaining);
            png.AsSpan(position,count).CopyTo(buffer);
            position += count;
            remaining -= count;
            return count;
        }
        public override bool CanRead => true;
        public override bool CanWrite => false;
        public override bool CanSeek => false;
        public override void Flush() {}
        public override long Length => throw new NotSupportedException();
        public override long Position {get=>throw new NotSupportedException(); set=>throw new NotSupportedException();}
        public override void SetLength(long value) => throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin) => throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count) => throw new NotSupportedException();
    }
}
