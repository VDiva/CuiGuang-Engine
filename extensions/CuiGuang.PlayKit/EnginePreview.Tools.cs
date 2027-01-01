using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CuiGuang.PlayKit;

internal sealed partial class EnginePreview
{
    MaterialAsset? secondMaterial;
    RenderFrame? lastFrame;
    readonly List<GameObject> lamps=[];
    bool Continuous=>animate || Spin || secondMaterial!=null || renderer?.CompilingSurface==true;
    internal bool Spin {get;private set;}
    internal bool Heat {get;private set;}
    internal bool Overdraw {get;set;}
    internal bool Profile {get;set;}
    internal bool Compute {get;set;}=true;
    internal double ParticleFrameBudget {get;set;}
    internal FxQuality Quality {get=>particles.Quality;set=>particles.Quality=value;}
    internal GameObject? Subject=>model;
    internal int ActiveSlotIndex=>inContext?Math.Max(0,lastSlot):0;
    internal void ToggleSpin(){if(Spin)yaw+=(float)clock.Elapsed.TotalSeconds*.43f;else yaw-=(float)clock.Elapsed.TotalSeconds*.43f;Spin=!Spin;Request();}
    internal void ToggleHeat(){Heat=!Heat;Request();}
    internal void ToggleProfile(){Profile=!Profile;Request();}
    internal void SetComparison(MaterialAsset? other)
    {
        secondMaterial=other;reference.Source=null;captureNext=false;Request();
    }
    void RenderComparison(RenderFrame data)
    {
        var previous=asset;var surface=slot;
        try
        {
            asset=secondMaterial!;
            slot=asset.Slots.GetValueOrDefault(slotIndex)??asset.Slots.OrderBy(x=>x.Key).FirstOrDefault().Value;
            ApplyMaterial();
            var pixels=renderer!.Render(scene,data);
            if(reference.Source is not WriteableBitmap image || image.PixelWidth!=data.Width || image.PixelHeight!=data.Height)
            {
                image=new WriteableBitmap(data.Width,data.Height,96,96,PixelFormats.Bgra32,null);
                reference.Source=image;ClipReference();
            }
            image.WritePixels(new Int32Rect(0,0,data.Width,data.Height),pixels,data.Width*4,0);
        }
        finally{asset=previous;slot=surface;ApplyMaterial();}
    }

