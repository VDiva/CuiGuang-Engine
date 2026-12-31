using ICSharpCode.SharpZipLib.Zip;

namespace CuiGuang.Runtime;

// Each stream owns a separate archive. Its cursor is always relative to the
// entry, including when SharpZipLib's stored stream reports an absolute seek.
internal sealed class AssetPackStream(ZipFile archive, int index, long length) : Stream
{
    Stream input = archive.GetInputStream(index);
    long position;
    byte[]? skip;
    bool disposed;

    public override bool CanRead => !disposed;
    public override bool CanSeek => !disposed;
    public override bool CanWrite => false;
    public override long Length
    {
        get { ObjectDisposedException.ThrowIf(disposed, this); return length; }
    }
    public override long Position
    {
        get { ObjectDisposedException.ThrowIf(disposed, this); return position; }
        set => Seek(value, SeekOrigin.Begin);
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateBufferArguments(buffer, offset, count);
        if (count == 0 || position == length) return 0;
        int read = input.Read(buffer, offset, (int)Math.Min(count, length - position));
        if (read == 0) throw new EndOfStreamException("资源包条目提前结束。");
        position += read;
        return read;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        long start = origin switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => position,
            SeekOrigin.End => length,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        if (offset < -start || offset > length - start) throw new IOException("定位超出资源条目范围。");
        long target = start + offset;
        if (input.CanSeek)
        {
            input.Seek(target, SeekOrigin.Begin);
            position = target;
        }
        else
        {
            // Legacy Deflate entries can only advance through the decoder.
            if (target < position)
            {
                input.Dispose();
                input = archive.GetInputStream(index);
                position = 0;
            }
            while (position < target)
            {
                skip ??= new byte[32768];
                ReadExactly(skip, 0, (int)Math.Min(skip.Length, target - position));
            }
        }
        return position;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            try { input.Dispose(); }
            finally { archive.Close(); }
        }
        base.Dispose(disposing);
    }
}
