using System.Numerics;

namespace CuiGuang.Core;

/// <summary>Shared object presets for both editors. The caller records one history entry per creation.</summary>
public static class SceneObjectFactory
{
    public static GameObject Create(Scene scene, string shape, GameObject? parent = null)
    {
        if (parent != null && !scene.Objects.Contains(parent))
            throw new InvalidOperationException("所选父级已不在场景中。");
        if (shape is "camera" or "sun")
            return scene.Objects.Single(o => o.Source == (shape == "camera" ? World.Camera : World.Light));

        // Stage the whole command before mutating the scene, including implicit UI roots.
        var additions = new List<GameObject>();
        GameObject Place(GameObject obj, GameObject? under)
        {
            string name = obj.Name;
            var names = scene.ChildrenOf(under).Concat(additions.Where(o => o.Parent == under))
                .Select(o => o.Name).ToHashSet();
            for (int i = 1; names.Contains(obj.Name); i++) obj.Name = $"{name} ({i})";
            obj.Parent = under;
            additions.Add(obj);
            return obj;
        }

        GameObject EventSystem() => scene.Objects.FirstOrDefault(o => Has(o, UiControllerKind.EventSystem))
            ?? Place(new GameObject("EventSystem")
            {
                Components = [CreateUIComponent("EventSystem"), CreateUIComponent("StandaloneInputModule")]
            }, null);

        GameObject result;
        if (shape == "eventSystem") result = EventSystem();
        else if (shape is "canvas" or "cameraCanvas" or "worldCanvas")
        {
            var canvas = Canvas();
            if (shape != "canvas")
            {
                // A nested Canvas inherits the parent mode. Explicit modes need a
                // separate root, while keeping the same non-UI scene parent.
                while (parent?.Get<RectTransformComponent>() != null) parent = parent.Parent;
                bool world = shape == "worldCanvas";
                canvas.Name = world ? "World Canvas" : "Camera Canvas";
                UiLayout.SetRenderMode(canvas,canvas.Get<CanvasComponent>()!,world
                    ? UnityEngine.RenderMode.WorldSpace : UnityEngine.RenderMode.ScreenSpaceCamera);
            }
            result = Place(canvas, parent);
            EventSystem();
        }
        else if (shape is "panel" or "text" or "tmpText" or "image" or "rawImage" or "button" or "slider" or "toggle" or "inputField")
        {
            // A context click inside a canvas keeps that exact parent. Otherwise prefer a
            // live canvas, even when a hidden canvas occurs first in the hierarchy.
            var ancestor = parent;
            while (ancestor != null && !ancestor.Components.Any(c => c is CanvasComponent)) ancestor = ancestor.Parent;
            var under = ancestor != null ? parent : scene.Objects.FirstOrDefault(o =>
                o.Get<CanvasComponent>() != null && o.ActiveInHierarchy)
                ?? scene.Objects.FirstOrDefault(o => o.Components.Any(c => c is CanvasComponent))
                ?? Place(Canvas(), null);
            EventSystem();
            result = Place(Control(shape), under);
        }
        else result = Place(ObjectPreset(shape), parent);

        if (scene.Objects.Count + additions.Count > 10000)
            throw new InvalidOperationException("场景最多支持 10000 个对象。");
        scene.Objects.AddRange(additions);
        return result;
    }

    static bool Has(GameObject obj, UiControllerKind kind) =>
        obj.Components.Any(c => c is UiControllerComponent ui && ui.Kind == kind);

    static RectTransformComponent Stretch() => new()
    {
        AnchorMin = Vector2.Zero, AnchorMax = Vector2.One, SizeDelta = Vector2.Zero
    };

    static GameObject Canvas() => new("Canvas")
    {
        Components = [Stretch(), new CanvasComponent(), CreateUIComponent("GraphicRaycaster")]
    };

    static GameObject Control(string shape)
    {
        if (shape == "tmpText")
            return new GameObject("TMP Text")
            {
                Components = [
                    new RectTransformComponent { SizeDelta = new(320,80) },
                    new HudComponent { Kind=HudKind.Label, Text="New Text", FontSize=36, Color="#FFFFFF",
                        Typography=UiTextStyle.Default with { Alignment=UiTextAlignment.Center } }
                ]
            };
        string type = char.ToUpperInvariant(shape[0]) + shape[1..];
        var obj = new GameObject(type);
        if (shape == "panel")
        {
            obj.Add(Stretch());
            var image = obj.Add((HudComponent)CreateUIComponent("Image"));
            image.Color = "#80333B44";
        }
        else AddUIComponent(obj, CreateUIComponent(type));
        return obj;
    }

