using System.Globalization;
using System.Text;
using C = CuiGuang.Core;
using U = UnityEngine;

namespace UnityEngine
{
    public enum FontStyle { Normal, Bold, Italic, BoldAndItalic }
    public enum TextAnchor { UpperLeft, UpperCenter, UpperRight, MiddleLeft, MiddleCenter, MiddleRight, LowerLeft, LowerCenter, LowerRight }
    public enum HorizontalWrapMode { Wrap, Overflow }

    public sealed class Font(string name) : Object
    {
        public string name { get; } = name;
        internal string? File;
        internal byte[]? Data;
        public static Font CreateDynamicFontFromOSFont(string fontname, int size) => new(fontname);
    }
}

namespace UnityEngine.UI
{
    // Old games can put a HUD label on a moving 3D object. Keep the original
    // transform until a script explicitly requests its UI layout.
    public class Text : Behaviour
    {
        internal C.HudComponent Label => (C.HudComponent)Backing!;
        internal C.UiTextStyle Style { get => Label.TextStyle(); set => Label.Typography = value; }
        public RectTransform rectTransform => transform as RectTransform ?? gameObject.AddComponent<RectTransform>();
        public string text { get => Label.Text; set => Label.Text = value ?? ""; }
        public int fontSize { get => (int)Label.FontSize; set => Label.FontSize = Math.Max(1, value); }
        public Color color { get => Color.FromArgb(Label.Color); set => Label.Color = value.Argb(); }
        public bool raycastTarget { get => Label.Interactable; set => Label.Interactable = value; }
        public Font font
        {
            get => new(Style.FontFamily) { File = Style.FontFile, Data = Style.FontData };
            set => Style = Style with { FontFamily = value?.name ?? C.UiTextStyle.Default.FontFamily,
                FontFile = value?.File, FontData = value?.Data };
        }
        public FontStyle fontStyle
        {
            get => (Style.Bold ? FontStyle.Bold : 0) | (Style.Italic ? FontStyle.Italic : 0);
            set => Style = Style with { Bold = (value & FontStyle.Bold) != 0, Italic = (value & FontStyle.Italic) != 0 };
        }
        public TextAnchor alignment
        {
            get => (TextAnchor)Style.Alignment;
            set => Style = Style with { Alignment = (C.UiTextAlignment)value };
        }
        public bool supportRichText { get => Style.RichText; set => Style = Style with { RichText = value }; }
        public bool resizeTextForBestFit { get => Style.AutoSize; set => Style = Style with { AutoSize = value }; }
        public int resizeTextMinSize { get => (int)Style.MinSize; set => Style = Style with { MinSize = Math.Max(1,value) }; }
        public int resizeTextMaxSize { get => (int)Style.MaxSize; set => Style = Style with { MaxSize = Math.Max(1,value) }; }
        public float lineSpacing
        {
            get => 1 + Style.LineSpacing / Math.Max(1, Label.FontSize);
            set => Style = Style with { LineSpacing = (value - 1) * Label.FontSize };
        }
        public HorizontalWrapMode horizontalOverflow
        {
            get => Style.WordWrap ? HorizontalWrapMode.Wrap : HorizontalWrapMode.Overflow;
            set => Style = Style with { WordWrap = value == HorizontalWrapMode.Wrap };
        }
    }
}

namespace TMPro
{
    [Flags]
    public enum FontStyles { Normal = 0, Bold = 1, Italic = 2, Underline = 4, Strikethrough = 64 }
    public enum HorizontalAlignmentOptions { Left = 1, Center = 2, Right = 4 }
    public enum VerticalAlignmentOptions { Top = 256, Middle = 512, Bottom = 1024 }
    public enum TextAlignmentOptions
    {
        TopLeft = 257, Top = 258, TopRight = 260,
        Left = 513, Center = 514, Right = 516,
        BottomLeft = 1025, Bottom = 1026, BottomRight = 1028
    }
    public enum TextOverflowModes { Overflow = 0, Ellipsis = 1, Truncate = 3 }

    public struct VertexGradient(U.Color topLeft, U.Color topRight, U.Color bottomLeft, U.Color bottomRight)
    {
        public U.Color topLeft = topLeft, topRight = topRight, bottomLeft = bottomLeft, bottomRight = bottomRight;
        public VertexGradient(U.Color color) : this(color, color, color, color) { }
    }

    public sealed class TMP_FontAsset : U.Object
    {
        public U.Font sourceFontFile { get; }
        public string name => sourceFontFile.name;
        TMP_FontAsset(U.Font font) => sourceFontFile = font;
        public static TMP_FontAsset CreateFontAsset(U.Font font) => new(font);
    }

