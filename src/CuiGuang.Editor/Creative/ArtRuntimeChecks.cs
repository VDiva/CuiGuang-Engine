using System.Numerics;
using System.IO;
using CuiGuang.Core;
using CuiGuang.Rendering;
using CuiGuang.PlayKit.Effects;

namespace CuiGuang.Editor;

static class ArtRuntimeChecks
{
    internal static void Run(Renderer device,string directory)
    {
        var g=SurfaceGraph.Create();
        g.Nodes[0].Rgb=0x101649;
        g.Nodes[1].Rgb=0x18FBDB;
        g.Nodes[2].Kind=SurfaceNodeKind.Custom;
        g.Nodes[2].Expression="lerp(a,b,0.5+0.5*sin(time*3+uv.x*16+sin(uv.y*12)))";
        g.Nodes.Add(new(){Id=4,Kind=SurfaceNodeKind.Custom,A=1,B=2,Position=new(265,340),
            Expression="float3(0,sin(time*3+uv.x*6)*0.1,0)"});
        g.VertexInput=4;g.Emission=1.5f;
        var path=Path.Combine(directory,"Wave.cgmat");
        new MaterialAsset(Vector4.One,0,.42f,new(){[0]=g.BuildSlot(null)}){Graphs=new(){[0]=g}}.Save(path);
        var loaded=MaterialAsset.Load(path);
        var scene=new Scene();
        var subject=World.Primitive("四边形");
        scene.Objects.Add(subject);
        loaded.Apply(subject,"test");
        var slot=subject.MaterialSlots[0];slot.DoubleSided=true;
        if(slot.Shader is not {Dynamic:true,HasVertex:true})throw new InvalidDataException("加载时丢失着色器");
        var eye=new Vector3(0,0,1.7f);
        var frame=new RenderFrame(168,168,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
            Matrix4x4.CreatePerspectiveFieldOfView(.8f,1,.01f,100),eye,Vector3.UnitZ,1,0,false,false,false,null);
        byte[] Render(float time, RenderPath path=RenderPath.Forward)
        {
            var pixels=device.Render(scene,frame with{Time=time,Pipeline=new RenderPipelineAsset{Path=path}}).ToArray();
            if(device.GraphCompileError is {} error)throw new InvalidOperationException(error);
            if(device.SurfacePixelInstructions==0)throw new InvalidOperationException("未提取到 Shader 指令数量");
            return pixels;
        }
        foreach(var pathKind in new[]{RenderPath.Forward,RenderPath.Deferred})
        {
            var first=Render(0,pathKind);var second=Render(.85f,pathKind);
            if(first.Zip(second,(x,y)=>Math.Abs(x-y)).Count(d=>d>12)<1000)
                throw new InvalidOperationException(pathKind+" 着色器没有随时间变化");
            Console.WriteLine($"{pathKind} · {device.SurfacePixelInstructions} instructions / {device.SurfaceTextureInstructions} texture ops");
        }
        var initial=Render(.3f);
        long compiles=device.ShaderCompilations;
        g.Nodes[0].Rgb=0xFF1800;
        subject.MaterialSlots[0]=g.BuildSlot(null);subject.MaterialSlots[0].DoubleSided=true;
        if(initial.Zip(Render(.3f),(x,y)=>Math.Abs(x-y)).Count(d=>d>10)<500 || compiles!=device.ShaderCompilations)
            throw new InvalidOperationException("颜色调参需要更新画面并复用已编译的着色器");
        g.Nodes.Add(new(){Id=5,Kind=SurfaceNodeKind.DepthFade,Position=new(265,480)});
        g.AlphaInput=5;g.AlphaMode=MaterialAlphaMode.Blend;
        g.Nodes[0].Kind=SurfaceNodeKind.Texture;
        g.Nodes[0].Texture=new TextureMap("test",1,1,[10,40,215,255]);
        subject.MaterialSlots[0]=g.BuildSlot(null);subject.MaterialSlots[0].DoubleSided=true;
        Render(.5f);
        CheckParticles(device,directory,frame);
        Console.WriteLine("Live shader roundtrip, depth fade and texture bindings OK");
    }

    static void CheckParticles(Renderer device,string directory,RenderFrame frame)
    {
        var graph=GraphPanel.MaterialTemplates().Single(p=>p.Title=="星火渐变").Graph;
        string material=Path.Combine(directory,"Embers.cgmat"), file=Path.Combine(directory,"Pulse.cgfx");
        new MaterialAsset(Vector4.One,0,.5f,new(){[0]=graph.BuildSlot(null)}){Graphs=new(){[0]=graph}}.Save(material);
        var fx=new FxGraph();
        var layer=fx.Add("星火渐变",FxStyle.Glow);
        layer.Emit.Burst=1;layer.Emit.Speed=0;layer.Emit.Rate=0;layer.Emit.Lifetime=2;layer.Emit.Shape=FxShape.Point;
        layer.Draw.Scale=2f;
        FxMaterialBinding.Bind(layer.Draw,material,file);
        if(layer.Draw.Texture is not {} tex || tex.Bgra[3]!=0 || tex.Bgra[(tex.Height/2*tex.Width+tex.Width/2)*4+3]<230)
            throw new InvalidDataException("星火渐变的透明度应当从中心向外衰减。");
        fx.Save(file);
        var loaded=FxGraph.Load(file);
        var draw=loaded.Layers[0].Draw;
        if(draw.ParticleProgram?.UsesParticles!=true)throw new InvalidOperationException("未保留粒子材质图");
        var world=new Scene();
        var particles=new SceneParticles();
        byte[] Capture()
        {
            particles.Preview(loaded,.35f);
            var result=device.RenderParticles(world,frame,particles).ToArray();
            if(device.GraphCompileError!=null || device.LiveMaterialBatches!=1)
                throw new InvalidOperationException(device.GraphCompileError??"未使用实时粒子材质");
            return result;
        }
        var before=Capture();
        long count=device.ShaderCompilations;
        draw.MaterialX=1;draw.MaterialY=-1;draw.MaterialZ=-1;
        int changed=before.Zip(Capture(),(x,y)=>Math.Abs(x-y)).Count(d=>d>8);
        if(changed<30 || device.ShaderCompilations!=count)throw new InvalidOperationException("粒子材质参数更新失败 "+changed);
        File.WriteAllText(Path.Combine(directory,"dynamic-mat.txt"),$"PASS   changed={changed}   compilations={count}   disk hits={device.ShaderDiskHits}");
    }
}
