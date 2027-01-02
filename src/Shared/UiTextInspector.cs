using System.IO;
using System.IO.Enumeration;
using System.Reflection;
using System.Text;
using System.Windows.Media;
using CuiGuang.Core;
using CuiGuang.Rendering;

namespace CuiGuang;

// Both inspectors edit the same immutable style. Whitelist individual fields so
// neither the embedded font bytes nor future implementation details become inputs.
internal static class UiTextInspector
{
    internal sealed record Field(string Name, string Caption, string? Header = null)
    {
        internal PropertyInfo Property { get; } = typeof(UiTextStyle).GetProperty(Name)!;
        internal bool Visible(UiTextStyle style) => Name switch
        {
            "MinSize" or "MaxSize" => style.AutoSize,
            "OutlineColor" => style.OutlineWidth > 0,
            "ShadowColor" or "ShadowOffset" or "ShadowSoftness" => style.Shadow,
            "GradientColor" => style.Gradient,
            "GlowColor" => style.GlowWidth > 0,
            _ => true
        };
    }

    public static readonly Field[] Fields =
    [
        new("FontFamily","系统字体","字体与字形"), new("FontFile","项目字体"),
        new("Bold","加粗"), new("Italic","斜体"), new("Underline","下划线"), new("Strikethrough","删除线"),
        new("RichText","富文本"), new("AutoSize","自动字号"), new("MinSize","最小字号"), new("MaxSize","最大字号"),
        new("Alignment","对齐方式","段落与间距"), new("WordWrap","自动换行"), new("Overflow","溢出处理"),
        new("CharacterSpacing","字符间距"), new("WordSpacing","单词间距"), new("LineSpacing","行间距"),
        new("ParagraphSpacing","段落间距"), new("MaxVisibleCharacters","可见字符数"),
        new("Gradient","垂直渐变","文字效果"), new("GradientColor","底部颜色"),
        new("OutlineWidth","描边宽度"), new("OutlineColor","描边颜色"),
        new("Shadow","阴影"), new("ShadowOffset","阴影偏移"), new("ShadowSoftness","阴影柔和度"),
        new("ShadowColor","阴影颜色"), new("GlowWidth","发光宽度"), new("GlowColor","发光颜色")
    ];

    public static string Option(string name) => name switch
    {
        "TopLeft" => "左上", "Top" => "顶部居中", "TopRight" => "右上",
        "Left" => "左侧居中", "Center" => "居中", "Right" => "右侧居中",
        "BottomLeft" => "左下", "Bottom" => "底部居中", "BottomRight" => "右下",
        "Truncate" => "截断", "Ellipsis" => "省略号", _ => name
    };

    public const string FontHint = "选择 Assets 下的 TTF 或 OTF，字体会随场景保存。请确认字体允许嵌入和分发。";
    public const string ColorHint = "颜色支持 #RRGGBB 或 #AARRGGBB。";
    public static readonly Lazy<string[]> Families = new(() => Fonts.SystemFontFamilies.Select(f => f.Source)
        .Where(name => !string.IsNullOrWhiteSpace(name) && name.Length < 32).Distinct(StringComparer.OrdinalIgnoreCase)
        .Order(StringComparer.CurrentCultureIgnoreCase).ToArray());

    public static UiTextStyle Change(UiTextStyle style, Field field, object value)
    {
        if (field.Name == "FontFamily")
        {
            string name = ((string)value).Trim();
            if (name.Length is 0 or >= 32 || name.Any(char.IsControl))
                throw new InvalidDataException("请输入 1 至 31 个字符的字体家族名。");
            return style with { FontFamily=name, FontFile=null, FontData=null };
        }
        if (field.Name == "FontFile") throw new InvalidDataException("请从项目字体列表选择。");
        if (field.Name.EndsWith("Color", StringComparison.Ordinal))
        {
            string hex = ((string)value).Trim().TrimStart('#');
            if (hex.Length is not (3 or 4 or 6 or 8) || !hex.All(char.IsAsciiHexDigit))
                throw new InvalidDataException(ColorHint);
            value = "#" + hex;
        }
        if (field.Name is "OutlineWidth" or "ShadowSoftness" or "GlowWidth" && (float)value < 0 ||
            field.Name == "MaxVisibleCharacters" && (int)value < 0)
            throw new InvalidDataException("宽度、柔和度和可见字符数不能为负数。");
        var next = style with { };
        field.Property.SetValue(next,value);
        if (field.Name is "MinSize" or "MaxSize" && (next.MinSize < 1 || next.MaxSize < next.MinSize))
            throw new InvalidDataException("最小字号至少为 1，且不能超过最大字号。");
        return next;
    }

    static bool FontPath(ReadOnlySpan<char> name)
    {
        var extension = Path.GetExtension(name);
        return extension.Equals(".ttf",StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".otf",StringComparison.OrdinalIgnoreCase);
    }

    public static IEnumerable<string> FontFiles(string root)
    {
        if (string.IsNullOrEmpty(root)) return [];
        try
        {
            string assets = ProjectDatabase.Inside(root,Path.Combine(root,"Assets"));
            var options = new EnumerationOptions { RecurseSubdirectories=true, IgnoreInaccessible=true,
                AttributesToSkip=FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };
            return new FileSystemEnumerable<string>(assets,(ref FileSystemEntry file) =>
                Path.GetRelativePath(assets,file.ToFullPath()).Replace('\\','/'),options)
            {
                ShouldIncludePredicate = static (ref FileSystemEntry file) =>
                    !file.IsDirectory && FontPath(file.FileName) && file.Length is >= 28 and <= UiFontFile.MaxBytes
            }.Order(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    public static UiTextStyle Embed(UiTextStyle style, string root, string? name)
    {
        if (name == null)
            return style with { FontFile=null, FontData=null, FontFamily=UiTextStyle.Default.FontFamily };
        if (string.IsNullOrEmpty(root) || !FontPath(name) || Path.IsPathRooted(name) ||
            name.Split('/','\\').Any(s => s is "" or "." or ".."))
            throw new InvalidDataException("请选择项目 Assets 中的 TTF 或 OTF 字体。");
        string assets = ProjectDatabase.Inside(root, Path.Combine(root,"Assets"));
        string path = Path.Combine(assets,name);
        byte[] bytes = UiFontFile.Load(path,assets);
        var family = SdfFontCache.FamilyName(bytes) ?? throw new InvalidDataException("无法读取此字体，请选择有效的 TTF 或 OTF。");
        return style with { FontFile=Path.GetRelativePath(assets,path).Replace('\\','/'), FontFamily=family, FontData=bytes };
    }

    public static string DecodeText(string text)
    {
        var output = new StringBuilder(text.Length);
        for (int i=0; i<text.Length; i++)
        {
            if (text[i] == '\\' && i+1 < text.Length && text[i+1] is '\\' or 'n')
                output.Append(text[++i] == 'n' ? '\n' : '\\');
            else output.Append(text[i]);
        }
        return output.ToString().ReplaceLineEndings("\n");
    }
}
