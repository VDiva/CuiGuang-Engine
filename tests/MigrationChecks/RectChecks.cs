using CuiGuang.Core;
using CuiGuang.Editor;
using U = UnityEngine;

static class RectChecks
{
    static void Check(bool ok,string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    public static void Run(string temp)
    {
        string source = Path.Combine(temp,"Canvas.prefab");
        string probe = Path.Combine(temp,"RectProbe.cs");
        File.WriteAllText(probe,"""
            using UnityEngine;
            public sealed class RectProbe : MonoBehaviour
            {
                public Camera view;
                public RectTransform panel;
                public Canvas canvas;
                void Awake()
                {
                    if (canvas.worldCamera == view && view.transform == panel &&
                        transform.Find("Camera/").GetComponent<RectTransform>() == panel && canvas.transform == transform)
                        Debug.Log("UI references bound");
                }
            }
            """);
        File.WriteAllText(source,"""
            %YAML 1.1
            --- !u!1 &1
            GameObject:
              m_Name: Root
            --- !u!224 &2
            RectTransform:
              m_GameObject: {fileID: 1}
              m_LocalScale: {x: 0, y: 0, z: 0}
              m_Pivot: {x: 0, y: 0}
              m_SizeDelta: {x: 0, y: 0}
            --- !u!223 &3
            Canvas:
              m_GameObject: {fileID: 1}
              m_Camera: {fileID: 12}
              m_RenderMode: 1
              m_SortingOrder: 51
            --- !u!114 &4
            MonoBehaviour:
              m_GameObject: {fileID: 1}
              m_UiScaleMode: 1
              m_ReferenceResolution: {x: 800, y: 600}
              m_MatchWidthOrHeight: 0
            --- !u!114 &5
            MonoBehaviour:
              m_GameObject: {fileID: 1}
              m_Script: {fileID: 11500000, guid: 55555555555555555555555555555555, type: 3}
              panel: {fileID: 11}
              canvas: {fileID: 3}
              view: {fileID: 12}
            --- !u!1 &10
            GameObject:
              m_Name: Camera
            --- !u!224 &11
            RectTransform:
              m_GameObject: {fileID: 10}
              m_Father: {fileID: 2}
              m_AnchorMin: {x: 0, y: 0}
              m_AnchorMax: {x: 1, y: 1}
              m_SizeDelta: {x: 0, y: 0}
            --- !u!20 &12
            Camera:
              m_GameObject: {fileID: 10}
            --- !u!1 &20
            GameObject:
              m_Name: Title
            --- !u!224 &21
            RectTransform:
              m_GameObject: {fileID: 20}
              m_Father: {fileID: 11}
              m_AnchorMin: {x: 0, y: 1}
              m_AnchorMax: {x: 0, y: 1}
              m_Pivot: {x: 0, y: 1}
              m_AnchoredPosition: {x: 20, y: -15}
              m_SizeDelta: {x: 150, y: 50}
            --- !u!114 &22
            MonoBehaviour:
              m_GameObject: {fileID: 20}
              m_Color: {r: 0, g: 0.5, b: 1, a: 1}
              m_FontData:
                m_FontSize: 17
              m_Text: Test
            """);
        var map = new Dictionary<string,string> { [new string('5',32)] = probe };
        var imported = UnityImport.Read(source,map).Scene;
        string packed = Path.Combine(temp,"UiTree.prefab");
        PrefabAsset.Save(imported,imported.Objects.Single(o=>o.Name=="Root"),packed);
        var tree = PrefabAsset.Load(new ProjectAsset("",packed,false,0,0));
        var scene = World.Create(false);
        var first = tree.Instantiate(scene);
        var second = tree.Instantiate(scene);
        var built = GameCompiler.Compile([probe]);
        if (built.Assembly == null) throw new Exception(string.Join("\n",built.Issues.Select(i=>i.Message)));
        using var library = new ScriptLibrary(built.Assembly);
        using var game = new PlaySession(scene);
        var messages = new List<string>();
        var saved = CuiGuang.Debug.Sink;
        CuiGuang.Debug.Sink = messages.Add;
        try { game.Start(library); game.Step(.017f); }
        finally { CuiGuang.Debug.Sink=saved; }
        Check(messages.Count(s=>s=="UI references bound")==2,"script references on cloned prefab: "+string.Join("\n",messages));
        var root = U.GameObject.Wrap(first);
        var canvas = root.GetComponent<U.Canvas>()!;
        var panel = root.transform.Find("Camera/")!;
        Check(root.transform is U.RectTransform && canvas.renderMode==U.RenderMode.ScreenSpaceCamera &&
            panel.GetComponents<U.RectTransform>().Length==1 &&
            canvas.worldCamera == panel.GetComponent<U.Camera>() &&
            canvas.worldCamera != U.GameObject.Wrap(second).GetComponent<U.Canvas>()!.worldCamera, "UI camera isolation");
        var title = (U.RectTransform)panel.Find("Title")!;
        var owner = title.gameObject.Raw;
        Check(owner.Get<HudComponent>() is { Text:"Test", Color:"#FF0080FF", FontSize:17 }, "label style");
        Check(UiLayout.TryResolve(owner,1600,1200,out var box) &&
            box is { X:40,Y:30,Width:300,Height:100,Scale:2,Visible:true,SortingOrder:51 }, "scaled HUD projection");
        var corners=new U.Vector3[4];
        title.GetWorldCorners(corners);
        Check(corners[0].x == 40 && corners[0].y == 1070 && corners[2].x == 340 &&
            corners[2].y == 1170,"script world corners match HUD");
        title.anchorMax=new(1,1);
        title.offsetMin=new(10,-55);
        title.offsetMax=new(-20,-5);
        Check(title.rect.width==770 && title.rect.height==50 && title.offsetMax.x == -20,"stretched layout");
        title.SetSizeWithCurrentAnchors(U.RectTransform.Axis.Horizontal,400);
        Check(title.rect.width==400,"resize preserves anchors");
        canvas.enabled=false;
        Check(UiLayout.TryResolve(owner,800,600,out var hidden) && !hidden.Visible,"parent canvas disabled");
        var added = new U.GameObject("Dynamic");
        _ = added.transform;
        added.AddComponent<U.Canvas>();
        Check(added.transform is U.RectTransform && added.GetComponent<U.Canvas>() != null,"runtime canvas dependency");
        Console.WriteLine("PASS RectTransform anchors / Canvas HUD / prefab camera / script reference remapping");
    }
}
