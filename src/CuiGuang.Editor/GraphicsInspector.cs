using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using CuiGuang.Rendering;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    int graphicsSlot;

    void GraphicsMenu(FrameworkElement? anchor)
    {
        Menu(anchor,
            ("创建点光源", "", () => CreateLocalLight(false)),
            ("创建聚光灯", "", () => CreateLocalLight(true)),
            ("环境与后处理…", "", () => EditEnvironment()),
            ("导入全景天空…", "", ImportPanorama),
            ("所选网格的材质槽", "", () =>
            {
                if (selected.Meshes.Count == 0) { Log("请先选中包含网格的对象"); return; }
                lockedObject = null;
                closedSections.Remove("独立材质槽");
                RebuildInspector(); ScrollToGraphics("独立材质槽");
            }),
            ("为所选网格添加 LOD", "", () =>
            {
                if (selected.Meshes.Count == 0) { Log("请先选中包含网格的对象"); return; }
                lockedObject = null;
                RegisterComponent(selected, new LodGroupComponent());
            }),
            ("性能优先", "", () => EditEnvironment(e =>
            {
                e.Bloom = e.AmbientOcclusion = e.Aperture = e.Reflections = e.GlobalIllumination = 0;
                e.Cascades = false; e.Instancing = true;
            })),
            ("均衡画质", "", () => EditEnvironment(e =>
            {
                e.Bloom = e.AmbientOcclusion = 1;
                e.Aperture = e.Reflections = e.GlobalIllumination = 0;
                e.Instancing = e.Cascades = true;
            })),
            ("高画质 · 全局光照与屏幕空间反射", "", () => EditEnvironment(e =>
            {
                e.Bloom = e.GlobalIllumination = 1; e.AmbientOcclusion = 1.15f; e.Reflections = .85f;
                e.Instancing = e.Cascades = true;
            })));
    }

    void CreateLocalLight(bool spot)
    {
        var o = new GameObject(spot ? "聚光灯" : "点光源")
        {
            Position = camera.Position + camera.Forward * 2,
            Rotation = new(camera.Pitch / GameObject.Rad, -camera.Yaw / GameObject.Rad, 0)
        };
        o.Components.Add(spot ? new SpotLightComponent() : new PointLightComponent());
        lockedObject = null;
        Insert(o);
    }

    void EditEnvironment(Action<EnvironmentComponent>? change = null)
    {
        var sun = Light;
        var env = sun.Components.OfType<EnvironmentComponent>().FirstOrDefault();
        if (env == null || change != null)
        {
            Remember();
            if (env == null) sun.Components.Add(env = EnvironmentComponent.ForPreset(renderPipeline?.Preset ?? RenderPipelinePreset.BuiltIn));
            if (change != null) { env.Enabled = true; change(env); }
        }
        closedSections.Remove("环境与天空");
        lockedObject = null;
        Select(sun);
        ScrollToGraphics("环境与天空");
    }

    void ScrollToGraphics(string label)
    {
        // The section body is immediately after its header in the inspector stack.
        foreach (var panel in inspector.Children.OfType<StackPanel>())
        {
            if (!Equals(panel.Tag, label)) continue;
            var header = inspector.Children[inspector.Children.IndexOf(panel) - 1] as FrameworkElement;
            if (header != null) Dispatcher.BeginInvoke(() => { if (header.IsLoaded) header.BringIntoView(); });
            return;
        }
    }

    void GraphicsInspector(GameObject obj)
    {
        if (obj.Meshes.Count > 0) SlotInspector(obj);
        if (obj == Light && !obj.Components.Any(c => c is EnvironmentComponent))
            inspector.Children.Add(Btn(Caption("sliders", "环境与后处理"), "设置天空、阴影和镜头效果",
                () => EditEnvironment()).Margin(12, 4));
        foreach (var component in obj.Components)
        {
            switch (component)
            {
                case LocalLightComponent light:
                    LightInspector(obj, light);
                    break;
                case EnvironmentComponent env when obj == Light:
                    EnvironmentInspector(obj, env);
                    break;
                case LodGroupComponent lod:
                    var group = GraphicsSection(obj, lod, "cube", "多级细节与虚拟几何", "LOD");
                    var toggle = Tick(lod.VirtualGeometry, () =>
                    {
                        Remember();
                        lod.VirtualGeometry = !lod.VirtualGeometry;
                        RebuildInspector();
                    });
                    toggle.ToolTip = SceneComponentField.Describe(lod, nameof(lod.VirtualGeometry))?.Hint;
                    Property(group, "虚拟几何", toggle);
                    if (lod.VirtualGeometry)
                    {
                        Range(group, "像素误差", lod.PixelError, LodGroupComponent.MinPixelError,
                            LodGroupComponent.MaxPixelError, v => lod.PixelError = v);
                        group.Children.Add(Text("静态网格的像素误差越小，细节越多", Muted, 10.5).Margin(0, 3));
                    }
                    Range(group, "中景距离", lod.MediumDistance, 0, 150, v => lod.MediumDistance = v);
                    Range(group, "远景距离", lod.FarDistance, 0, 350, v => lod.FarDistance = v);
                    Range(group, "剔除距离", lod.CullDistance, 0, 350, v => lod.CullDistance = v);
                    group.Children.Add(Text("距离单位为米，剔除距离 0 表示关闭", Muted, 10.5).Margin(0, 3));
                    break;
            }
        }
    }

    StackPanel GraphicsSection(GameObject obj, Component component, string icon, string title, string english)
    {
        var body = Section(icon, title, english);
        body.Tag = title;
        var remove = Tool("trash", "移除组件", () => { Remember(); obj.Components.Remove(component); RebuildInspector(); });
        var enable = Tick(component.Enabled, () => { Remember(); component.Enabled = !component.Enabled; RebuildInspector(); });
        Property(body, "启用", Docked(null, remove, enable));
        return body;
    }

    void LightInspector(GameObject obj, LocalLightComponent light)
    {
        var (title,english) = light switch
        {
            SpotLightComponent => ("聚光灯", "Spot Light"),
            RectLightComponent => ("矩形面光源", "Rect Light"),
            _ => ("点光源", "Point Light")
        };
        var body = GraphicsSection(obj, light, "lamp", title, english);
        ColorField(body, "颜色", light.Color, c => light.Color = c);
        Field(body,"灯组",light.LightGroup,v=>light.LightGroup=(string)v);
        Field(body,"光强单位",light.IntensityUnit,v=>light.IntensityUnit=(LightIntensityUnit)v);
        Field(body,"亮度",light.Intensity,v=>light.Intensity=Math.Max(0,(float)v));
        Range(body,"色温 (K)，0 关闭",light.TemperatureKelvin,0,25000,v=>light.TemperatureKelvin=v);
        if (light is not RectLightComponent)
            Range(body,"灯泡半径 (m)",light.SourceRadius,0,5,v=>light.SourceRadius=v);
        Field(body,"阴影优先级",light.ShadowPriority,v=>light.ShadowPriority=Math.Clamp((int)v,-100,100));
        Field(body,"烘焙参与",light.BakeMode,v=>light.BakeMode=(LightBakeMode)v);
        InspectAsset(body,obj,light,nameof(light.IesPath),light.IesPath);
        Range(body, "范围 (m)", light.Range, .01f, 100, v => light.Range = v);
        Property(body, "投射阴影", Tick(light.CastShadows, () =>
        {
            Remember();
            light.CastShadows = !light.CastShadows;
            RebuildInspector();
        }));
        if (light is SpotLightComponent cone)
        {
            Range(body, "内锥角", cone.InnerAngle, 0, 175, v => cone.InnerAngle = v);
            Range(body, "外锥角", cone.OuterAngle, 1, 179, v => cone.OuterAngle = v);
            InspectAsset(body, obj, cone, nameof(cone.CookiePath), cone.CookiePath);
            body.Children.Add(Text("沿局部 −Z 照射，旋转物体可改变方向", Muted, 10.5).Margin(0, 3));
        }
        if (light is RectLightComponent rectangle)
        {
            Range(body, "宽度 (m)", rectangle.Width, .01f, 100, v => rectangle.Width = v);
            Range(body, "高度 (m)", rectangle.Height, .01f, 100, v => rectangle.Height = v);
            Range(body,"遮扉半角 (°)",rectangle.BarnDoorAngle,0,89,v=>rectangle.BarnDoorAngle=v);
            Range(body,"遮扉长度 (m)",rectangle.BarnDoorLength,0,10,v=>rectangle.BarnDoorLength=v);
            body.Children.Add(Text("沿局部 −Z 照射，旋转物体可改变方向", Muted, 10.5).Margin(0, 3));
        }
        if (scene.Objects.Sum(o => o.Components.OfType<LocalLightComponent>().Count(l => l.Enabled && o.ActiveInHierarchy))
            > Renderer.MaxLocalLights)
            body.Children.Add(Text($"最多选取 {Renderer.MaxLocalLights} 个活动局部光源参与渲染", Accent, 11));
    }

    void EnvironmentInspector(GameObject obj, EnvironmentComponent env)
    {
        var body = GraphicsSection(obj, env, "sun", "环境与天空", "Sky / IBL");
        MapField(body, "全景贴图", env.Panorama, t => env.Panorama = t, true);
        if (env.Panorama != null)
            Range(body, "水平旋转", env.SkyRotation, -180, 180, v => env.SkyRotation = v);
        Range(body, "天空亮度", env.SkyBrightness, 0, 4, v => env.SkyBrightness = v);
        Range(body, "环境光", env.Ambient, 0, 4, v => env.Ambient = v);
        Field(body,"间接光射线预算",env.BounceRayBudget,v=>env.BounceRayBudget=Math.Clamp((int)v,0,768));
        Range(body, "全局光照", env.GlobalIllumination, 0, 2, v => env.GlobalIllumination = v);
        Field(body, "自定义太阳光", env.SunRadiance.HasValue,
            enabled => env.SunRadiance = (bool)enabled ? new Vector3(4.3f, 4.15f, 3.95f) : null);
        if (env.SunRadiance is { } radiance)
            Field(body, "线性 RGB", radiance, rgb => env.SunRadiance = Vector3.Max((Vector3)rgb, Vector3.Zero));
        ColorField(body, "雾色叠加", env.FogTint, c => env.FogTint = c);
        Range(body, "雾密度", env.FogDensity, 0, 15, v => env.FogDensity = v);
        Property(body, "级联阴影", Tick(env.Cascades, () => { Remember(); env.Cascades = !env.Cascades; RebuildInspector(); }));
        Property(body, "GPU 实例", Tick(env.Instancing, () => { Remember(); env.Instancing = !env.Instancing; RebuildInspector(); }));
        var effects = Section("sliders", "后处理", "Post Effects");
        Range(effects, "曝光 EV", env.Exposure, -4, 4, v => env.Exposure = v);
        Range(effects, "泛光", env.Bloom, 0, 3, v => env.Bloom = v);
        Range(effects, "环境遮蔽", env.AmbientOcclusion, 0, 2, v => env.AmbientOcclusion = v);
        Range(effects, "反射 SSR", env.Reflections, 0, 1, v => env.Reflections = v);
        Range(effects, "饱和度", env.Saturation, 0, 2, v => env.Saturation = v);
        Range(effects, "对比度", env.Contrast, .1f, 2, v => env.Contrast = v);
        Range(effects, "色温偏移", env.Temperature, -1, 1, v => env.Temperature = v);
        Range(effects, "暗角", env.Vignette, 0, 3, v => env.Vignette = v);
        var lens = Section("camera", "景深", "Depth of Field");
        Range(lens, "焦距 (m)", env.FocusDistance, .05f, 100, v => env.FocusDistance = v);
        Range(lens, "模糊半径", env.Aperture, 0, 16, v => env.Aperture = v);
        lens.Children.Add(Text("模糊半径为 0 时关闭景深", Muted, 10.5).Margin(0, 3));
    }

    void SlotInspector(GameObject obj)
    {
        int index = graphicsSlot = Math.Clamp(graphicsSlot, 0, obj.Meshes.Count - 1);
        var mesh = obj.Meshes[index];
        var material = mesh.Material;
        var body = Section("material", "独立材质槽", "Slots", () =>
        {
            if (!obj.MaterialSlots.ContainsKey(index)) return;
            Remember(); obj.MaterialSlots.Remove(index); RebuildInspector();
        });
        body.Tag = "独立材质槽";
        string SlotName(int i) => $"{i + 1:D2}   {obj.Meshes[i].Material.Name}" + (obj.MaterialSlots.ContainsKey(i) ? "  •" : "");
        var chooser = Btn(Docked(null, Icon("down", Soft, 13), Text(SlotName(index))), "切换材质槽", () => { });
        chooser.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        chooser.Background = B(Dark);
        chooser.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = chooser, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            for (int i = 0; i < obj.Meshes.Count; i++)
            {
                int captured = i;
                var item = new MenuItem { Header = SlotName(i), IsChecked = i == index };
                item.Click += (_, _) => { graphicsSlot = captured; RebuildInspector(); };
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        };
        body.Children.Add(chooser.Margin(0, 3));
        var slot = obj.MaterialSlots.GetValueOrDefault(index);
        if (slot == null)
        {
            body.Children.Add(Btn(Caption("plus", "独立编辑此槽"), "单独控制这个网格的材质和贴图", () =>
            {
                Remember(); obj.MaterialSlots[index] = new MaterialSlot(); RebuildInspector();
            }).Margin(0, 3));
            return;
        }
        var tint = slot.Tint ?? obj.Tint;
        var tintField = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        void RefreshTint()
        {
            var originalTint = slot.Tint;
            var current = originalTint ?? obj.Tint;
            var initial = ColorPicker.Hex(current, current.W != 1);
            tintField.Content = ColorPicker.Field(initial, true, hex =>
            {
                Remember();
                slot.Tint = UiRichText.SceneColor(hex);
                RebuildInspector();
            }, hex => slot.Tint = hex == initial ? originalTint : UiRichText.SceneColor(hex));
        }
        RefreshTint();
        Property(body, "颜色", tintField);
        Field(body, "表面模型", slot.Surface?.Model ?? SurfaceModel.Inherit, value =>
            slot.Surface = (SurfaceModel)value == SurfaceModel.Inherit ? null : new() { Model = (SurfaceModel)value });
        if (slot.Surface is { } settings)
        {
            var model = settings.Model == SurfaceModel.Inherit ? (SurfaceModel)material.Kind : settings.Model;
            if (model != SurfaceModel.Water)
            {
                Range(body, "纹理变化", settings.GrainStrength ?? SurfaceSettings.DefaultGrain(model), 0, 1,
                    v => slot.Surface = slot.Surface! with { GrainStrength = v });
                Field(body, "纹理频率", settings.GrainScale ?? SurfaceSettings.DefaultScale(model),
                    v => slot.Surface = slot.Surface! with { GrainScale = (Vector2)v }, positive: true);
                Field(body, "透光 RGB", settings.Transmission ?? SurfaceSettings.DefaultTransmission(model),
                    v => slot.Surface = slot.Surface! with { Transmission = Vector3.Max((Vector3)v, Vector3.Zero) });
            }
            if (model == SurfaceModel.Lamp)
                Range(body, "灯光半径", settings.LampRadius ?? 1.4f, 0, 20, v => slot.Surface = slot.Surface! with { LampRadius = v });
            Field(body, "覆盖反射强度", settings.Reflection.HasValue,
                enabled => slot.Surface = slot.Surface! with { Reflection = (bool)enabled ? .83f : null });
            if (settings.Reflection is { } reflection)
                Range(body, "屏幕反射", reflection, 0, 1, v => slot.Surface = slot.Surface! with { Reflection = v });
        }
        Field(body, "透明模式", slot.AlphaMode, value => slot.AlphaMode = (MaterialAlphaMode)value);
        if (slot.AlphaMode != MaterialAlphaMode.Opaque)
            Range(body, "不透明度", tint.W, 0, 1, v =>
            {
                slot.Tint = (slot.Tint ?? obj.Tint) with { W = v };
                RefreshTint();
            });
        if (slot.AlphaMode == MaterialAlphaMode.Mask)
            Range(body, "裁剪阈值", slot.AlphaCutoff, 0, 1, v => slot.AlphaCutoff = v);
        var faces = Btn((slot.DoubleSided switch { true => "双面", false => "单面", null => "自动" }) + "   ▾", "背面剔除", () => { });
        void SetFaces(bool? value) { Remember(); slot.DoubleSided = value; RebuildInspector(); }
        faces.Click += (_,_) => Menu(faces, ("自动", "", () => SetFaces(null)),
            ("单面", "", () => SetFaces(false)), ("双面", "", () => SetFaces(true)));
        Property(body, "渲染面", faces);
        Range(body, "金属度", slot.Metallic >= 0 ? slot.Metallic : obj.Metallic >= 0 ? obj.Metallic : material.Metallic,
            0, 1, v => slot.Metallic = v);
        Range(body, "粗糙度", slot.Roughness >= 0 ? slot.Roughness : obj.Roughness >= 0 ? obj.Roughness : material.Roughness,
            0, 1, v => slot.Roughness = v);
        Range(body, "自发光", slot.Emission >= 0 ? slot.Emission : material.Emission, 0, 8, v => slot.Emission = v);
        MapField(body, "基础色", slot.Albedo, v => slot.Albedo = v, fallback: mesh.BaseColorBgra != null ? "模型贴图" : "未指定");
        MapField(body, "法线贴图", slot.Normal, v => slot.Normal = v, srgb: false);
        if (slot.Normal != null) Range(body, "法线强度", slot.NormalStrength, 0, 3, v => slot.NormalStrength = v);
        MapField(body, "ORM 贴图", slot.Orm, v =>
        {
            slot.Orm = v;
            if (v != null && slot.Metallic < 0) slot.Metallic = 1;
            if (v != null && slot.Roughness < 0) slot.Roughness = 1;
        }, srgb: false);
        if (slot.Orm != null)
            body.Children.Add(Text("R 遮蔽    G 粗糙度    B 金属度", Muted, 10.5));
        Range(body, "平铺 U", slot.Tiling.X, .01f, 16, v => slot.Tiling = new(v, slot.Tiling.Y));
        Range(body, "平铺 V", slot.Tiling.Y, .01f, 16, v => slot.Tiling = new(slot.Tiling.X, v));
        Range(body, "偏移 U", slot.Offset.X, -1, 1, v => slot.Offset = new(v, slot.Offset.Y));
        Range(body, "偏移 V", slot.Offset.Y, -1, 1, v => slot.Offset = new(slot.Offset.X, v));
    }

    void ColorField(StackPanel panel, string label, Vector3 value, Action<Vector3> change)
    {
        var original = ColorPicker.Hex(new(value, 1), false);
        Vector3 Read(string hex)
        {
            var rgb = UiRichText.SceneColor(hex);
            return hex == original ? value : new(rgb.X, rgb.Y, rgb.Z);
        }
        Property(panel, label, ColorPicker.Field(original, false, hex =>
        {
            Remember();
            change(Read(hex));
            RebuildInspector();
        }, hex => change(Read(hex))));
    }

    void MapField(StackPanel body, string label, TextureMap? map, Action<TextureMap?> change, bool sky = false,
        string fallback = "未指定", bool srgb = true)
    {
        FileField(body, label, map?.Name, sky ? PanoramaFormats : MapFormats, path =>
        {
            var replacement = path == null ? null : ReadMap(path, sky);
            Remember();
            change(replacement);
            RebuildInspector();
        }, embedded: true, placeholder: sky ? "程序天空" : fallback,
            hint: map == null ? "像素数据随场景保存" : $"{map.Width} × {map.Height}");
        if (map is not { Valid: true, Radiance: false }) return;
        if (map.Compression != TextureCompression.None)
        {
            Property(body, "显存格式", Text($"{map.Compression} · {map.StoredByteCount / 1024d:N1} KiB", Muted, 11));
            return;
        }
        bool supported = (map.Width | map.Height) % 4 == 0;
        var compress = Btn("压缩为 BC1 / BC3", supported
            ? "按透明度自动选择有损压缩格式，可撤销。原图片文件不变。"
            : "需要宽高均为 4 的倍数。", () => { });
        compress.IsEnabled = supported;
        compress.Click += async (_,_) =>
        {
            compress.IsEnabled = false;
            try
            {
                var result = await Task.Run(() => map.Compress(srgb));
                // A selection change, undo or scene reload may have retired this slot.
                if (!compress.IsLoaded || playing) return;
                Remember();
                change(result);
                RebuildInspector();
            }
            catch (Exception error) { Report(error); }
            finally { compress.IsEnabled = true; }
        };
        Property(body, "贴图压缩", compress);
    }

    static readonly string[] MapFormats = [".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff"];
    static readonly string[] PanoramaFormats = [".hdr", .. MapFormats];

    void ImportPanorama()
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择经纬全景图 · 建议宽高 2∶1",
            Filter = "全景图|" + string.Join(";", PanoramaFormats.Select(ext => "*" + ext))
        };
        if (dialog.ShowDialog(this) != true) return;
        ProjectAction(() =>
        {
            var map = ReadMap(dialog.FileName, true);
            EditEnvironment(e => e.Panorama = map);
        });
    }

    static TextureMap ReadMap(string path, bool sky)
    {
        using var stream = File.OpenRead(path);
        if (sky && Path.GetExtension(path).Equals(".hdr", StringComparison.OrdinalIgnoreCase))
            return RadiancePanorama.Read(stream, Path.GetFileName(path));
        var source = new BitmapImage();
        source.BeginInit();
        source.StreamSource = stream;
        source.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        source.CacheOption = BitmapCacheOption.OnLoad;
        source.EndInit();
        BitmapSource image = source;
        double scale = (sky ? 4096d : 2048d) / Math.Max(source.PixelWidth, source.PixelHeight);
        if (scale < 1) image = new TransformedBitmap(image, new ScaleTransform(scale, scale));
        image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var bgra = new byte[checked(image.PixelWidth * image.PixelHeight * 4)];
        image.CopyPixels(bgra, image.PixelWidth * 4, 0);
        return new TextureMap(Path.GetFileName(path), image.PixelWidth, image.PixelHeight, bgra);
    }
}
