using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using CuiGuang.Core;
using CuiGuang.Rendering;

// The camera and object transforms remain fixed. Only the lower edge of a
// striped banner moves, so rigid and camera velocities cannot pass this test.
internal static class ShapeMotionChecks
{
    const int Size=128;
    static readonly Vector3[] Positions =
    [
        new(-1,1,0),new(-1,-1,0),new(1,1,0),
        new(-1,-1,0),new(1,-1,0),new(1,1,0)
    ];
    static readonly Vector2[] UVs=Positions.Select(p=>new Vector2(.5f+.5f*p.X,.5f-.5f*p.Y)).ToArray();

    public static void Run()
    {
        var clip=SkinClip();
        foreach (bool warp in new[]{true,false})
        {
            using var gpu=new Renderer(warp);
            if (!warp && gpu.IsSoftware) continue;
            foreach (bool snapshots in new[]{false,true})
            foreach (bool skin in new[]{false,true})
                Check(gpu,skin,snapshots,clip);
        }
    }

    static void Check(Renderer gpu,bool skin,bool snapshots,byte[] clip)
    {
        var name=$"{gpu.DeviceName} {(skin?"skin":"cloth")} {(snapshots?"snapshots":"direct")}";
        void Require(bool pass,string reason)
        {
            if (!pass) throw new InvalidOperationException($"{name}: {reason}");
        }
        var scene=World.Create(true);
        var look=scene.Objects[1].Add(new PostProcessVolumeComponent
        {
            MotionBlur=1,TemporalAA=false, Bloom=0,AmbientOcclusion=0,FogDensity=0,Vignette=0
        });
        var banner=new GameObject("banner");
        var texture=new byte[16*16*4];
        for (int i=0;i<256;i++)
        {
            texture[i*4]=texture[i*4+1]=texture[i*4+2]=(byte)((i&1)==0?236:42);
            texture[i*4+3]=255;
        }
        banner.Meshes.Add(new Mesh(Positions.Select((p,i)=>new Vertex(p,Vector3.UnitZ,Vector4.One,UVs[i])).ToArray(),
            [0,1,2,3,4,5],new("banner",Emission:1)));
        banner.MaterialSlots[0]=new MaterialSlot
        {
            DoubleSided=true, AlphaMode=MaterialAlphaMode.Opaque, Emission=1,
            Albedo=new TextureMap("stripes",16,16,texture)
        };
        scene.AddObject(banner);
        if (skin) banner.Add(new AnimatorComponent {Data=clip});
        else
        {
            // Isolate the velocity path from constraint convergence. The top row
            // is attached and the free edge is advected by a constant wind.
            banner.Add(new ClothComponent
            {
                Gravity=0,Damping=0, StretchStiffness=0,BendStiffness=0,ShearStiffness=0
            });
            scene.AddObject(new GameObject("wind"){Components={new WindZoneComponent {Strength=10,Turbulence=0}}});
        }
        scene.Start();
        scene.Update(0);
        var eye=new Vector3(0,0,5);
        var frame=new RenderFrame(Size,Size,Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY),
            Matrix4x4.CreateOrthographic(4,4,.1f,100),eye,Vector3.UnitZ,1,1,false,false,false,null)
        {
            Pipeline=new RenderPipelineAsset(RenderPipelinePreset.HDRP)
                {PerformanceMode=RenderPerformance.High60,Path=RenderPath.Deferred}
        };
        RenderSnapshot[] buffers=[new(),new()];
        int tick=0;
        byte[] Draw()
        {
            var view=scene;
            if (snapshots)
            {
                var buffer=buffers[tick%2];
                buffer.Capture(scene);
                view=buffer.Scene;
            }
            return gpu.Render(view,frame with {Time=1+tick++/60f}).ToArray();
        }
        var initial=Draw();
        Require(gpu.MotionVectorDrawCalls==0,"new scene inherited motion");
        Require(gpu.GpuSkinnedMeshCount==(skin?1:0) && gpu.AnimatedMeshCount==1,"wrong stream type");
        var first=banner.Meshes[0].Vertices;
        scene.Update(skin ? .32f : .1f);
        var now=banner.Meshes[0].Vertices;
        float moved=(now[1].Position.X-first[1].Position.X)*Size/4;
        Require(Math.Abs(moved)>5 && first[0].Position==now[0].Position && banner.World==Matrix4x4.Identity,
            $"invalid deformation fixture, lower edge moved {moved:F3}px");
        var moving=Draw();
        int instances=gpu.MotionVectorInstances,draws=gpu.MotionVectorDrawCalls;
        var stationary=Draw();
        double top=Difference(moving,stationary,34,39);
        double hem=Difference(moving,stationary,83,90);
        double shift=Difference(initial,stationary,83,90);
        Console.WriteLine($"{name} bottom={moved:F2}px motion={instances}/{draws} stopped={gpu.MotionVectorDrawCalls} " +
            $"shift MAE={shift:F2}, shutter MAE fixed={top:F2} moving={hem:F2}");
        Require(instances==1 && draws==1,"missing previous shape");
        Require(gpu.MotionVectorDrawCalls==0 && gpu.MotionVectorInstances==0,"static shape kept emitting velocity");
        Require(shift>8 && hem>12 && hem>3*top,"shutter did not follow the changing vertices");
        Require(Difference(stationary,Draw(),34,90)<.02,"stationary shape kept blurring");
        look.MotionBlur=0;
        look.TemporalAA=true;
        for (int i=0;i<16;i++) Draw();
        var reference=Draw();
        double peakError=0,minContrast=double.PositiveInfinity;
        for (int i=0;i<3;i++)
        {
            // More than two simulation steps retire the immediate CPU buffers.
            // The renderer must still use the last *displayed* shape.
            for (int j=0;j<3;j++) scene.Update(skin ? .017f : .0035f);
            var image=Draw();
            Require(gpu.MotionVectorInstances==1 && gpu.MotionVectorDrawCalls==1,"TAA-only path lost shape velocity");
            // Reading Mesh.Vertices freezes a borrowed stream. Read the control
            // particle instead so the direct path also exercises buffer reuse.
            float edge=skin ? banner.Meshes[0].Vertices[1].Position.X :
                banner.Get<ClothComponent>()!.GetWorldPoint(1).X;
            float bottom=(edge-now[1].Position.X)*Size/4;
            for (int row=76;row<90;row++)
            {
                var a=Stripe(reference,row);
                var b=Stripe(image,row);
                double predicted=bottom*(row+.5-32)/64;
                double actual=(b.Phase-a.Phase)*8/Math.Tau;
                peakError=Math.Max(peakError,Math.Abs(Math.IEEERemainder(actual-predicted,8)));
                minContrast=Math.Min(minContrast,b.Magnitude/a.Magnitude);
            }
        }
        Console.WriteLine($"TAA peak tracking error={peakError:F3}px contrast retained={minContrast:P1}");
        Require(peakError<.30 && minContrast>.80,"TAA trails the deformed surface or loses contrast");
        Draw();
        Require(gpu.MotionVectorDrawCalls==0,"TAA kept submitting stationary streams");
        frame=frame with { Width=120 };
        scene.Update(.03f);
        Draw();
        Require(gpu.MotionVectorDrawCalls==0,"resize reused previous shape");
        Console.WriteLine("PASS "+name);
    }

    // Recover subpixel translations by measuring the phase of four complete
    // stripe periods. This excludes visibility changes at the outer edges.
    static Complex Stripe(byte[] image,int y)
    {
        Complex signal=0;
        for (int x=60;x<92;x++)
            signal+=Complex.FromPolarCoordinates(image[(y*Size+x)*4+1],Math.Tau*x/8);
        return signal;
    }

    static double Difference(byte[] a,byte[] b,int y0,int y1)
    {
        double sum=0;
        for (int y=y0;y<y1;y++)
        for (int x=50;x<87;x++)
        {
            int index=(y*Size+x)*4+1;
            sum+=Math.Abs(a[index]-b[index]);
        }
        return sum/((y1-y0)*37);
    }

    // Build a self-contained, two-bone GLB. Only the lower vertices use
    // the animated child joint. No imported characters or disk assets.
    static byte[] SkinClip()
    {
        using var binary=new MemoryStream();
        List<object> views=[],accessors=[];
        int Add<T>(T[] values,string type,int count,int componentType=5126,float[]? min=null,float[]? max=null)
            where T:unmanaged
        {
            int index=views.Count;
            var bytes=MemoryMarshal.AsBytes(values.AsSpan());
            views.Add(new{buffer=0,byteOffset=binary.Position,byteLength=bytes.Length});
            binary.Write(bytes);
            accessors.Add(new{bufferView=index,type,count,componentType,min,max});
            return index;
        }
        int p=Add(Positions,"VEC3",6,min:[-1,-1,0],max:[1,1,0]);
        int n=Add(Enumerable.Repeat(Vector3.UnitZ,6).ToArray(),"VEC3",6);
        int uv=Add(UVs,"VEC2",6);
        int j=Add(Positions.SelectMany(x=>new byte[]{0,1,0,0}).ToArray(),"VEC4",6,5121);
        int w=Add(Positions.Select(x=>x.Y<0 ? new Vector4(.2f,.8f,0,0) : Vector4.UnitX).ToArray(),"VEC4",6);
        int bind=Add(new[]{Matrix4x4.Identity,Matrix4x4.Identity},"MAT4",2);
        int time=Add(new[]{0f,1f},"SCALAR",2,min:[0],max:[1]);
        int move=Add(new[]{Vector3.Zero,1.25f*Vector3.UnitX},"VEC3",2);
        var document=new
        {
            asset=new{version="2.0"}, scene=0, scenes=new[]{new{nodes=new[]{0,2}}},
            nodes=new object[]{new{name="pin",children=new[]{1}},new{name="edge"},new{name="banner",mesh=0,skin=0}},
            skins=new[]{new{inverseBindMatrices=bind,skeleton=0,joints=new[]{0,1}}},
            meshes=new[]{new{primitives=new[]{new{attributes=new{POSITION=p,NORMAL=n,TEXCOORD_0=uv,JOINTS_0=j,WEIGHTS_0=w}}}}},
            animations=new[]{new{name="wave",samplers=new[]{new{input=time,output=move}},
                channels=new[]{new{sampler=0,target=new{node=1,path="translation"}}}}},
            buffers=new[]{new{byteLength=binary.Length}},bufferViews=views,accessors
        };
        var json=JsonSerializer.SerializeToUtf8Bytes(document,new JsonSerializerOptions{DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull});
        int pad=(4-json.Length%4)%4;
        using var glb=new MemoryStream();
        using var writer=new BinaryWriter(glb);
        writer.Write(0x46546c67); writer.Write(2); writer.Write(28+json.Length+pad+(int)binary.Length);
        writer.Write(json.Length+pad); writer.Write(0x4e4f534a); writer.Write(json);
        for (int i=0;i<pad;i++) writer.Write((byte)32);
        writer.Write((int)binary.Length); writer.Write(0x004e4942); writer.Write(binary.ToArray());
        return glb.ToArray();
    }
}
