using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class WaterSurfaceChecks
{
    static void Check(bool ok,string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        FloatMotion();
        foreach (bool software in new[]{true,false})
        {
            using var gpu=new Renderer(forceSoftware:software);
            if (!software && gpu.IsSoftware) continue;
            Mirror(gpu);
            Wakes(gpu);
        }
    }

    static WaterFlowComponent Pool(Scene scene)
    {
        var plane=SceneObjectFactory.Create(scene,"water");
        plane.Position=Vector3.Zero;
        plane.Scale=new(10,1,10);
        plane.Tint=new(.04f,.08f,.10f,1);
        var flow=plane.Get<WaterFlowComponent>()!;
        flow.Speed=flow.Foam=flow.Ripples=0;
        return flow;
    }

    static void FloatMotion()
    {
        var scene=World.Create(true);
        var flow=Pool(scene);
        var board=new GameObject("plank"){Rotation=new(0,37,0)};
        scene.AddObject(board);
        var prop=board.Add(new WaterFloatComponent{HeightOffset=.025f,AnchorRadius=.5f});
        var rest=board.WorldRotation;
        flow.Speed=1;
        scene.Update(.25f);
        Check(Vector3.Distance(board.WorldPosition,new(0,.025f,.25f))<.0001f,"Float did not follow current");
        scene.Update(.5f);
        Check(Math.Abs(board.WorldPosition.Z-.5f)<1e-5f,"Anchor exceeded travel limit");
        flow.Speed=-1;
        scene.Update(.25f);
        Check(Math.Abs(board.WorldPosition.Z-.25f)<1e-5f,"Reversing the current did not release the tether");
        prop.Drift=0;
        flow.Speed=0;
        flow.WaveHeight=.35f;
        float min=10,max=-10,lean=0;
        for (int i=0;i<180;i++)
        {
            scene.Update(1/60f);
            min=Math.Min(min,board.WorldPosition.Y);
            max=Math.Max(max,board.WorldPosition.Y);
            lean=Math.Max(lean,1-Math.Abs(Quaternion.Dot(rest,board.WorldRotation)));
        }
        Check(max-min>.08f && lean>.0001f && Math.Abs(board.WorldPosition.Z-.25f)<1e-5f,
            "Anchored float failed to tilt and follow swell");
        var clone=board.Clone();
        clone.Position=new(9,3,0);
        clone.Get<WaterFloatComponent>()!.Step(scene,clone,0,.1f);
        Check(clone.WorldPosition==new Vector3(9,3,0),"Dry object was pulled into the pool");
        var fixedPose=board.World;
        board.Add(new RigidBodyComponent());
        scene.Update(.1f);
        Check(board.World==fixedPose,"Floating competed with a rigid body");
        Console.WriteLine($"PASS float motion, anchor, yaw, swell and rigid-body ownership, height range {max-min:F3} m");
    }

    static void Mirror(Renderer gpu)
    {
        var scene=World.Create(true);
        var flow=Pool(scene);
        flow.Interaction=0;
        var lamp=SceneObjectFactory.Create(scene,"cube");
        lamp.Position=Vector3.UnitY;
        lamp.Scale=new(.7f);
        lamp.MaterialSlots[0]=new(){AlphaMode=MaterialAlphaMode.Blend,Tint=new(.95f,.025f,.012f,.76f),Emission=2};
        var marker=lamp.Add(new WaterReflectionComponent{Enabled=false});
        var camera=new Vector3(0,2.6f,6);
        var pipe=new RenderPipelineAsset(RenderPipelinePreset.HDRP)
            {PerformanceMode=RenderPerformance.High60,ContactShadows=false};
        var frame=new RenderFrame(321,181,Matrix4x4.CreateLookAt(camera,Vector3.Zero,Vector3.UnitY),
            Matrix4x4.CreatePerspectiveFieldOfView(.95f,321f/181,.05f,100),camera,new(0,.8f,.6f),
            1,0,false,false,false,null){Pipeline=pipe};
        var clip=Vector4.Transform(new Vector4(0,-1,0,1),frame.View*frame.Projection);
        int x=(int)(frame.Width*(.5f+.5f*clip.X/clip.W));
        int y=(int)(frame.Height*(.5f-.5f*clip.Y/clip.W));
        int Red(Scene world,RenderFrame f)=>gpu.Render(world,f)[4*(y*f.Width+x)+2];
        int off=Red(scene,frame);
        marker.Enabled=true;
        marker.Opacity=.24f;
        int dim=Red(scene,frame);
        marker.Opacity=1;
        var snapshot=new RenderSnapshot();
        snapshot.Capture(scene);
        int lit=Red(snapshot.Scene,frame);
        Check(lit>off+24 && dim>off && dim<lit,$"Unexpected transparent mirror levels {off}/{dim}/{lit}");
        marker.Opacity=0;
        Check(Red(scene,frame)==off,"Zero-opacity mirror changed the image");
        marker.Opacity=1;
        var budget=frame with {Pipeline=pipe with {PerformanceMode=RenderPerformance.Performance}};
        int cheap=Red(scene,budget);
        marker.Enabled=false;
        Check(Red(scene,budget)==cheap && !gpu.PassNames.Contains("WaterReflection"),"Budget mode drew the mirror");
        marker.Enabled=true;
        var fog=new GameObject("reflected fog"){Position=new(0,.58f,.7f)};
        fog.Add(new LocalFogVolumeComponent{Size=new(2,1.2f,1.8f),Noise=0,Density=5,Color=new(0,.1f,.1f)});
        scene.AddObject(fog);
        int clear=Red(scene,frame);
        flow.ReflectFog=true;
        int mist=Red(scene,frame);
        Check(clear>mist+10,$"Fog did not attenuate reflected light {clear}/{mist}");
        Console.WriteLine($"PASS {gpu.DeviceName} mirror red {off}/{dim}/{lit}, local mist {clear}/{mist}, budget bypass");
    }

    static void Wakes(Renderer gpu)
    {
        var scene=World.Create(true);
        var flow=Pool(scene);
        flow.Speed=1;
        flow.Ripples=.4f;
        flow.Foam=.8f;
        var pin=new GameObject("moored point");
        var prop=pin.Add(new WaterFloatComponent{Radius=.13f,Drift=0,Wake=1});
        scene.AddObject(pin);
        var carrier=new GameObject("moving support");
        scene.AddObject(carrier);
        Check(scene.Reparent(pin,carrier),"Cannot parent floating prop");
        var pair=new[]{new RenderSnapshot(),new RenderSnapshot()};
        var eye=new Vector3(0,6,0);
        var frame=new RenderFrame(128,128,Matrix4x4.CreateLookAt(eye,Vector3.Zero,-Vector3.UnitZ),
            Matrix4x4.CreateOrthographic(4,4,.1f,20),eye,new(0,.8f,-.6f),1,0,false,false,false,null)
            {Pipeline=new RenderPipelineAsset(RenderPipelinePreset.HDRP){PerformanceMode=RenderPerformance.High60}};
        byte[] Sample(bool move=false)
        {
            for(int i=0;i<=12;i++)
            {
                var buffer=pair[i%2];
                if (move) carrier.Position=Vector3.UnitX*(i/60f);
                scene.Update(1/60f);
                buffer.Capture(scene);
                var pixels=gpu.Render(buffer.Scene,frame with {Time=i/60f});
                if (i==12) return pixels.ToArray();
            }
            throw new InvalidOperationException();
        }
        prop.Wake=0;
        var still=Sample();
        int flat=gpu.VisibleTriangleCount;
        prop.Wake=1;
        var disturbed=Sample();
        int changed=0;
        for(int i=1;i<still.Length;i+=4)
            if(Math.Abs(still[i]-disturbed[i])>2) changed++;
        Check(gpu.VisibleTriangleCount>flat && changed>12,
            $"Contact wake lost across snapshots: {flat}/{gpu.VisibleTriangleCount} triangles, {changed} changed pixels");
        flow.Interaction=0;
        Check(Sample().AsSpan().SequenceEqual(still),"Interaction=0 retained a wake");
        flow.Interaction=1;
        flow.Speed=0;
        var idle=Sample();
        var dragged=Sample(move:true);
        int trail=0;
        for(int i=1;i<idle.Length;i+=4)
            if(Math.Abs(idle[i]-dragged[i])>2) trail++;
        Check(trail>12,"A prop dragged by its parent left no wake in still water");
        var paused=gpu.Render(pair[0].Scene,frame with {Time=12/60f});
        Check(paused.AsSpan().SequenceEqual(dragged),"A paused frame changed the wave state");
        Console.WriteLine($"PASS {gpu.DeviceName} alternating snapshots, {changed} wake pixels, {trail} parent-drag pixels, interaction and pause");
    }
}
