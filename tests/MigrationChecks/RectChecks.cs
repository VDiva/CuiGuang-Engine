using CuiGuang.Core;
using CuiGuang.Editor;
using U = UnityEngine;
using System.Numerics;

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
        CheckCanvasCoordinates(scene);
    }

    static void CheckCanvasCoordinates(Scene scene)
    {
        var board = SceneObjectFactory.Create(scene,"worldCanvas");
        var panel = SceneObjectFactory.Create(scene,"panel",board);
        var button = SceneObjectFactory.Create(scene,"button",panel);
        var root = (U.RectTransform)U.GameObject.Wrap(board).transform;
        var rect = (U.RectTransform)U.GameObject.Wrap(button).transform;
        root.position = new(0,2,0);
        root.localEulerAngles = new(10,35,-8);
        panel.Rotation = new(0,0,18);
        panel.Scale = new(.75f,1.3f,1);
        rect.anchorMin = rect.anchorMax = new(.4f,.6f);
        rect.anchoredPosition3D = new(80,-60,3);
        rect.pivot = new(.35f,.7f);
        var view = UiView.Game(scene,1600,900);
        Check(view.TryProject(button,out var quad) && quad.Visible && !quad.Overlay &&
            root.rect.width == 800 && root.rect.height == 600 && root.localPosition.y == 2,
            "world canvas uses authored dimensions and position");
        var corners = new U.Vector3[4];
        rect.GetWorldCorners(corners);
        Check(Vector3.Distance((corners[0]+corners[2])*.5f,quad.WorldCenter) < .0001f &&
            U.Vector3.Distance(rect.position,quad.LocalToWorld.Translation) < .0001f,
            "script corners, pivot and renderer agree for tilted nested UI");
        var start = quad.Pixel(quad.Pivot);
        var end = quad.Pixel(quad.Pivot + quad.AxisX * 25 + quad.AxisY * 11);
        Check(quad.TryDrag(start,end,out var delta) && Vector2.Distance(delta,new(25,11)) < .001f,
            "perspective drag in scaled rotated parent");
        var eye = U.Camera.main!;
        var pixel = eye.WorldToScreenPoint(rect.position);
        Check(U.Screen.width==1600 && U.Screen.height==900 &&
            U.Vector3.Distance(eye.ScreenToWorldPoint(pixel),rect.position) < .001f &&
            U.RectTransformUtility.ScreenPointToLocalPointInRectangle(rect,pixel,eye,out var point) &&
            point.magnitude < .002f && U.RectTransformUtility.RectangleContainsScreenPoint(rect,pixel,eye),
            "screen point to rotated canvas and back");
        var requested = rect.position + new U.Vector3(.25f,.1f,.04f);
        rect.position = requested;
        Check(view.TryProject(button,out var moved) && Vector3.Distance(requested,moved.LocalToWorld.Translation) < .0001f,
            "Transform.position writes through anchors");
        var native = new CuiGuang.Transform(button);
        native.Translate(new(.45f,0,0));
        Check(U.Vector3.Distance(rect.position,requested+new U.Vector3(.45f,0,0)) < .0001f,
            "native and compatibility transforms agree");
        var camera = new FlyCamera();
        view.Frame(camera,quad);
        var edit = new UiView(scene,1600,900,camera.View,camera.Projection(1600f/900),true);
        Check(edit.TryProject(button,out var framed) && framed.Visible,"frame oblique canvas");

        var canvas = root.GetComponent<U.Canvas>()!;
        canvas.renderMode = U.RenderMode.ScreenSpaceCamera;
        canvas.worldCamera = U.Camera.main;
        canvas.planeDistance = 6;
        Check(view.TryProject(board,out var cameraPlane) && !cameraPlane.Overlay &&
            cameraPlane.A.Length() < .001f && Vector2.Distance(cameraPlane.C,new(1600,900)) < .001f &&
            Math.Abs(root.position.z-3) < .001f,"camera canvas fits actual frustum");
        canvas.worldCamera!.orthographic = true;
        canvas.worldCamera.orthographicSize = 4;
        var ortho = UiView.Game(scene,800,600);
        Check(ortho.TryProject(board,out cameraPlane) && Math.Abs(cameraPlane.WorldSize.Y-8) < .001f &&
            Vector2.Distance(cameraPlane.C,new(800,600)) < .001f,"orthographic canvas plane");
        canvas.renderMode = U.RenderMode.ScreenSpaceOverlay;
        Check(ortho.TryProject(board,out var overlay) && overlay.Overlay && overlay.A.Length() < .001f,
            "overlay ignores camera");
        CuiGuang.Input.PointerMoved(new(175,230));
        Check(U.RectTransformUtility.ScreenPointToWorldPointInRectangle(root,U.Input.mousePosition,null,out var hit) &&
            hit == new U.Vector3(175,370,0),"overlay pointer origin and plane intersection");
        ortho.Frame(camera,overlay);
        edit = new UiView(scene,800,600,camera.View,camera.Projection(4f/3),true);
        Check(edit.TryProject(board,out var plane) && plane.Visible && !plane.Overlay &&
            plane.A.X > 0 && plane.C.X < 800, "frame pixel-sized scene canvas beyond game far plane");
        Console.WriteLine("PASS world/overlay/camera UI coordinates, tilted parent, perspective drag, script transforms and framing");
    }
}
