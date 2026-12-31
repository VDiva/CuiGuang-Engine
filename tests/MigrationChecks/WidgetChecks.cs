using CuiGuang.Core;
using U=UnityEngine;
using UI=UnityEngine.UI;
using ES=UnityEngine.EventSystems;
static class WidgetChecks
{
    static void Check(bool ok,string what) {if(!ok)throw new Exception(what);}
    public static void RealScene(Scene scene)
    {
        var controllers=scene.Objects.SelectMany(o=>o.Components).OfType<UiControllerComponent>().Select(c=>c.Kind).ToHashSet();
        Check(controllers.Contains(UiControllerKind.EventSystem) && controllers.Contains(UiControllerKind.StandaloneInputModule) &&
            controllers.Contains(UiControllerKind.GraphicRaycaster) && scene.Objects.Any(o=>o.Get<HudComponent>()?.Widget?.Kind==UiKind.RawImage),
            "TestVideo UI mappings missing");
        Console.WriteLine("PASS TestVideo real GraphicRaycaster, EventSystem, StandaloneInputModule and RawImage");
    }
    public static void Run(string temp)
    {
        string source=Path.Combine(temp,"Widgets.prefab");
        File.WriteAllText(source,"""
            %YAML 1.1
            --- !u!1 &1
            GameObject:
              m_Name: UI
            --- !u!224 &2
            RectTransform:
              m_GameObject: {fileID: 1}
            --- !u!223 &3
            Canvas:
              m_GameObject: {fileID: 1}
            --- !u!114 &4
            MonoBehaviour:
              m_GameObject: {fileID: 1}
              m_Script: {fileID: 1, guid: dc42784cf147c0c48a680349fa168899}
            --- !u!114 &5
            MonoBehaviour:
              m_GameObject: {fileID: 1}
              m_Script: {fileID: 1, guid: 76c392e42b5098c458856cdf6ecaaaa1}
              m_FirstSelected: {fileID: 10}
            --- !u!114 &6
            MonoBehaviour:
              m_GameObject: {fileID: 1}
              m_Script: {fileID: 1, guid: 4f231c4fb786f3946a6b90b886c48677}
            --- !u!1 &10
            GameObject:
              m_Name: Open
            --- !u!224 &11
            RectTransform:
              m_GameObject: {fileID: 10}
              m_Father: {fileID: 2}
            --- !u!114 &12
            MonoBehaviour:
              m_GameObject: {fileID: 10}
              m_Interactable: 1
              m_OnClick:
                m_PersistentCalls:
                  m_Calls:
                  - m_Target: {fileID: 20}
                    m_MethodName: SetActive
                    m_Mode: 6
                    m_Arguments:
                      m_BoolArgument: 0
                    m_CallState: 2
            --- !u!1 &20
            GameObject:
              m_Name: Panel
            --- !u!224 &21
            RectTransform:
              m_GameObject: {fileID: 20}
              m_Father: {fileID: 2}
            --- !u!114 &22
            MonoBehaviour:
              m_GameObject: {fileID: 20}
              m_Script: {fileID: 1, guid: 1344c3c82d62a2a41a3576d8abb8e3ea}
              m_UVRect:
                x: 0.25
                y: 0
                width: 0.5
                height: 1
            """);
        var imported=UnityImport.Read(source,new Dictionary<string,string>());
        Check(!imported.Notes.Any(s=>s.Contains("未解析脚本")),string.Join("\n",imported.Notes));
        var packed=Path.Combine(temp,"Widgets.cg");
        PrefabAsset.Save(imported.Scene,imported.Scene.Objects.Single(o=>o.Name=="UI"),packed);
        var tree=PrefabAsset.Load(new ProjectAsset("",packed,false,0,0));
        var scene=World.Create(false);
        var first=U.GameObject.Wrap(tree.Instantiate(scene));
        var second=U.GameObject.Wrap(tree.Instantiate(scene));
        using var session=new PlaySession(scene);
        session.Start();
        var button=first.transform.Find("Open")!.GetComponent<UI.Button>()!;
        var panel=first.transform.Find("Panel")!.gameObject;
        Check(ES.EventSystem.current!.firstSelectedGameObject==button.gameObject && first.GetComponent<UI.GraphicRaycaster>()!=null &&
            first.GetComponent<ES.StandaloneInputModule>()!=null && panel.GetComponent<UI.RawImage>()!.uvRect.width==.5f,"Widget conversion");
        Check(button.onClick.GetPersistentTarget(0)==panel && button.onClick.GetPersistentMethodName(0)=="SetActive","Persistent UnityEvent target");
        int clicks=0;
        button.onClick.AddListener(()=>clicks++);
        CuiGuang.Input.Sample(["Return"]);
        session.Step(.016f);
        Check(clicks==1 && !panel.activeSelf && second.transform.Find("Panel")!.gameObject.activeSelf,"Navigation and isolated prefab events");
        var obj=new U.GameObject("Slider");
        var slider=obj.AddComponent<UI.Slider>();
        float moved=0;
        slider.maxValue=20; slider.wholeNumbers=true;
        slider.onValueChanged.AddListener(n=>moved=n);
        UiInput.Activate(session,obj.Raw,obj.Raw.Get<HudComponent>()!,.73f);
        Check(moved==15 && slider.value==15,"slider normalized input");
        var toggle=new U.GameObject("Toggle").AddComponent<UI.Toggle>();
        var group=toggle.gameObject.AddComponent<U.CanvasGroup>();
        group.blocksRaycasts=false;
        bool Toggle()=>UiInput.Activate(session,toggle.gameObject.Raw,toggle.gameObject.Raw.Get<HudComponent>()!);
        Check(!Toggle()&&!toggle.isOn,"CanvasGroup blocksRaycasts");
        group.blocksRaycasts=true;
        Check(Toggle()&&toggle.isOn,"toggle");
        var input=new U.GameObject("Input").AddComponent<UI.InputField>();
        input.characterLimit=3;
        input.text="hello";
        Check(input.text=="hel","input limit");
        input.text="";
        string submitted="";
        input.onEndEdit.AddListener(s=>submitted=s);
        UiInput.Activate(session,input.gameObject.Raw,input.gameObject.Raw.Get<HudComponent>()!);
        foreach(var key in new[]{"R","R","D2","Back","Return"})
        {
            CuiGuang.Input.Sample([key]);
            session.Step(.016f);
        }
        Check(submitted=="r","focused key input, held keys and end-edit");
        var row=new U.GameObject("Row");
        var grid=row.AddComponent<UI.GridLayoutGroup>();
        grid.cellSize=new(40,30);grid.spacing=new(5,10);grid.constraintCount=2;
        obj.transform.SetParent(row.transform);
        toggle.transform.SetParent(row.transform);
        CuiGuang.Input.Sample([]);
        session.Step(.016f);
        Check(UiLayout.TryResolve(obj.Raw,800,600,out var a)&&UiLayout.TryResolve(toggle.gameObject.Raw,800,600,out var b)
            && b.X-a.X==45 && b.Width==40 && b.Height==30,"grid layout");
        Console.WriteLine("PASS UI widgets / UnityEvent clone isolation / navigation / slider / toggle / input / grid");
    }
}
