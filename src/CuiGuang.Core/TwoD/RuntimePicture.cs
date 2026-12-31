using System.Runtime.InteropServices;
using CuiGuang.Core;

namespace CuiGuang.Studio2D;

internal sealed partial class Picture
{
    internal void Decode()
    {
        if (string.IsNullOrWhiteSpace(Name) || Png is not { Length: >= 8 and <= 4_194_304 } ||
            !Png.AsSpan(0,8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}))
            throw new InvalidDataException("精灵名称或 PNG 文件无效。");
        var bytes = ImageDecoder.Decode(Png,out Width,out Height,512)
            ?? throw new InvalidDataException("精灵图片无效或尺寸超过 512 像素。");
        Pixels = MemoryMarshal.Cast<byte,int>(bytes).ToArray();
    }
}