    internal void SavePng(string path)
    {
        if(lastFrame==null || renderer==null)throw new InvalidOperationException("请等待第一帧游戏渲染完成。");
        if(renderer.CompilingSurface)throw new InvalidOperationException("着色器编译中，请在预览更新后导出。");
        bool heat=renderer.MaterialHeatmap;
        try
        {
            renderer.MaterialHeatmap=false;
            const int edge=1024;
            var source=lastFrame with {Width=edge, Height=edge, TransparentBackground=true,
                Shadows=false, Grid=false, ViewMode=SceneViewMode.Lit,
                Projection=Matrix4x4.CreatePerspectiveFieldOfView(.78f,1,.001f,Math.Max(500,100*radius*zoom))};
            var pixels=renderer.Render(scene,source);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(edge,edge,96,96,PixelFormats.Bgra32,null,pixels,edge*4)));
            using var output=File.Create(path);png.Save(output);
        }
        finally{renderer.MaterialHeatmap=heat;Request();}
    }

    internal void Panorama(string? path)
    {
        TextureMap? map=null;
        if(path!=null)
        {
            using var stream=File.OpenRead(path);
            if(System.IO.Path.GetExtension(path).ToLowerInvariant()==".hdr")
                map=RadiancePanorama.Read(stream,System.IO.Path.GetFileName(path));
            else
            {
                var input=BitmapFrame.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
                int w=input.PixelWidth,h=input.PixelHeight;
                if(w>8192 || h>4096 || w<1 || h<1)throw new InvalidDataException("请使用 8192 × 4096 以内的全景图。");
                var converted=new FormatConvertedBitmap(input,PixelFormats.Bgra32,null,0);
                var pixels=new byte[checked(w*h*4)];
                converted.CopyPixels(pixels,w*4,0);
                map=new(System.IO.Path.GetFileName(path),w,h,pixels);
            }
        }
        EnvironmentLight().Panorama=map;
        Request();
    }
    EnvironmentComponent EnvironmentLight()
    {
        var env=scene.Objects.Select(o=>o.Get<EnvironmentComponent>()).FirstOrDefault(c=>c!=null);
        if(env!=null)return env;
        var sky=new GameObject("预览环境");scene.Objects.Add(sky);
        return sky.Add(new EnvironmentComponent());
    }
    internal EnvironmentComponent EnvironmentSettings=>EnvironmentLight();
    internal void RotateSky(float degrees,float intensity)
    {
        var env=EnvironmentLight();env.SkyRotation=degrees;env.SkyBrightness=intensity;Request();
    }
    internal IReadOnlyList<GameObject> Lamps=>lamps;
    internal GameObject AddLamp()
    {
        if(lamps.Count>=8)throw new InvalidOperationException("预览室可同时放置八盏补光灯。");
        var item=new GameObject("补光灯 "+(lamps.Count+1));
        int i=lamps.Count;
        item.Add(new PointLightComponent{Color=i%2==1?new(.42f,.74f,1):new(1,.8f,.62f),Range=radius*6,Intensity=radius*radius*14});
        scene.Objects.Add(item);lamps.Add(item);
        MoveLamp(item,new(i%2==1?1.5f:-1.5f,1.2f,1.1f));
        return item;
    }
    internal void RemoveLamp(GameObject lamp){lamps.Remove(lamp);scene.Objects.Remove(lamp);Request();}
    internal Vector3 LampPosition(GameObject lamp)=>(lamp.Position-focus)/radius;
    internal void MoveLamp(GameObject lamp,Vector3 relative){lamp.Position=focus+relative*radius;Request();}
    internal void LampColor(GameObject lamp,Vector3 rgb,float intensity)
    {
        if(lamp.Get<PointLightComponent>() is {} light){light.Color=rgb;light.Intensity=intensity;Request();}
    }

    string Diagnostics()
    {
        if(renderer==null)return "";
        if(fx)
        {
            var budget=Quality switch {FxQuality.Low=>400,FxQuality.Medium=>1000,FxQuality.High=>2500,_=>5200};
            string warning=renderer.LastSubmittedParticles>budget ? $"\n超过当前预览预算 {budget}，建议降低发射率或缩短寿命" : "";
            string hdr=Overdraw?"\n过度绘制 · 颜色越亮，重叠越多":"";
            if(renderer.CompilingSurface)hdr+="\n粒子材质编译中，正在显示烘焙贴图";
            if(renderer.GraphCompileError is {} failure)hdr+="\n材质回退 · "+failure[..Math.Min(failure.Length,150)];
            if(!Profile)return hdr+warning;
            var gpu=renderer.LastGpuTiming?.Total;
            return hdr+$"\n{Quality}  ·  LOD 剔除 {renderer.LastLodCulled}   灯 {renderer.LastParticleLights}   计算调度 {renderer.LastParticleDispatches}"+
                $"\nCPU 采样 {samplingMs:0.00} ms   "+(gpu.HasValue?$"GPU 整帧 {gpu:0.00} ms":"GPU 整帧 暂无计时")+
                $"\n粒子 GPU "+(renderer.LastParticleGpuMs is {} ms?$"{ms:0.00} ms":"待测")+
                $"   缓冲 {renderer.ParticleGpuBytes/1048576d:0.0} MiB   有效档 {renderer.EffectiveParticleQuality}"+
                $"\nGPU 发射 {renderer.LastGpuEmittedParticles}   排序 {renderer.LastGpuSortedParticles}   回退 {renderer.LastParticleFallbacks}   实时材质 {renderer.LiveMaterialBatches} 批"+
                $"\n预览预算 {renderer.LastSubmittedParticles} / {budget}"+warning;
        }
        if(renderer.CompilingSurface)return "\n正在编译着色器 · 暂用烘焙结果";
        if(renderer.GraphCompileError is {} error)return "\n已使用烘焙结果 · "+error[..Math.Min(200,error.Length)];
        if(Heat)return "\n相对复杂度 · 蓝低  绿中  黄高  红极高\n按纹理、节点运算和透明混合估算";
        if(!Profile)return "";
        return $"\n像素着色器 {renderer.SurfacePixelInstructions} 条指令 · {renderer.SurfaceTextureInstructions} 条纹理指令\n含场景光照，统计最近绘制的着色器"+
            $"\n实时图 {renderer.ResidentGraphs}   磁盘命中 {renderer.ShaderDiskHits}   编译 {renderer.ShaderCompilations}"+
            (renderer.LastGpuTiming is {} timing?$"   GPU 整帧 {timing.Total:0.00} ms":"");
    }
}
