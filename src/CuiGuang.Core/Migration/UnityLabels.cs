using U = UnityEngine;
using TMPro;

namespace CuiGuang.Core;

public static partial class UnityImport
{
    sealed record ImportedFont(string? Family = null, string? File = null, byte[]? Bytes = null);

    static ImportedFont ReadFont(string path, string assets, IReadOnlyDictionary<string,string> index, List<string> notes)
    {
        var name = Path.GetFileName(path);
        string? family = null;
        try
        {
            if (Path.GetExtension(path).Equals(".asset", StringComparison.OrdinalIgnoreCase))
            {
                // A TMP font asset can contain a large atlas. Only its YAML
                // metadata is needed to find the original standalone font.
                using var stream = File.OpenText(ProjectDatabase.Inside(assets, path));
                char[] buffer = new char[32768];
                string header = new(buffer, 0, stream.ReadBlock(buffer));
                string guid = "";
                foreach (var line in header.Split('\n'))
                {
                    int pos = line.IndexOf(':');
                    if (pos < 1) continue;
                    var field = line[..pos].Trim();
                    var value = line[(pos+1)..].Trim();
                    if (field == "m_FamilyName") family = Text(value);
                    if (field == "m_SourceFontFileGUID" && value.Length == 32) guid = value;
                    if (field is "m_SourceFontFile_EditorRef" or "m_SourceFontFile" && guid.Length == 0) guid = Value(value, "guid");
                }
                if (guid.Length == 0 || !index.TryGetValue(guid, out var source) || source.Length == 0)
                {
                    notes.Add($"{name} 未找到 TMP 源字体，将使用系统字体。");
                    return new(family);
                }
                path = source;
            }
            var bytes = UiFontFile.Load(path, assets);
            return new(UiFontFile.ReadFamily(bytes), Path.GetFileName(path), bytes);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            notes.Add($"{name} 未嵌入字体，将使用系统字体。{ex.Message}");
            return new(family);
        }
    }

    static Entry Nested(Entry source, string field)
    {
        var result = new Entry(114, source.Id);
        string key = "  " + field + ":";
        int start = source.Lines.FindIndex(l => l.TrimEnd() == key);
        if (start < 0) return result;
        for (int i = start + 1; i < source.Lines.Count; i++)
        {
            string line = source.Lines[i];
            if (!line.StartsWith("    ", StringComparison.Ordinal)) break;
            int colon = line.IndexOf(':');
            if (colon > 4) result.Data[line[4..colon]] = line[(colon+1)..].Trim();
        }
        return result;
    }

    static HudComponent ImportLabel(Entry c, IReadOnlyDictionary<string,string> index, string assets,
        Dictionary<string,ImportedFont> fonts, List<string> notes)
    {
        static U.Color Ink(Entry entry, string field)
        {
            var rgba = entry.Color(field);
            return new(rgba.X, rgba.Y, rgba.Z, rgba.W);
        }

        bool tmp = c.Data.ContainsKey("m_text");
        var data = tmp ? c : Nested(c, "m_FontData");
        var reference = data.Part(tmp ? "m_fontAsset" : "m_Font", "guid");
        var font = new ImportedFont();
        if (reference.Length > 0 && index.TryGetValue(reference, out var path) && path.Length != 0)
        {
            if (!fonts.TryGetValue(path, out var cached)) fonts[path] = cached = ReadFont(path, assets, index, notes);
            font = cached;
        }
        var style = UiTextStyle.Default with
        {
            FontData = font.Bytes, FontFile = font.File, FontFamily = font.Family ?? UiTextStyle.Default.FontFamily
        };
        float size = Math.Max(1, data.Number(tmp ? "m_fontSize" : "m_FontSize", c.Number("m_FontSize",18)));
        var color = Ink(c, c.Data.ContainsKey("m_fontColor") ? "m_fontColor" : "m_Color");
        if (tmp)
        {
            if (!c.Data.ContainsKey("m_fontColor") && uint.TryParse(Nested(c,"m_fontColor32").Get("rgba"), out var packed))
                color = new U.Color32((byte)packed, (byte)(packed >> 8), (byte)(packed >> 16), (byte)(packed >> 24));
            int alignment = (int)c.Number("m_textAlignment", (int)TextAlignmentOptions.TopLeft);
            int horizontal = (int)c.Number("m_HorizontalAlignment", alignment & 255);
            int vertical = (int)c.Number("m_VerticalAlignment", alignment & 0xff00);
            var flags = (FontStyles)(int)c.Number("m_fontStyle");
            if (c.Number("m_fontWeight") >= 700) flags |= FontStyles.Bold;
            style = TMP_Text.ApplyStyles(style, flags) with
            {
                Alignment = TMP_Text.Align(horizontal, vertical),
                AutoSize = c.Bool("m_enableAutoSizing"),
                MinSize = Math.Max(1, c.Number("m_fontSizeMin", style.MinSize)),
                MaxSize = Math.Max(1, c.Number("m_fontSizeMax", style.MaxSize)),
                WordWrap = c.Bool("m_enableWordWrapping", c.Number("m_TextWrappingMode", 1) is not (0 or 3)),
                Overflow = c.Number("m_overflowMode") == 1 ? UiTextOverflow.Ellipsis : UiTextOverflow.Truncate,
                RichText = c.Bool("m_isRichText", true),
                CharacterSpacing = c.Number("m_characterSpacing"), WordSpacing = c.Number("m_wordSpacing"),
                LineSpacing = c.Number("m_lineSpacing"), ParagraphSpacing = c.Number("m_paragraphSpacing"),
                MaxVisibleCharacters = c.Data.ContainsKey("m_maxVisibleCharacters")
                    ? Math.Max(0, (int)c.Number("m_maxVisibleCharacters")) : int.MaxValue,
                OutlineColor = c.Data.ContainsKey("m_outlineColor") ? Ink(c,"m_outlineColor").Argb() : style.OutlineColor,
                OutlineWidth = Math.Clamp(c.Number("m_outlineWidth"),0,1) * TMP_Text.OutlineScale(size)
            };
            if (c.Bool("m_enableVertexGradient"))
            {
                var gradient = Nested(c, "m_fontColorGradient");
                var top = U.Color.Lerp(Ink(gradient,"topLeft"), Ink(gradient,"topRight"), .5f);
                var bottom = U.Color.Lerp(Ink(gradient,"bottomLeft"), Ink(gradient,"bottomRight"), .5f);
                style = style with { Gradient = true, GradientColor = (color * bottom).Argb() };
                color *= top;
            }
        }
        else
        {
            int flags = (int)data.Number("m_FontStyle");
            style = style with
            {
                Alignment = (UiTextAlignment)Math.Clamp((int)data.Number("m_Alignment"),0,8),
                Bold = (flags & 1) != 0, Italic = (flags & 2) != 0,
                RichText = data.Bool("m_RichText",true), AutoSize = data.Bool("m_BestFit"),
                MinSize = Math.Max(1, data.Number("m_MinSize",style.MinSize)),
                MaxSize = Math.Max(1, data.Number("m_MaxSize",style.MaxSize)),
                WordWrap = data.Number("m_HorizontalOverflow") == 0,
                LineSpacing = (data.Number("m_LineSpacing",1) - 1) * size
            };
        }
        return new HudComponent
        {
            Text = Text(c.Get(tmp ? "m_text" : "m_Text")), FontSize = size, Color = color.Argb(),
            Interactable = c.Bool("m_RaycastTarget",true), Typography = style
        };
    }
}