    [U.RequireComponent(typeof(U.RectTransform))]
    public class TMP_Text : UnityEngine.UI.Text
    {
        public new TMP_FontAsset font
        {
            get => TMP_FontAsset.CreateFontAsset(base.font);
            set => base.font = value?.sourceFontFile ?? new U.Font(C.UiTextStyle.Default.FontFamily);
        }
        public new float fontSize
        {
            get => Label.FontSize;
            set => Label.FontSize = Math.Max(1, value);
        }
        public new FontStyles fontStyle
        {
            get => (FontStyles)base.fontStyle | (Style.Underline ? FontStyles.Underline : 0) |
                (Style.Strikethrough ? FontStyles.Strikethrough : 0);
            set => Style = ApplyStyles(Style, value);
        }
        internal static C.UiTextStyle ApplyStyles(C.UiTextStyle style, FontStyles flags) => style with
        {
            Bold = (flags & FontStyles.Bold) != 0, Italic = (flags & FontStyles.Italic) != 0,
            Underline = (flags & FontStyles.Underline) != 0, Strikethrough = (flags & FontStyles.Strikethrough) != 0
        };
        internal static C.UiTextAlignment Align(int horizontal, int vertical)
        {
            int x = horizontal switch { 2 or 32 => 1, 4 => 2, _ => 0 };
            int y = vertical switch { 512 or 4096 => 1, 1024 or 2048 => 2, _ => 0 };
            return (C.UiTextAlignment)(y * 3 + x);
        }
        public HorizontalAlignmentOptions horizontalAlignment
        {
            get => (HorizontalAlignmentOptions)(1 << ((int)Style.Alignment % 3));
            set => Style = Style with { Alignment = Align((int)value, (int)verticalAlignment) };
        }
        public VerticalAlignmentOptions verticalAlignment
        {
            get => (VerticalAlignmentOptions)(256 << ((int)Style.Alignment / 3));
            set => Style = Style with { Alignment = Align((int)horizontalAlignment, (int)value) };
        }
        public new TextAlignmentOptions alignment
        {
            get => (TextAlignmentOptions)((int)horizontalAlignment | (int)verticalAlignment);
            set => Style = Style with { Alignment = Align((int)value & 255, (int)value & 0xff00) };
        }
        public TextOverflowModes overflowMode
        {
            get => Style.Overflow == C.UiTextOverflow.Ellipsis ? TextOverflowModes.Ellipsis : TextOverflowModes.Truncate;
            set => Style = Style with { Overflow = value == TextOverflowModes.Ellipsis ? C.UiTextOverflow.Ellipsis : C.UiTextOverflow.Truncate };
        }
        public bool richText { get => Style.RichText; set => Style = Style with { RichText = value }; }
        public bool enableWordWrapping { get => Style.WordWrap; set => Style = Style with { WordWrap = value }; }
        public bool enableAutoSizing { get => Style.AutoSize; set => Style = Style with { AutoSize = value }; }
        public float fontSizeMin { get => Style.MinSize; set => Style = Style with { MinSize = Math.Max(1,value) }; }
        public float fontSizeMax { get => Style.MaxSize; set => Style = Style with { MaxSize = Math.Max(1,value) }; }
        public float characterSpacing { get => Style.CharacterSpacing; set => Style = Style with { CharacterSpacing = value }; }
        public float wordSpacing { get => Style.WordSpacing; set => Style = Style with { WordSpacing = value }; }
        public new float lineSpacing { get => Style.LineSpacing; set => Style = Style with { LineSpacing = value }; }
        public float paragraphSpacing { get => Style.ParagraphSpacing; set => Style = Style with { ParagraphSpacing = value }; }
        public int maxVisibleCharacters
        {
            get => Style.MaxVisibleCharacters;
            set => Style = Style with { MaxVisibleCharacters = Math.Max(0, value) };
        }
        public U.Color32 faceColor { get => color; set => color = value; }
        public float alpha { get => color.a; set { var c = color; c.a = value; color = c; } }
        public U.Color32 outlineColor
        {
            get => U.Color.FromArgb(Style.OutlineColor);
            set => Style = Style with { OutlineColor = ((U.Color)value).Argb() };
        }
        // Approximate TMP's normalized material outline in canvas units.
        internal static float OutlineScale(float size) => Math.Max(1, size * .1f);
        public float outlineWidth
        {
            get => Style.OutlineWidth / OutlineScale(fontSize);
            set => Style = Style with { OutlineWidth = U.Mathf.Clamp01(value) * OutlineScale(fontSize) };
        }
        public bool enableVertexGradient { get => Style.Gradient; set => Style = Style with { Gradient = value }; }
        public VertexGradient colorGradient
        {
            get
            {
                var bottom = U.Color.FromArgb(Style.GradientColor);
                return new(color, color, bottom, bottom);
            }
            set
            {
                color = U.Color.Lerp(value.topLeft, value.topRight, .5f);
                Style = Style with { GradientColor = U.Color.Lerp(value.bottomLeft, value.bottomRight, .5f).Argb() };
            }
        }
        public string GetParsedText() => C.UiRichText.PlainText(text, richText);
        public void SetText(string value) => text = value;
        public void SetText(string format, params float[] values) =>
            text = string.Format(CultureInfo.InvariantCulture, format, values.Cast<object>().ToArray());
        public void SetText(StringBuilder value) => text = value.ToString();
        public void SetCharArray(char[] sourceText, int start, int length) => text = new string(sourceText, start, length);
    }

    public sealed class TextMeshProUGUI : TMP_Text;
}
