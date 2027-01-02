using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using AlphaMode = SharpGLTF.Schema2.AlphaMode;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    Color CenterPixel()
    {
        view.FlushFrame();
        var image = view.EngineBitmap ?? throw new InvalidDataException("未收到引擎图像。" + view.RenderError);
        return SamplePixel(image, image.PixelWidth/2, image.PixelHeight/2);
    }

    static Color SamplePixel(BitmapSource image, int x, int y)
    {
        byte[] pixel = new byte[4];
        image.CopyPixels(new Int32Rect(x,y,1,1), pixel, 4, 0);
        return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
    }

    void CheckEnginePreview()
    {
        static void Verify(bool ok,string label)
        {
            if (!ok) throw new InvalidDataException("引擎预览检查失败 · "+label);
        }
        // Exercise async GPU presentation without using the blocking capture path.
        var limit=System.Diagnostics.Stopwatch.StartNew();
        while(view.EngineBitmap==null && view.EngineActive && limit.Elapsed.TotalSeconds<10)
        {
            Thread.Sleep(5);
            Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        Verify(view.EngineBitmap!=null,"async "+view.RenderError);
        var pipeline=view.Pipeline;
        var current=CurrentMaterial;
        Look(0,0);
        view.Fit();
        var at=view.Project(Vector3.Zero);
        Verify(view.Pick(at)!=null && view.Pick(new Point(0,0))==null,"pick");
        var color=CenterPixel();
        Verify(color.A==255 && SamplePixel(view.EngineBitmap!,0,0).A==0,"composite alpha");
        var normal=ModelTexture.Encode(new TextureMap("normal",1,1,[172,128,244,255]));
        var orm=ModelTexture.Encode(new TextureMap("orm",1,1,[245,25,20,255]));
        PreviewMaterial(current with { Metallic=.95f });
        var bare=CenterPixel();
        PreviewMaterial(current with { Metallic=.95f, MetallicRoughness=orm, Occlusion=orm });
        var mapped=CenterPixel();
        Verify(bare!=mapped,"ORM");
        var displayed=view.EngineBitmap!;
        view.Shading=SceneViewMode.WorldNormal;
        view.RequestFrame();
        limit.Restart();
        Color AsyncCenter() => SamplePixel(displayed,displayed.PixelWidth/2,displayed.PixelHeight/2);
        while(view.EngineActive && AsyncCenter()==mapped && limit.Elapsed.TotalSeconds<10)
        {
            Thread.Sleep(5);
            Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        var asyncNormal=AsyncCenter();
        Verify(displayed==view.EngineBitmap && asyncNormal!=mapped && SamplePixel(displayed,0,0).A==0,
            "async bitmap reuse and alpha "+view.RenderError);
        var direct=CenterPixel();
        Verify(direct==asyncNormal,"async and capture disagree");
        PreviewMaterial(current with { Normal=normal });
        Verify(CenterPixel()!=direct,"tangent normal");
        view.Shading=SceneViewMode.Lit;
        PreviewMaterial(current with { Alpha=AlphaMode.BLEND, BaseColor=current.BaseColor with { W=.4f } });
        Verify(CenterPixel().A is >=99 and <=105,"blend coverage");
        PreviewMaterial(current with { Alpha=AlphaMode.MASK, BaseColor=current.BaseColor with { W=.1f } });
        Verify(CenterPixel().A==0,"masked cutout");
        view.RefreshMaterials();
        Verify(CenterPixel()==color && !Modified,"cancel preview");
        foreach(var preset in Enum.GetValues<RenderPipelinePreset>())
        {
            view.Configure(RenderPipelineAsset.ForPreset(preset));
            Verify(CenterPixel().A==255 && SamplePixel(view.EngineBitmap!,0,0).A==0,"pipeline "+preset);
        }
        view.Configure(pipeline with { PostProcessing=false });
        Verify(CenterPixel().A==255 && SamplePixel(view.EngineBitmap!,0,0).A==0,"post disabled");
        view.Configure(pipeline);
        view.EngineEnabled=false;
        Render();
        UpdateLayout();
        Verify(view.Pick(at)!=null,"simple preview");
        view.EngineEnabled=true;
        Render();
        Verify(CenterPixel()==color,"resume engine");
        Console.WriteLine("PASS async engine, alpha, hit test, ORM, normals, all render presets, fallback and resume");
    }
}
