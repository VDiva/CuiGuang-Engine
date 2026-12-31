using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

static class TextLayoutChecks
{
    public static void Run()
    {
        static void Check(bool ok,string reason)
        {
            if (!ok) throw new Exception(reason);
            Console.WriteLine("PASS  " + reason);
        }

        using var fonts = new SdfFontCache();
        var basic = new UiTextStyle { Alignment=UiTextAlignment.TopLeft };
        UiTextLayout Layout(string text,float w=500,float h=250,UiTextStyle? style=null) =>
            new(fonts,new(text,style ?? basic,"#FFFFFF",28,w,h));
        var rich = "<B>A<i>B</i>C</B><br/><color=#ff003380>中</color><noparse><u>字</u></noparse>";
        var runs = UiRichText.Parse(rich,basic).ToArray();
        Check(runs[1].Style is { Bold:true,Italic:true } && runs[2].Style is { Bold:true,Italic:false } &&
            runs[4].Style.Color == UiRichText.SceneColor("#80FF0033") &&
            UiRichText.PlainText(rich) == "ABC\n中<u>字</u>" && UiRichText.PlainText(rich,false) == rich &&
            UiRichText.PlainText("<x>3 < 4</x>") == "<x>3 < 4</x>", "rich text scopes, color byte order, literal markup and line breaks");

        var paragraph = Layout("一二三四",60);
        var latin = Layout("two words",Layout("words").PreferredSize.X+2);
        Check(paragraph.LineCount == 2 && !paragraph.Overflowed && latin.LineCount == 2 &&
            !latin.Overflowed && Layout("a\r\n\r\nb").LineCount == 3,"CJK wrapping, Latin word boundaries and empty paragraphs");
        var spaced = Layout("a b\nc",style:basic with { CharacterSpacing=3,WordSpacing=2,LineSpacing=5,ParagraphSpacing=6 });
        Check(Vector2.Distance(spaced.PreferredSize-Layout("a b\nc").PreferredSize,new(8,11)) < .01f,
            "character, word, line and paragraph gaps in canvas units");
        var fit = basic with { AutoSize=true,MinSize=10,MaxSize=90,WordWrap=false };
        var fitted = Layout("深空回响",130,80,fit);
        Check(!fitted.Overflowed && fitted.FontSize is > 10 and < 90 && fitted.PreferredSize.X is > 129 and <= 130 &&
            Layout("深空回响",12,80,fit) is { Overflowed:true, FontSize:10 } &&
            Layout("X",600,600,fit).FontSize == 90,"auto sizing fits width, respects minimum and uses maximum when possible");

        var single = basic with { WordWrap=false,Overflow=UiTextOverflow.Ellipsis };
        var dots = fonts.GetFont(basic.FontFamily,null,false,false).GetGlyph("…");
        Check(Layout("ABCDEFGHI",70,70,single).Quads[^1].Glyph.Pixels == dots.Pixels &&
            Layout("A\nB\nC",100,49,single).Quads[^1].Glyph.Pixels == dots.Pixels &&
            Layout("ABCDEFGHI",70,70,single with { Overflow=UiTextOverflow.Truncate }).Quads[^1].Glyph.Pixels != dots.Pixels,
            "ellipsis for horizontal and vertical overflow, separate hard clipping");
        var center = basic with { Alignment=UiTextAlignment.Center };
        var sample = "<b>e\u0301</b>中";
        var full = Layout(sample,style:center);
        var reveal = Layout(sample,style:center with { MaxVisibleCharacters=1 });
        Check(full.Quads.Count == 2 && reveal.Quads.Single() == full.Quads[0] && full.PreferredSize == reveal.PreferredSize,
            "typewriter reveal respects grapheme clusters without re-centering");
        var corner = Layout(sample,style:basic with { Alignment=UiTextAlignment.BottomRight });
        var delta = corner.Quads[0].Box - Layout(sample).Quads[0].Box;
        Check(Vector2.Distance(new(delta.X,delta.Y),new Vector2(500,250)-corner.PreferredSize) < .01f,
            "bottom-right placement uses both layout dimensions");
        var effects = Layout("<mark=#ffaa0044><s><u><size=150%>A</size></u></s></mark>B",
            style:basic with { GlowWidth=4, OutlineWidth=2, Shadow=true });
        Check(effects.Quads.Count == 11 && effects.Quads.Count(q=>q.Scale==0) == 3 &&
            effects.Quads[1].Scale > effects.Quads[2].Scale && effects.Quads[3].Softness == 4,
            "highlight, underline, strike, scale, shadow, glow and outline layers");

        var measure = UiLayout.MeasureText ?? throw new Exception("missing text measurement");
        var scene = new Scene();
        var label = SceneObjectFactory.Create(scene,"tmpText");
        var caption = label.Get<HudComponent>()!;
        caption.Text = "<b>第一行</b><br><size=125%>第二行内容</size>\nA V";
        caption.FontSize = 28;
        caption.Typography = basic with { CharacterSpacing=.7f, LineSpacing=3, ParagraphSpacing=4 };
        var natural = measure(caption,float.PositiveInfinity);
        var wrapped = measure(caption,84);
        Check(natural == Layout(caption.Text,2000,2000,caption.Typography).PreferredSize &&
            wrapped == Layout(caption.Text,84,2000,caption.Typography).PreferredSize && wrapped.Y > natural.Y,
            "preferred text size matches rich SDF runs, manual lines and constrained wrapping");
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i=0;i<64;i++)
        {
            measure(caption,float.PositiveInfinity);
            measure(caption,84);
        }
        Check(GC.GetAllocatedBytesForCurrentThread()-start < 4096,"layout reuses both text measurements");

        label.Get<RectTransformComponent>()!.SizeDelta = new(84,10);
        label.Add(new UiControllerComponent { Kind=UiControllerKind.ContentSizeFitter,
            HorizontalFit=UiFitMode.Unconstrained, VerticalFit=UiFitMode.PreferredSize });
        UiLayout.Rebuild(scene,800,600);
        Check(UiLayout.TryResolve(label,800,600,out var box) && box.Width==84 && Math.Abs(box.Height-wrapped.Y)<1,
            "fixed-width fitter adopts the rendered multiline height");
        caption.Text = "AV";
        caption.Typography = fit;
        Check(measure(caption,84) == Layout("AV",84,2000,fit).PreferredSize,
            "changed text and auto-size settings invalidate cached measurements");
        var button = new HudComponent { Kind=HudKind.Button, Text="A <i>button</i>", FontSize=28 };
        Check(measure(button,24) == Layout(button.Text,24,2000,UiTextStyle.Button).PreferredSize,
            "button caption measures without control padding or implicit wrapping");
    }
}
