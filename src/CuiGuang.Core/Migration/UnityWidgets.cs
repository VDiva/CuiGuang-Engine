using System.Numerics;
namespace CuiGuang.Core;

public static partial class UnityImport
{
    static Component? ImportWidget(Entry c,Func<string,string> resolve,string name,List<string> notes)
    {
        string? type = c.Part("m_Script","guid") switch {
            "dc42784cf147c0c48a680349fa168899"=>"GraphicRaycaster",
            "1344c3c82d62a2a41a3576d8abb8e3ea"=>"RawImage",
            "76c392e42b5098c458856cdf6ecaaaa1"=>"EventSystem",
            "4f231c4fb786f3946a6b90b886c48677"=>"StandaloneInputModule",
            "fe87c0e1cc204ed48ad3b37840f39efc"=>"Image",
            "9085046f02f69544eb97fd06b6048fe2"=>"Toggle",
            "67db9e8f0e2ae9c40bc1e2b64352a6b4"=>"Slider",
            "d199490a83bb2b844b9695cbf13b01ef"=>"InputField",
            "30649d3a9faa99c48a7b1166b86bf2a0"=>"HorizontalLayoutGroup",
            "59f8146938fff824cb5fd77236b75775"=>"VerticalLayoutGroup",
            "8a8695521f0d02e499659fee002a26c2"=>"GridLayoutGroup",
            _ when c.Data.ContainsKey("m_OnClick") && c.Data.ContainsKey("m_Interactable")=>"Button",
            _=>null };
        if(type==null)return null;
        var component=UiWidgets.Create(type);
        float Nested(string key,float fallback=0)
        {
            string? found=c.Lines.FirstOrDefault(l=>l.StartsWith("    "+key+":",StringComparison.Ordinal));
            return found==null?fallback:Float(found[(found.IndexOf(':')+1)..].Trim(),fallback);
        }
        if(component is UiControllerComponent ui)
        {
            ui.IgnoreReversedGraphics=c.Bool("m_IgnoreReversedGraphics",true);
            ui.DragThreshold=(int)c.Number("m_DragThreshold",10);
            ui.Navigation=c.Bool("m_sendNavigationEvents",c.Bool("m_SendNavigationEvents",true));
            ui.RepeatDelay=c.Number("m_RepeatDelay",.5f);
            ui.ActionsPerSecond=c.Number("m_InputActionsPerSecond",10);
            ui.Spacing=c.Pair("m_Spacing",new(c.Number("m_Spacing")));
            ui.CellSize=c.Pair("m_CellSize",new(100));
            ui.Columns=c.Get("m_Constraint")=="1"?(int)c.Number("m_ConstraintCount"):0;
            ui.ChildForceExpandWidth=c.Bool("m_ChildForceExpandWidth",true);
            ui.ChildForceExpandHeight=c.Bool("m_ChildForceExpandHeight",true);
            ui.Padding=new(Nested("m_Left"),Nested("m_Right"),Nested("m_Top"),Nested("m_Bottom"));
        }
        if(component is HudComponent {Widget:{} widget} hud)
        {
            hud.Interactable=c.Bool("m_Interactable",true);
            hud.Text=type switch {"Button"=>name,"InputField"=>Text(c.Get("m_Text")),_=>""};
            widget.Min=c.Number("m_MinValue");
            widget.Max=Math.Max(widget.Min,c.Number("m_MaxValue",1));
            widget.Value=Math.Clamp(c.Number("m_Value"),widget.Min,widget.Max);
            widget.Direction=(int)c.Number("m_Direction");
            widget.WholeNumbers=c.Bool("m_WholeNumbers");
            widget.Checked=c.Bool("m_IsOn");
            widget.CharacterLimit=Math.Max(0,(int)c.Number("m_CharacterLimit"));
            widget.ReadOnly=c.Bool("m_ReadOnly");
            widget.RaycastTarget=c.Bool("m_RaycastTarget",true);
            widget.Fill=c.Get("m_Type")=="3"?Math.Clamp(c.Number("m_FillAmount",1),0,1):1;
            widget.PreserveAspect=c.Bool("m_PreserveAspect");
            if(type is "Image" or "RawImage")
            {
                var ink=c.Color("m_Color");
                int B(float v)=>(int)MathF.Round(Math.Clamp(v,0,1)*255);
                hud.Color=$"#{B(ink.W):X2}{B(ink.X):X2}{B(ink.Y):X2}{B(ink.Z):X2}";
                widget.UV=new(Nested("x"),Nested("y"),Nested("width",1),Nested("height",1));
                string path=resolve(type=="Image"?"m_Sprite":"m_Texture");
                if(path!="" && File.Exists(path))
                {
                    if(Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" &&
                        new FileInfo(path).Length<=4*1024*1024) widget.Picture=File.ReadAllBytes(path);
                    else notes.Add($"{name} 图像未内嵌，需小于 4 MiB 的 PNG、JPEG 或 BMP。");
                }
            }
        }
        return component;
    }

    static void BindEvents(UiWidget view,Entry c,Func<long,string?> resolve,List<string> notes)
    {
        List<UiCall> calls=[],end=[];
        List<UiCall>? current=null;
        Entry? call=null;
        void Finish()
        {
            if(call==null||current==null)return;
            string method=Text(call.Get("m_MethodName"));
            if(method=="" || call.Get("m_CallState")=="0")return;
            var target=resolve(call.Ref("m_Target"));
            if(target==null) {notes.Add($"UI 事件 {method} 缺少目标对象。");return;}
            int mode=(int)call.Number("m_Mode");
            string arg=mode switch {
                2=>resolve(call.Ref("m_ObjectArgument"))??"", 3=>call.Get("m_IntArgument","0"),4=>call.Get("m_FloatArgument","0"),
                5=>Text(call.Get("m_StringArgument")),6=>call.Get("m_BoolArgument"),_=>""};
            current.Add(new(target,method,mode,arg));
        }
        foreach(string line in c.Lines)
        {
            if(line.Length<3)continue;
            if(line[2]!=' ')
            {
                Finish();call=null;
                current=line.Trim().TrimEnd(':') switch {
                    "m_OnClick" or "m_OnValueChanged" or "m_OnValueChange" or "onValueChanged"=>calls,
                    "m_OnEndEdit" or "m_EndEdit"=>end,_=>null };
                continue;
            }
            if(current==null)continue;
            string field=line.Trim();
            if(field.StartsWith("- m_Target:")) {Finish();call=new Entry(0,0);field=field[2..];}
            int colon=field.IndexOf(':');
            if(call!=null&&colon>0)call.Data[field[..colon]]=field[(colon+1)..].Trim();
        }
        Finish();
        view.Calls=calls.ToArray();view.EndEdit=end.ToArray();
    }
}