    public static Component CreateUIComponent(string type)
    {
        if (type == "Canvas") return new CanvasComponent();
        if (type == "Text") return new HudComponent { Text = "New Text", Color = "#FFFFFF" };
        var component = UiWidgets.Create(type) ?? throw new InvalidDataException("未知 UI 组件。");
        if (component is HudComponent { Widget: { } widget } hud)
        {
            if (widget.Kind == UiKind.Slider) widget.Value = .5f;
            if (widget.Kind == UiKind.Toggle) { hud.Text = "Toggle"; widget.Checked = true; }
        }
        return component;
    }

    /// <summary>Check dependencies before an editor takes its undo snapshot.</summary>
    public static Component[] PlanUIComponents(GameObject owner, Component component)
    {
        bool hasCanvas = owner.Components.Any(c => c is CanvasComponent);
        bool duplicate = component switch
        {
            CanvasComponent => hasCanvas,
            UiControllerComponent ui => Has(owner, ui.Kind),
            HudComponent hud => owner.Components.OfType<HudComponent>().Any(other =>
                hud.Kind == HudKind.Button ? other.Kind == HudKind.Button :
                other.Kind == hud.Kind && other.Widget?.Kind == hud.Widget?.Kind),
            _ => throw new InvalidDataException("未知 UI 组件。")
        };
        if (duplicate) throw new InvalidOperationException("对象已包含该组件。");
        var additions = new List<Component>();
        if ((component is not UiControllerComponent controller || UiWidgets.NeedsRect(controller.Kind.ToString()))
            && !owner.Components.Any(c => c is RectTransformComponent))
            additions.Add(new RectTransformComponent
            {
                SizeDelta = component switch
                {
                    HudComponent { Widget.Kind: UiKind.Image or UiKind.RawImage } => new(100),
                    HudComponent { Widget.Kind: UiKind.Slider } => new(160, 20),
                    HudComponent => new(160, 30),
                    _ => new(100)
                }
            });
        if (component is UiControllerComponent { Kind: UiControllerKind.GraphicRaycaster } && !hasCanvas)
            additions.Add(new CanvasComponent());
        if (component is UiControllerComponent { Kind: UiControllerKind.StandaloneInputModule } && !Has(owner, UiControllerKind.EventSystem))
            additions.Add(CreateUIComponent("EventSystem"));
        additions.Add(component);
        return additions.ToArray();
    }

    public static void AddUIComponent(GameObject owner, Component component) =>
        owner.Components.AddRange(PlanUIComponents(owner, component));

    // Several independently editable UI components share a storage class. Only expose
    // properties the selected kind actually consumes, and keep its identity stable.
    public static bool ShowUIProperty(Component component, string property, bool anchored, GameObject? owner = null)
    {
        if (property == "Enabled") return true;
        if (owner != null && component is RectTransformComponent &&
            owner.Parent?.Get<RectTransformComponent>() == null && owner.Components.Any(c => c is CanvasComponent))
            return property == "Pivot" || (property == "SizeDelta" && UiLayout.IsWorldRoot(owner));
        if (owner != null && component is CanvasComponent canvas)
        {
            if (owner.Parent?.Get<RectTransformComponent>() != null)
                return property == "OverrideSorting" || (property == "SortingOrder" && canvas.OverrideSorting);
            bool screen = canvas.RenderMode != UnityEngine.RenderMode.WorldSpace;
            return property switch
            {
                "RenderMode" or "SortingOrder" => true,
                "PlaneDistance" => canvas.RenderMode == UnityEngine.RenderMode.ScreenSpaceCamera,
                "ScaleMode" => screen,
                "ScaleFactor" => screen && canvas.ScaleMode != 1,
                "ReferenceResolution" or "ScreenMatchMode" => screen && canvas.ScaleMode == 1,
                "MatchWidthOrHeight" => screen && canvas.ScaleMode == 1 && canvas.ScreenMatchMode == 0,
                _ => false
            };
        }
        if (component is UiControllerComponent ui) return ui.Kind switch
        {
            UiControllerKind.GraphicRaycaster => property == "IgnoreReversedGraphics",
            UiControllerKind.EventSystem => property is "Navigation" or "DragThreshold",
            UiControllerKind.StandaloneInputModule => property is "RepeatDelay" or "ActionsPerSecond",
            UiControllerKind.CanvasGroup => property is "Alpha" or "Interactable" or "BlocksRaycasts",
            UiControllerKind.GridLayoutGroup => property is "Padding" or "Spacing" or "CellSize" or "Columns",
            _ => property is "Padding" or "Spacing" or "ChildForceExpandWidth" or "ChildForceExpandHeight"
        };
        if (component is not HudComponent hud || (!anchored && hud.Widget == null)) return true;
        return property switch
        {
            "X" or "Y" => !anchored,
            "Kind" => false,
            "Interactable" => UiInput.Clickable(hud),
            "Click" or "Target" => hud.Kind == HudKind.Button,
            "Text" or "FontSize" => hud.Widget?.Kind is not (UiKind.Image or UiKind.RawImage or UiKind.Slider),
            _ => true
        };
    }

