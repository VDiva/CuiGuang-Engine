using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using CuiGuang.PlayKit;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;
using CuiGuang.Rendering;

namespace CuiGuang.Editor;

partial class Studio
{
    async Task CheckArtPanels(string directory)
    {
        // Exercise the real controls including async device creation, not just a RenderFrame.
        var window = new Window
        {
            Width = 1440, Height = 832, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            Left = -16000, Top = -16000, ShowActivated = false, ShowInTaskbar = false, Owner = this,
            Background = Kit.B(Kit.Bg)
        };
        async Task Capture(FrameworkElement page, string name)
        {
            window.Content = page;
            window.UpdateLayout();
            static IEnumerable<DependencyObject> Walk(DependencyObject node)
            {
                yield return node;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                    foreach (var item in Walk(VisualTreeHelper.GetChild(node,i))) yield return item;
            }
            var preview = Walk(page).OfType<EnginePreview>().Single();
            var output = preview.Children.OfType<Image>().First();
            for (int i = 0; i < 1200 && output.Source == null; i++) await Task.Delay(50);
            if (output.Source == null || !preview.IsVisible)
                throw new InvalidOperationException(name + " 无渲染结果 · " + preview.Children.OfType<TextBlock>().First().Text);
            window.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)page.ActualWidth, (int)page.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(page);
            preview.Compare();
            if (!preview.Comparing) throw new InvalidOperationException(name + " 对比图未定格");
            preview.Compare();
            if (preview.Comparing) throw new InvalidOperationException(name + " 对比图未关闭");
            if(page is GraphPanel)
            {
                var lamp=preview.AddLamp();
                preview.MoveLamp(lamp,new(1,1,1));preview.RemoveLamp(lamp);
                preview.RotateSky(30,.75f);
                var alphaPath=Path.Combine(directory,"preview-transparent.png");
                preview.SavePng(alphaPath);
                using var stream=File.OpenRead(alphaPath);
                var result=new FormatConvertedBitmap(BitmapFrame.Create(stream),PixelFormats.Bgra32,null,0);
                var check=new byte[4];
                result.CopyPixels(new Int32Rect(0,0,1,1),check,4,0);
                if(check[3]!=0)throw new InvalidOperationException("导出的 PNG 背景没有透明度");
                result.CopyPixels(new Int32Rect(512,512,1,1),check,4,0);
                if(check[3]<200)throw new InvalidOperationException("导出的 PNG 缺少模型");
            }
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(directory,name+".png"));
            png.Save(file);
            window.Content = null;
        }
        try
        {
            window.Show();
            using var panel = new GraphPanel(MaterialAsset.Create(),"动态材质");
            panel.ReplaceGraph(GraphPanel.MaterialTemplates().Single(t => t.Title == "霓虹流线").Graph);
            await Capture(panel,"material-editor");
            var path = Path.Combine(directory,"helix.cgfx");
            FxPresets.Create(6).Save(path);
            var particle = new EffectsPanel(path);
            particle.PauseAt(1.45f);
            particle.ShowGamePreview();
            await Capture(particle,"particle-editor");
            if (particle.IsDirty) throw new InvalidOperationException("切换游戏预览不应改动资源。");
        }
        finally { window.Close(); }
    }

    // Runs with --check --art. Use a throwaway directory. Exercises both graphs and the actual GPU passes.
    static void CheckArt(string directory)
    {
        static void Require(bool valid, string name)
        {
            if (!valid) throw new InvalidOperationException("创作工具检查失败 · " + name);
        }
        var entries = GraphPanel.MaterialTemplates().ToArray();
        foreach (var item in entries)
        {
            item.Graph.Validate();
            Require(item.Graph.BuildSlot(null, 64).Albedo?.Valid == true, item.Title);
        }
        var graph = entries.Single(e => e.Title == "星环").Graph;
        var surface = graph.BuildSlot(null);
        var asset = new MaterialAsset(Vector4.One, 0, .5f, new() { [0] = surface }) { Graphs = new() { [0] = graph } };
        var matPath = Path.Combine(directory, "rings.cgmat");
        var fxPath = Path.Combine(directory, "rings.cgfx");
        asset.Save(matPath);
        var material = MaterialAsset.Load(matPath);
        Require(material.Slots[0].Animation == graph.Animation && material.Graphs[0].Nodes.Any(n => n.Pinned), "动画与收藏参数往返");

        var effect = new FxGraph();
        var layer = effect.Add("星环", FxStyle.Glow);
        layer.Emit.Burst = 1;
        layer.Emit.Speed = 2;
        layer.Emit.Rate = 0;
        layer.Emit.Lifetime = 2;
        layer.Emit.Shape = FxShape.Point;
        layer.Draw.Scale = 1.2f;
        FxMaterialBinding.Bind(layer.Draw, matPath, fxPath);
        Require(layer.Draw.MaterialPath == "rings.cgmat" && layer.Draw.Texture?.Width == 256, "相对路径和粒子纹理");
        Require(layer.Draw.Texture!.Bgra[3] == 0 && layer.Draw.Texture.Bgra[(128*256+128)*4+3] == 255, "粒子边缘渐隐");
        effect.Save(fxPath);
        var reloaded = FxGraph.Load(fxPath);
        var particle = FxSampler.At(reloaded, .5f).Single();
        Require(particle == FxSampler.At(reloaded, .5f).Single() && particle.EmissionScale != 1 && particle.Opacity < 1, "粒子调制与可复现性");
        var snapshot = reloaded.Layers[0].Draw;
        FxMaterialBinding.Unbind(snapshot);
        Require(snapshot.Texture != null && snapshot.MaterialPath == "" && FxSampler.At(reloaded,.5f).Single().EmissionScale == 1, "解除关联保留贴图");

        const int side = 240;
        var world = new Scene();
        var studioLight = new GameObject("预览环境");
        studioLight.Add(new EnvironmentComponent { SkyBrightness = .035f, Ambient = .25f, Bloom = 0 });
        world.Objects.Add(studioLight);
        var target = World.Primitive("四边形");
        world.Objects.Add(target);
        var slot = target.MaterialSlots[0] = surface.Clone();
        slot.DoubleSided = true;
        var eye = new Vector3(0,0,1.5f);
        var frame = new RenderFrame(side, side, Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
            Matrix4x4.CreatePerspectiveFieldOfView(.8f,1,.01f,100), eye, Vector3.UnitZ, 2, 0, false,false,false,null);
        using var device = new Renderer(true);
        byte[] Render(float time = 0) => device.Render(world, frame with { Time = time }).ToArray();
        void Image(string name, byte[] pixels)
        {
            var bitmap = BitmapSource.Create(side,side,96,96,PixelFormats.Bgra32,null,pixels,4*side);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(directory, name + ".png"));
            encoder.Save(file);
        }
        static int Delta(byte[] a, byte[] b) => a.Zip(b, (x, y) => Math.Abs(x - y)).Count(v => v > 8);
        slot.Animation = null;
        slot.Emission = 0;
        var baseline = Render();
        slot.Animation = new SurfaceAnimation(new(.31f,0),.15f);
        Require(Delta(baseline, Render(.5f)) > 1000, "时间驱动 UV");
        slot.Animation = new SurfaceAnimation(Vector2.Zero, Dissolve: 1);
        var dissolved = Render();
        target.Enabled = false;
        var empty = Render();
        Require(Delta(dissolved,empty) < 100 && Delta(empty,baseline) > 1000,"溶解裁剪");
        target.Enabled = true;
        slot.Animation = new SurfaceAnimation(Vector2.Zero, PulseHz: 1);
        slot.EmissionMap = new TextureMap("红色测试", 1, 1, [0,0,255,255]);
        slot.Emission = 3;
        var bright = Render();
        Require(Delta(bright, Render(.5f)) > 1000, "发光贴图与呼吸");
        slot.EmissionMap = null;
        slot.Emission = surface.Emission;
        Image("rings", Render());
        target.Enabled = false;
        var sceneFx = new SceneParticles();
        sceneFx.Preview(effect,.01f);
        var composed = device.RenderParticles(world,frame,sceneFx);
        Require(device.LastSubmittedParticles == 1 && device.LastParticleBatches > 0 && Delta(composed,empty) > 10, "实际游戏粒子渲染");
        Image("rings-particles",composed);
        ArtRuntimeChecks.Run(device,directory);
        File.WriteAllText(Path.Combine(directory,"art-check.txt"), $"{entries.Length} 个材质预设，资源往返、粒子绑定、动态表面和粒子绘制检查通过。");
    }
}
