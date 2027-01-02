using System.IO.Enumeration;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

/// <summary>Embed a validated local image using the same file formats and limits as UI import.</summary>
public static class UiPictureAsset
{
    const int MaxBytes = 4 * 1024 * 1024;
    static bool Supported(ReadOnlySpan<char> path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".png",StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".jpg",StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".jpeg",StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".bmp",StringComparison.OrdinalIgnoreCase);
    }

    public static List<string> Names(string projectRoot)
    {
        if (string.IsNullOrEmpty(projectRoot)) return [];
        try
        {
            var assets = ProjectDatabase.Inside(projectRoot,Path.Combine(projectRoot,"Assets"));
            var options = new EnumerationOptions { RecurseSubdirectories=true, IgnoreInaccessible=true,
                AttributesToSkip=FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };
            // Embedded UI pictures use their own size and visibility rules.
            // Reject unrelated entries before materializing a path or FileInfo.
            var files = new FileSystemEnumerable<string>(assets,(ref FileSystemEntry entry) =>
                Path.GetRelativePath(assets,entry.ToFullPath()).Replace('\\','/'),options)
            {
                ShouldIncludePredicate = static (ref FileSystemEntry entry) =>
                    !entry.IsDirectory && Supported(entry.FileName) && entry.Length is > 0 and <= MaxBytes
            };
            return files.Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    public static void Assign(UiWidget widget, string projectRoot, string? name)
    {
        if (widget.Kind is not (UiKind.Image or UiKind.RawImage)) throw new InvalidDataException("请选择图像组件。");
        if (name == null) { widget.Picture = null; widget.PictureName = null; return; }
        if (string.IsNullOrEmpty(projectRoot) || !Supported(name) || Path.IsPathRooted(name) ||
            name.Split('/','\\').Any(part => part is "." or ".." or ""))
            throw new InvalidDataException("请选择项目 Assets 中的 PNG、JPEG 或 BMP。");
        var assets = ProjectDatabase.Inside(projectRoot, Path.Combine(projectRoot,"Assets"));
        string path = ProjectDatabase.Inside(assets, Path.Combine(assets,name));
        AssignFile(widget,path);
        widget.PictureName = Path.GetRelativePath(assets,path).Replace('\\','/');
    }

    /// <summary>For a standalone scene, embed the file selected by the native file picker.</summary>
    public static void AssignFile(UiWidget widget, string path)
    {
        if (widget.Kind is not (UiKind.Image or UiKind.RawImage) || !Supported(path))
            throw new InvalidDataException("请选择 PNG、JPEG 或 BMP 图像。");
        using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > MaxBytes) throw new InvalidDataException("图片大小须在 4 MiB 以内。");
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        if (ImageDecoder.Decode(bytes,out _,out _) == null) throw new InvalidDataException("请选择有效图片，宽高各不超过 4096 像素。");
        widget.Picture = bytes;
        widget.PictureName = null;
    }
}
