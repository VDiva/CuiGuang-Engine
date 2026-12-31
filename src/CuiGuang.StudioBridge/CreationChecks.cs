using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckObjectCreation(string output)
    {
        var doc = new StudioDocument();
        var camera = new FlyCamera();
        void Change(string op, object data) => doc.Change(op, JsonSerializer.SerializeToElement(data), camera);
        int Create(string shape, int parent = -1)
        {
            Change("create", new { shape, parent });
            return doc.Selected;
        }
        void Add(string type) => Change("addComponent",new { type });
        void Set(string name, string value) => Change("property",new { index=1, name, value });
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidDataException(message);
        }
        static void Reject(Action action)
        {
            try { action(); }
            catch (Exception error) when (error is InvalidOperationException or InvalidDataException) { return; }
            throw new Exception("Invalid UI edit accepted");
        }
        int CountEvents() => doc.Scene.Objects.SelectMany(o => o.Components)
            .Count(c => c is UiControllerComponent { Kind: UiControllerKind.EventSystem });
        int CountCanvases() => doc.Scene.Objects.Count(o => o.Components.Any(c => c is CanvasComponent));

        doc.Open("",true);
        int button = Create("button");
        int canvas = doc.Scene.Objects.IndexOf(doc.Object.Parent!);
        Require(doc.Object.Get<HudComponent>()?.Widget?.Kind == UiKind.Button &&
            doc.Object.Parent?.Get<CanvasComponent>() != null && CountEvents() == 1 && CountCanvases() == 1 &&
            doc.Scene.Objects.Count == 5 && doc.UiRect(800,600) is [_,320,285,160,30,0,0,1],
            "Button / Canvas / EventSystem or layout");
        doc.History(false);
        Require(!doc.CanUndo && !doc.Dirty && doc.Scene.Objects.Count == 2, "composite UI undo");
        doc.History(true);
        Require(doc.Selected == button && doc.Object.Parent == doc.Scene.Objects[canvas], "composite UI redo");
        doc.MoveUi(button,new(4,3),true);
        doc.MoveUi(button,new(30,-10),false);
        Reject(() => doc.MoveUi(button,new(float.NaN,0),true));
        Require(doc.UiRect(800,600) is [_,350,295,160,30,30,-10,1], "UI drag position");
        doc.History(false);
        Require(doc.Object.Get<RectTransformComponent>()?.AnchoredPosition == Vector2.Zero,"single drag undo");
        doc.History(true);
        void Preset(int id, int horizontal, int vertical, bool reset = false) =>
            Change("anchorPreset",new {id,horizontal,vertical,width=800,height=600,reset});
        Preset(button,3,2);
        Require(doc.UiRect(800,600) is [_,350,295,160,30,30,-310,1] &&
            doc.Object.Get<RectTransformComponent>()!.SizeDelta == new Vector2(-640,30), "anchor preservation");
        Preset(button,0,2,true);
        Require(doc.UiRect(800,600) is [_,0,0,160,30,80,-15,1], "Alt preset aligns top left");
        doc.History(false);
        Require(doc.UiRect(800,600) is [_,350,295,160,30,30,-310,1], "single preset undo");
        Preset(button,3,2);
        Require(doc.CanRedo, "unchanged preset must not replace redo history");
        Preset(button,3,3,true);
        Require(doc.UiRect(800,600) is [_,0,0,800,600,0,0,1], "Alt stretch fills both axes");
        Reject(() => Preset(button,-1,0));
        Reject(() => Preset(canvas,1,1));
        doc.History(false);
        doc.History(false);
        Require(doc.UiRect(800,600) is [_,350,295,160,30,30,-10,1], "invalid presets are atomic");
        int second = Create("button");
        Require(doc.Object.Name == "Button (1)" && doc.Object.Parent == doc.Scene.Objects[canvas] && CountEvents() == 1,
            "existing canvas and unique sibling names");
        Create("eventSystem");
        doc.History(false);
        Require(doc.Selected == button && doc.Scene.Objects.Count == second, "selecting existing EventSystem is not an edit");
        int otherCanvas = Create("canvas");
        Require(CountCanvases() == 2 && CountEvents() == 1 && doc.UiRect(800,600) == null,"second canvas");
        Reject(() => doc.MoveUi(otherCanvas,new(1,1),true));
        Reject(() => Change("removeComponent",new { index=1 }));
        int panel = Create("panel",otherCanvas);
        Require(doc.Object.Parent == doc.Scene.Objects[otherCanvas] && doc.UiRect(800,600) is [_,0,0,800,600,0,0,1],"stretch panel");
        foreach (string shape in new[] {"text","image","rawImage","toggle","inputField","slider"})
        {
            Create(shape,panel);
            Require(doc.Object.Parent == doc.Scene.Objects[panel] && doc.Object.Get<HudComponent>() != null &&
                doc.Object.Get<RectTransformComponent>() != null, "child control " + shape);
        }
        int slider = doc.Selected;
        Set("Max","10");
        Set("Value","8.8");
        Set("WholeNumbers","true");
        Set("Direction","RightToLeft");
        Reject(() => Set("Min","12"));
        Reject(() => Add("Slider"));
        Reject(() => Change("removeComponent",new { index=0 }));
        var message = JsonSerializer.SerializeToElement(doc.Message("changed","test")).GetProperty("nodes")[slider];
        Require(message.GetProperty("canEditAnchors").GetBoolean(),"anchor menu availability");
        var fields = message.GetProperty("properties")[1].GetProperty("fields").EnumerateArray()
            .Select(p => p.GetProperty("name").GetString()).ToArray();
        Require(message.GetProperty("components")[1].GetString() == "SliderComponent" &&
            fields.Contains("Value") && !fields.Contains("Kind") && !fields.Contains("Text"),"typed inspector");
        Change("addComponent",new { id=panel,type="HorizontalLayoutGroup" });
        doc.Selected = slider;
        Require(doc.UiRect(800,600) == null, "layout-driven rect must not drag");
        Reject(() => Preset(slider,0,2,true));
        Reject(() => doc.MoveUi(slider,new(1,1),true));
        var path = Path.Combine(output,"ui.cgs");
        doc.Save(path,false);
        doc.Open(path);
        Require(CountCanvases() == 2 && CountEvents() == 1 && doc.Scene.Objects[slider].Parent == doc.Scene.Objects[panel] &&
            doc.Scene.Objects[slider].Get<HudComponent>()?.Widget is { Kind: UiKind.Slider, Value:9, Direction:1 } &&
            doc.Scene.Objects[button].Get<RectTransformComponent>()!.AnchoredPosition == new Vector2(30,-10),
            "persisted UI controls and hierarchy");
        Console.WriteLine("PASS UI factory, canvas reuse, EventSystem, nested controls, anchored drag, history and reload");

        var scaled = doc.Scene.Clone();
        scaled.Objects[otherCanvas].Get<CanvasComponent>()!.ScaleFactor = 1.5f;
        var container = scaled.Objects[panel];
        container.Get<UiControllerComponent>()!.Enabled = false;
        var layout = container.Get<RectTransformComponent>()!;
        layout.AnchorMin = layout.AnchorMax = new(.25f,.75f);
        layout.SizeDelta = new(360,240);
        var child = scaled.Objects[slider];
        var childLayout = child.Get<RectTransformComponent>()!;
        childLayout.AnchorMin = new(.25f);
        childLayout.AnchorMax = new(.75f);
        childLayout.SizeDelta = new(20,10);
        childLayout.Pivot = new(.25f,.75f);
        childLayout.AnchoredPosition = new(15,-3);
        UiLayout.TryResolve(child,1200,900,out var start);
        for (int h=0; h<4; h++)
        for (int v=0; v<4; v++)
        {
            UiLayout.ApplyAnchorPreset(child,h,v,1200,900);
            Require(UiLayout.TryResolve(child,1200,900,out var next) && next == start,"scaled nested anchor preservation");
        }
        UiLayout.ApplyAnchorPreset(child,3,0,1200,900,true);
        UiLayout.TryResolve(container,1200,900,out var parentBox);
        Require(UiLayout.TryResolve(child,1200,900,out var bottom) && bottom.Width == parentBox.Width &&
            bottom.X == parentBox.X && bottom.Height == start.Height && bottom.Y+bottom.Height == parentBox.Y+parentBox.Height,
            "Alt bottom stretch with custom pivot and scaled parent");
        Reject(() => UiLayout.ApplyAnchorPreset(child,0,0,float.NaN,900));
        Console.WriteLine("PASS all 16 anchor presets, scaled parent, custom pivot, Alt alignment, no-op, rollback and undo");

        doc.Open("",true);
        int root = Create("empty");
        Add("GraphicRaycaster");
        Add("CanvasGroup");
        Require(doc.Object.Get<RectTransformComponent>() != null && doc.Object.Get<CanvasComponent>() != null,"graphic dependencies");
        int controls = Create("empty");
        Add("StandaloneInputModule");
        Reject(() => Change("removeComponent",new { index=0 }));
        Require(CountEvents() == 1, "event dependencies");
        int element = Create("text",controls);
        Require(doc.Object.Parent == doc.Scene.Objects[root] && CountEvents() == 1, "non-UI parent fallback");
        Add("Button");
        Add("Image");
        Reject(() => Change("addComponent",new { ids=new[]{controls,element},type="Button" }));
        Require(doc.Scene.Objects[controls].Get<HudComponent>() == null, "batch attach rollback");
        foreach (var type in new[] {"RawImage","Slider","Toggle","InputField","VerticalLayoutGroup","GridLayoutGroup",
                                   "VisualLogic","Timeline","MaterialGraph"}) Add(type);
        foreach (var shape in new[] {"square","circle","triangle","hexagon"})
        {
            Create(shape,root);
            var mesh = doc.Object.Meshes.Single();
            Require(doc.Object.Parent == doc.Scene.Objects[root] && doc.Object.Get<ColliderComponent>() != null &&
                mesh.Vertices.All(v => v.Position.Z == 0 && v.Normal == Vector3.UnitZ) &&
                mesh.Indices.Length == (shape switch { "square"=>6, "circle"=>192, "triangle"=>9, _=>18 }), "2D " + shape);
        }
        foreach (var shape in new[] {"spotLight","particles","audio","video"})
        {
            Create(shape,root);
            Require(doc.Object.Parent == doc.Scene.Objects[root] && doc.Object.Components.Count == 1,shape);
        }
        int count = doc.Scene.Objects.Count;
        Require(Create("camera") == 0 && Create("sun") == 1 && count == doc.Scene.Objects.Count, "unique scene objects");
        Console.WriteLine("PASS component dependencies and rollback, 2D meshes, light, effects and audio presets");

        doc.CreateProject(Path.Combine(output,"PictureTest"));
        string folder = Directory.CreateDirectory(Path.Combine(doc.ProjectRoot,"Assets","Sprites")).FullName;
        byte[] pixel = new byte[58];
        pixel[0]=66; pixel[1]=77; pixel[2]=58; pixel[10]=54; pixel[14]=40;
        pixel[18]=1; pixel[22]=1; pixel[26]=1; pixel[28]=24; pixel[55]=255;
        string picture = Path.Combine(folder,"图标.bmp");
        File.WriteAllBytes(picture,pixel);
        File.WriteAllText(Path.Combine(folder,"invalid.png"),"not an image");
        using (var file = File.Create(Path.Combine(folder,"oversize.jpg"))) file.SetLength(4*1024*1024+1);
        int image = Create("rawImage");
        var choices = JsonSerializer.SerializeToElement(doc.Message("changed","test")).GetProperty("references")
            .GetProperty("asset:Texture2D").Deserialize<string[]>()!;
        Require(choices.Contains("Sprites/图标.bmp") && !choices.Contains("Sprites/oversize.jpg"), "project texture choices");
        Set("Picture","Sprites/图标.bmp");
        Reject(() => Set("Picture","Sprites/invalid.png"));
        Reject(() => Set("Picture","Sprites/oversize.jpg"));
        Reject(() => Set("Picture","../图标.bmp"));
        Reject(() => Set("Picture",picture));
        doc.History(false);
        Require(doc.Object.Get<HudComponent>()!.Widget!.Picture == null,"image assignment undo");
        doc.History(true);
        Set("Picture","无");
        Require(doc.Object.Get<HudComponent>()!.Widget!.Picture == null,"image cleared");
        doc.History(false);
        string saved = Path.Combine(output,"picture.cgs");
        doc.Save(saved,false);
        doc.Open(saved);
        var restored = doc.Scene.Objects[image].Get<HudComponent>()!.Widget!;
        Require(restored.PictureName == "Sprites/图标.bmp" && restored.Picture!.SequenceEqual(pixel), "embedded UI image");
        Console.WriteLine("PASS UI texture choices, embedded bytes, project boundary, malformed image, size rejection, clear and undo");
    }
}
