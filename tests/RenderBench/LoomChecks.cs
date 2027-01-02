using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class LoomChecks
{
    static void Require(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    public static void Run()
    {
        var cloth=new ClothComponent { Columns=5, Rows=5 };
        cloth.Paint(ClothMap.Wind,[new(.5f,.5f)],.36f,0);
        cloth.Paint(ClothMap.Distance,[new(.5f,.5f)],.36f,.12f);
        var copy=(ClothComponent)cloth.Clone();
        copy.Weights!.Wind[12]=2;
        Require(cloth.Weights!.Wind[12]==0 && cloth.Weights.Wind[0]==1 && cloth.Weights.Wind[11] is >0 and <1
            && cloth.Weights.Distance[0]==-1 && cloth.Weights.Distance[12]==.12f,"cloth falloff or clone");
        Console.WriteLine("PASS brush falloff, travel limits and independent cloth clone");

        var scene=World.Create(true);
        var cube=SceneObjectFactory.Create(scene,"cube");
        cube.Position=Vector3.Zero;
        var sdf=cube.Add(new MeshDistanceFieldComponent {Resolution=32});
        sdf.Bake(cube);
        Require(sdf.Ready && sdf.Distance(Vector3.Zero)<0 && sdf.Distance(new(10))>0,"closed distance field");
        sdf.FillInterior=false;
        sdf.Bake(cube);
        Require(sdf.Distance(Vector3.Zero)>0,"hollow distance field");
        var fog=cube.Add(new LocalFogVolumeComponent {Density=.08f,LocalLightScattering=1,LightingHistory=.7f,Size=new(4)});
        string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".cgs");
        try
        {
            SceneFile.Save(scene,path);
            var saved=SceneFile.Load(path).Objects.Single(o=>o.Get<MeshDistanceFieldComponent>()!=null);
            Require(saved.Get<MeshDistanceFieldComponent>()!.Cells.SequenceEqual(sdf.Cells) &&
                saved.Get<LocalFogVolumeComponent>()!.LightingHistory==.7f,"field or fog serialization");
        }
        finally { File.Delete(path); }
        Console.WriteLine("PASS solid and hollow field, distance and fog scene round-trip");

        var bgra=Enumerable.Repeat((byte)255,512*512*4).ToArray();
        var slot=new MaterialSlot {Albedo=new TextureMap("colour",512,512,bgra),
            Orm=new TextureMap("packed",512,512,bgra).Compress(false)};
        cube.MaterialSlots[0]=slot;
        using var gpu=new Renderer();
        var pipe=new RenderPipelineAsset(RenderPipelinePreset.HDRP){StreamMaterialMips=true,MipUploadKiB=96};
        int sequence=0;
        void Draw(float distance)
        {
            var eye=new Vector3(0,0,distance);
            gpu.Render(scene,new RenderFrame(192,108,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
                Matrix4x4.CreatePerspectiveFieldOfView(.8f,16f/9,.1f,100),eye,Vector3.UnitZ,1,sequence++/60f,
                false,false,false,null){Pipeline=pipe});
        }
        bool Both(int level)
        {
            var materials=gpu.GetTextureResidency().Where(t=>t.Name is "colour" or "packed").ToArray();
            return materials.Length==2 && materials.All(m=>m.Resident==level);
        }
        Draw(14);
        Require(Both(2) && gpu.FogHistoryVolumes==0,"initial residency or cold fog");
        Draw(14);
        Require(gpu.FogHistoryVolumes==1,"missing fog history");
        fog.FineLighting=true;
        Draw(14);
        Require(gpu.FogHistoryVolumes==0,"mixed fog atlas history");
        Draw(14);
        Require(gpu.FogHistoryVolumes==1,"fine fog history");
        gpu.ResetShotHistory();
        Draw(14);
        Require(gpu.FogHistoryVolumes==0,"fog history after cut");
        Draw(1.45f);
        Require(gpu.FogHistoryVolumes==0,"fog history after jump");
        Console.WriteLine("PASS fog history, atlas resize, shot reset, camera jump");
        for(int i=0;i<36 && !Both(0);i++) {Draw(1.45f);Thread.Sleep(2);}
        Require(Both(0),"near mips");
        for(int i=0;i<84 && !Both(2);i++) {Draw(14);Thread.Sleep(1);}
        Require(Both(2),"far eviction");
        pipe=pipe with{StreamMaterialMips=false};
        Draw(14);
        Require(Both(0),"force full");
        Console.WriteLine($"PASS {gpu.DeviceName} BGRA + BC1 preview, upgrade, eviction and immediate full restore");
    }
}
