using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class TextileChecks
{
    public static void Run()
    {
        foreach(bool warp in new[]{true,false})
        {
            using var gpu=new Renderer(warp);
            if(!warp && gpu.IsSoftware) continue;
            Check(gpu);
        }
    }

    static void Check(Renderer gpu)
    {
        void Require(bool pass,string name)
        {
            if (!pass) throw new InvalidOperationException(gpu.DeviceName+" "+name);
        }
        var scene=World.Create(true);
        var cloth=new GameObject("two layers");
        var vertices=new List<Vertex>();
        void Layer(float z,Vector4 color)
        {
            vertices.Add(new(new(-.8f,-.8f,z),Vector3.UnitZ,color,new(0,0)));
            vertices.Add(new(new(.8f,-.8f,z),Vector3.UnitZ,color,new(1,0)));
            vertices.Add(new(new(0,.8f,z),Vector3.UnitZ,color,new(.5f,1)));
        }
        Layer(.25f,new(1,0,0,.6f));
        Layer(-.25f,new(0,1,0,.6f));
        int[] indices=[0,1,2,3,4,5];
        cloth.Meshes.Add(new Mesh(vertices.ToArray(),indices,new("fold",Emission:1)));
        cloth.MaterialSlots[0]=new MaterialSlot{AlphaMode=MaterialAlphaMode.Blend,Emission=1,
            DoubleSided=true,Finish=new MaterialFinish { FiberScatter=.5f }};
        cloth.Add(new ClothComponent {PinTop=false,Gravity=.1f,WindInfluence=0});
        scene.AddObject(cloth);
        scene.Start();
        scene.Update(1f/60);
        Require(cloth.Meshes[0].IsDeformed,"cloth did not publish its streamed pose");
        const int size=96;
        var eye=new Vector3(0,0,5);
        var frame=new RenderFrame(size,size,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
            Matrix4x4.CreateOrthographic(4,4,.1f,25),eye,Vector3.UnitZ,1,1,false,false,false,null)
            {Pipeline=new RenderPipelineAsset(RenderPipelinePreset.HDRP){PerformanceMode=RenderPerformance.High60,PostProcessing=false}};
        int Pixel()
        {
            var image=gpu.Render(scene,frame);
            int i=(size+1)*size*2;
            return image[i+2]-image[i+1];
        }
        int on=Pixel();
        Require(gpu.SortedFabricTriangles==2 && gpu.SortedFabricDraws==1,"missing sorted draw");
        gpu.SortFabricTriangles=false;
        int off=Pixel();
        Require(on>off+4 && gpu.SortedFabricTriangles==0,"transparent compositing did not change");
        gpu.SortFabricTriangles=true;
        Require(Pixel()==on,"reused index buffer changed result");
        frame=frame with {CameraPosition=-eye,View=Matrix4x4.CreateLookAt(-eye,Vector3.Zero,Vector3.UnitY)};
        Pixel();
        Require(gpu.SortedFabricTriangles==0,"already ordered mesh should not upload again");
        cloth.MaterialSlots[0].Finish=null;
        frame=frame with {CameraPosition=eye,View=Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY)};
        Pixel();
        Require(gpu.SortedFabricTriangles==0 && indices.SequenceEqual(new[]{0,1,2,3,4,5}),"non-woven draw or immutable source changed");
        Console.WriteLine($"PASS {gpu.DeviceName} transparent cloth, R-G {off} -> {on}, reverse camera, bypass, authored indices preserved");
    }
}
