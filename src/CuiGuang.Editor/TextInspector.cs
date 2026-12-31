using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    void InspectText(StackPanel settings, HudComponent hud)
    {
        string original = hud.Text.Replace("\\","\\\\").ReplaceLineEndings(Environment.NewLine);
        var text = new TextBox
        {
            Text=original, AcceptsReturn=true, TextWrapping=TextWrapping.Wrap,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto, Height=72,
            VerticalContentAlignment=VerticalAlignment.Top, Padding=new Thickness(4),
            ToolTip="按 Enter 换行，Ctrl+Enter 提交，Esc 取消。也可输入 \\n 换行，反斜杠写作 \\\\。"
        };
        text.PreviewKeyDown += (_,e) =>
        {
            if (e.Key == Key.Escape) text.Text=original;
            else if (e.Key != Key.Enter || !Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
            e.Handled=true;
            Keyboard.ClearFocus();
        };
        text.LostKeyboardFocus += (_,_) =>
        {
            if (text.Text == original) return;
            Remember();
            hud.Text = UiTextInspector.DecodeText(text.Text);
            RebuildInspector();
        };
        Property(settings,"文本",text);
        Field(settings,"FontSize",hud.FontSize,v=>hud.FontSize=(float)v,true);
        Field(settings,"文字颜色",hud.Color,v=>hud.Color=(string)v);

        var style = hud.TextStyle();
        void Save(UiTextStyle changed)
        {
            if (style == changed) return;
            Remember();
            hud.Typography=changed;
            RebuildInspector();
        }
        foreach (var field in UiTextInspector.Fields)
        {
            if (!field.Visible(style)) continue;
            if (field.Header != null) settings.Children.Add(Text(field.Header,Accent,12,true).Margin(0,10,0,5));
            if (field.Name == "FontFamily")
            {
                var input = new TextBox { Text=style.FontFamily, Height=24, ToolTip="输入系统字体名称会移除嵌入字体。" };
                void Choose(string name)
                {
                    try { Save(UiTextInspector.Change(style,field,name)); }
                    catch (InvalidDataException ex) { input.Text=style.FontFamily; Log(ex.Message); }
                }
                Commit(input,Choose);
                var pick = Tool("down","选择系统字体",()=>{},25);
                pick.Click += (_,_) => Menu(pick,UiTextInspector.Families.Value
                    .Select(f => (f,"",(Action)(()=>Choose(f)))).ToArray());
                Property(settings,field.Caption,Docked(null,pick,input));
            }
            else if (field.Name == "FontFile")
            {
                var pick = Btn(style.FontFile ?? "选择字体…",UiTextInspector.FontHint,()=>{});
                pick.Click += (_,_) =>
                {
                    var root = ProjectRoot ?? "";
                    var fonts = UiTextInspector.FontFiles(root).ToArray();
                    if (fonts.Length == 0) { Log("请先将 TTF 或 OTF 字体放到项目 Assets 文件夹。"); return; }
                    Menu(pick,fonts.Select(name => (name,"",(Action)(()=>ProjectAction(()=>
                        Save(UiTextInspector.Embed(style,root,name)))))).ToArray());
                };
                var clear = Tool("close","移除嵌入字体",()=>Save(UiTextInspector.Embed(style,"",null)),25);
                clear.IsEnabled = style.FontData != null;
                Property(settings,field.Caption,Docked(null,clear,pick));
            }
            else
                Field(settings,field.Caption,field.Property.GetValue(style)!,value=>hud.Typography=(UiTextStyle)value,
                    prepare:value=>UiTextInspector.Change(style,field,value));
        }
    }
}