    public static IEnumerable<string> WidgetProperties(UiKind kind) => kind switch
    {
        UiKind.Slider => ["Min","Max","WholeNumbers","Value","Direction"],
        UiKind.Toggle => ["Checked"],
        UiKind.InputField => ["CharacterLimit","ReadOnly"],
        UiKind.Image => ["Fill","PreserveAspect"],
        _ => []
    };

    static GameObject ObjectPreset(string shape)
    {
        switch (shape)
        {
            case "empty": return new("GameObject");
            case "light": return new("Point Light") { Position = new(0,3,0), Components = [new PointLightComponent()] };
            case "spotLight": return new("Spot Light") { Position = new(0,3,0), Rotation = new(-90,0,0), Components = [new SpotLightComponent()] };
            case "particles": return new("Particle System") { Components = [new ParticlesComponent()] };
            case "audio": return new("Audio Source") { Components = [new AudioSourceComponent()] };
            case "video": return new("Video Player") { Components = [new VideoPlayerComponent()] };
            case "circle": return Polygon("Circle", 64);
            case "triangle": return Polygon("Triangle", 3);
            case "hexagon": return Polygon("Hexagon", 6);
        }
        var obj = World.Primitive(shape switch
        {
            "cube" => "立方体", "sphere" => "球体", "plane" => "平面", "quad" or "square" => "四边形",
            "cylinder" => "圆柱体", "capsule" => "胶囊体", _ => throw new InvalidDataException("未知场景对象。")
        });
        if (shape == "square") obj.Name = "Square";
        obj.Add(new ColliderComponent
        {
            Shape = shape == "sphere" ? CollisionShape.Sphere : CollisionShape.Box,
            Size = shape switch
            {
                "plane" => new(10,.02f,10), "cylinder" or "capsule" => new(1,2,1),
                "quad" or "square" => new(1,1,.02f), _ => Vector3.One
            }
        });
        return obj;
    }

    static GameObject Polygon(string name, int sides)
    {
        var obj = new GameObject(name);
        var vertices = new Vertex[sides + 1];
        var indices = new int[sides * 3];
        vertices[0] = new(Vector3.Zero, Vector3.UnitZ, Vector4.One, new(.5f));
        for (int i = 0; i < sides; i++)
        {
            float angle = i * MathF.Tau / sides + (sides == 3 ? MathF.PI / 2 : 0);
            float x = .5f * MathF.Cos(angle), y = .5f * MathF.Sin(angle);
            vertices[i+1] = new(new(x,y,0), Vector3.UnitZ, Vector4.One, new(.5f+x,.5f-y));
            indices[i*3+1] = i+1;
            indices[i*3+2] = (i+1)%sides+1;
        }
        obj.Meshes.Add(new Mesh(vertices, indices, new Material(name)));
        obj.Add(sides == 64 ? new ColliderComponent { Shape = CollisionShape.Sphere } :
            new ColliderComponent { Size = new(1,1,.02f) });
        return obj;
    }
}
