using CuiGuang.Core;
using CuiGuang.Editor;
using TMPro;
using U = UnityEngine;

static class LabelChecks
{
    static void Require(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    public static void Run(string temp)
    {
        var dir = Directory.CreateDirectory(Path.Combine(temp,"Typography","Assets")).FullName;
        string path = Path.Combine(dir,"Labels.unity");
        File.WriteAllText(path, """
            %YAML 1.1
            --- !u!1 &1
            GameObject:
              m_Name: Title
            --- !u!224 &2
            RectTransform:
              m_GameObject: {fileID: 1}
            --- !u!114 &3
            MonoBehaviour:
              m_GameObject: {fileID: 1}
              m_text: '<b>Title</b> <color=#ff0000>42</color>'
              m_fontAsset: {fileID: 11400000, guid: aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa}
              m_fontSize: 25.5
              m_fontStyle: 71
              m_enableAutoSizing: 1
              m_fontSizeMin: 8
              m_fontSizeMax: 36
              m_HorizontalAlignment: 4
              m_VerticalAlignment: 512
              m_textAlignment: 65535
              m_characterSpacing: 1.5
              m_wordSpacing: 3
              m_lineSpacing: -1
              m_paragraphSpacing: 6
              m_fontColor: {r: 1, g: 1, b: 1, a: 0.5}
              m_enableVertexGradient: 1
              m_fontColorGradient:
                topLeft: {r: 1, g: 1, b: 1, a: 1}
                topRight: {r: 1, g: 1, b: 1, a: 1}
                bottomLeft: {r: 0, g: 1, b: 1, a: 1}
                bottomRight: {r: 0, g: 1, b: 1, a: 1}
              m_isRichText: 1
              m_enableWordWrapping: 0
              m_overflowMode: 1
            --- !u!1 &10
            GameObject:
              m_Name: Legacy
            --- !u!224 &11
            RectTransform:
              m_GameObject: {fileID: 10}
            --- !u!114 &12
            MonoBehaviour:
              m_GameObject: {fileID: 10}
              m_FontData:
                m_FontSize: 16
                m_FontStyle: 3
                m_BestFit: 1
                m_MinSize: 8
                m_MaxSize: 22
                m_Alignment: 7
                m_RichText: 0
                m_LineSpacing: 1.5
                m_HorizontalOverflow: 1
              m_Text: '<b>literal</b>'
            """);
        string asset = Path.Combine(dir,"Heading.asset");
        File.WriteAllText(asset, """
            MonoBehaviour:
              m_SourceFontFileGUID: bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb
              m_FaceInfo:
                m_FamilyName: Test Family
            """);
        var index = new Dictionary<string,string> { [new string('a',32)] = asset };
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf");
        if (File.Exists(installed))
        {
            var font = Path.Combine(dir,"Heading.ttf");
            File.Copy(installed, font);
            index[new string('b',32)] = font;
            try { UiFontFile.Load(installed, dir); throw new Exception("font escaped asset root"); }
            catch (IOException) { }
        }
        Require(UiFontFile.ReadFamily([0,1,0,0]) == null, "malformed sfnt accepted");
        var imported = UnityImport.Read(path, index).Scene;
        var saved = Path.Combine(dir, "Labels.cgs");
        SceneFile.Save(imported, saved);
        var scene = SceneFile.Load(saved);
        var owner = scene.Objects.Single(o => o.Name == "Title");
        var label = owner.Get<HudComponent>()!;
        Require(label.Typography is { FontFamily: "Arial", FontData.Length: > 0, FontFile: "Heading.ttf" } ||
            !File.Exists(installed) && label.Typography?.FontFamily == "Test Family", "TMP source font resolution");
        Require(label is { FontSize:25.5f, Color:"#80FFFFFF", Typography:
            { AutoSize:true, MinSize:8, MaxSize:36, Bold:true, Italic:true, Underline:true, Strikethrough:true,
              Gradient:true, GradientColor:"#8000FFFF", RichText:true, WordWrap:false, Alignment:UiTextAlignment.Right,
              Overflow:UiTextOverflow.Ellipsis, CharacterSpacing:1.5f, WordSpacing:3, LineSpacing:-1, ParagraphSpacing:6 } },
            "TMP style import and save");
        var legacy = U.GameObject.Wrap(scene.Objects.Single(o => o.Name=="Legacy")).GetComponent<U.UI.Text>()!;
        Require(!legacy.supportRichText && legacy.resizeTextForBestFit && legacy.resizeTextMaxSize == 22 &&
            legacy.fontStyle == U.FontStyle.BoldAndItalic && legacy.alignment == U.TextAnchor.LowerCenter &&
            legacy.lineSpacing == 1.5f && legacy.horizontalOverflow == U.HorizontalWrapMode.Overflow, "legacy Text font data");
        var view = U.GameObject.Wrap(owner).GetComponent<TextMeshProUGUI>()!;
        Require(U.ColorUtility.TryParseHtmlString("#10203080", out var tint) &&
            U.ColorUtility.ToHtmlStringRGBA(tint) == "10203080", "HTML alpha is last");
        Require(view.GetParsedText()=="Title 42" && view.alignment == TextAlignmentOptions.Right &&
            view.fontStyle.HasFlag(FontStyles.Strikethrough), "parsed label and shared TMP view");
        string probe = Path.Combine(dir,"LabelProbe.cs");
        File.WriteAllText(probe,"""
            using TMPro;
            using UnityEngine;
            public sealed class LabelProbe : MonoBehaviour
            {
                void Awake()
                {
                    var title = GetComponent<TMP_Text>();
                    title.SetText("<b>{0:0.00}</b>", 7.5f);
                    title.fontStyle = FontStyles.Bold | FontStyles.Underline;
                    title.fontSize = 20;
                    title.maxVisibleCharacters = 2;
                    title.alignment = TextAlignmentOptions.BottomRight;
                    title.outlineWidth = .5f;
                    title.outlineColor = new Color32(1,2,3,4);
                    title.colorGradient = new VertexGradient(Color.red, Color.red, Color.blue, Color.blue);
                    title.enableVertexGradient = true;
                }
            }
            """);
        var result = GameCompiler.Compile([probe]);
        if (result.Assembly == null) throw new Exception(string.Join("\n",result.Issues.Select(i=>i.Message)));
        owner.Add(new ScriptComponent { ClassName = "LabelProbe" });
        using var library = new ScriptLibrary(result.Assembly);
        using var session = new PlaySession(scene);
        session.Start(library);
        Require(view.GetParsedText()=="7.50" && label is {Color:"#FFFF0000", Typography:
            { Alignment:UiTextAlignment.BottomRight, MaxVisibleCharacters:2, Italic:false, Bold:true, Underline:true,
              OutlineWidth:1, OutlineColor:"#04010203", GradientColor:"#FF0000FF" }}, "compiled TMP script styles");
        var added = new U.GameObject("Dynamic").AddComponent<TextMeshProUGUI>();
        Require(added.transform is U.RectTransform, "new TMP control layout dependency");
        Console.WriteLine("PASS legacy UI.Text / TMP typography, source fonts, scene roundtrip and compiled scripts");
    }
}
