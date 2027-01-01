using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelView
{
    // One pose, one scale and a fixed frame time for all three elevations.
    // Render directly from the workbench scene, without the editor overlays.
    internal BitmapSource Turnaround()
    {
        if(doc==null || doc.FaceCount==0) throw new InvalidOperationException("请先打开有可见面的模型。");
        if(!EngineActive) throw new InvalidOperationException("请切换到引擎渲染并退出权重显示。");
        FlushFrame();
        if(!EngineActive || renderer==null) throw new InvalidOperationException(RenderError??"引擎预览不可用。");

        const int width=768, height=1152;
        int samples=renderer.IsSoftware || !HighQuality ? 1 : 2;
        int w=width*samples, h=height*samples;
        var extent=Vector3.Zero;
        foreach(var v in vertices) extent=Vector3.Max(extent,Vector3.Abs(v-pivot));
        extent*=2*scale;
        float span=Math.Max(.001f,Math.Max(Math.Max(extent.X,extent.Z),extent.Y*width/height))*1.12f;
        var projection=Matrix4x4.CreateOrthographic(span,span*height/width,.01f,24);
        var frame=MakeFrame() with
        {
            Width=w, Height=h, Projection=projection, ToonOutlineWidth=samples,
            ViewMode=Core.SceneViewMode.Lit
        };
        var canvas=new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(canvas,BitmapScalingMode.HighQuality);
        var saved=(eye,right,up);
        try
        {
            using var dc=canvas.RenderOpen();
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(235,227,224),Color.FromRgb(224,213,209),90),
                null,new Rect(0,0,3*width,height));
            Vector3[] directions=[Vector3.UnitZ,Vector3.UnitX,-Vector3.UnitZ];
            for(int i=0;i<directions.Length;i++)
            {
                eye=directions[i];
                up=Vector3.UnitY;
                right=Vector3.Cross(up,eye);
                var camera=7*eye;
                var pixels=renderer.Render(scene,frame with
                {
                    CameraPosition=camera, View=Matrix4x4.CreateLookAt(camera,Vector3.Zero,up),
                    SunDirection=UpdateStudioLights()
                });
                var image=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
                dc.PushTransform(new TranslateTransform(i*width,0));
                ContactShadow(dc,pixels,w,h,samples);
                dc.DrawImage(image,new Rect(0,0,width,height));
                dc.Pop();
            }
        }
        finally
        {
            (eye,right,up)=saved;
            UpdateStudioLights();
            RequestFrame();
        }
        var result=new RenderTargetBitmap(3*width,height,96,96,PixelFormats.Pbgra32);
        result.Render(canvas);
        result.Freeze();
        return result;
    }

    // Approximate contact on the backdrop from the lowest opaque spans.
    // Each foot gets its own soft shadow. This never adds a plane to the model.
    static void ContactShadow(DrawingContext dc,byte[] pixels,int w,int h,int samples)
    {
        int bottom=h-1;
        for(;bottom>=0;bottom--)
        {
            int x=0;
            while(x<w && pixels[4*(bottom*w+x)+3]<128) x++;
            if(x<w) break;
        }
        if(bottom<0) return;
        var shade=new RadialGradientBrush(Color.FromArgb(113,60,34,26),Color.FromArgb(0,60,34,26));
        int start=-1;
        for(int x=0;x<=w;x++)
        {
            bool solid=false;
            if(x<w)
                for(int y=bottom;y>=Math.Max(0,bottom-10*samples);y--)
                    if(pixels[4*(y*w+x)+3]>=128) {solid=true;break;}
            if(solid && start<0) start=x;
            if(solid || start<0) continue;
            double radius=(x-start)*.5/samples;
            dc.DrawEllipse(shade,null,new Point((x+start)*.5/samples,(double)bottom/samples),radius*1.6+8,6+radius*.04);
            start=-1;
        }
    }
}
