using System;
using System.Linq;
using System.Numerics;
using CuiGuang;
using CuiGuang.Core;
using static System.MathF;
using V=System.Numerics.Vector3;

public sealed class Tide : IGamePlugin
{
    GameObject sea=null!, hero=null!, ball=null!, camera=null!, wake=null!, feet=null!, air=null!;
    GameObject[] grass=null!;
    WaterFlowComponent water=null!;
    FluidFieldComponent fluid=null!;
    DiverRig rig=null!;
    Shoal shoal=null!;
    Vector2 feetXZ, walk;
    float phase,amount,heading,angle,range;
    public float Clock {get;private set;}
    public void OnLoad(Scene scene)
    {
        GameObject Pick(string s)=>scene.Objects.First(o=>o.Name==s);
        sea=Pick("潮海");hero=Pick("潜水员");ball=Pick("朱红浮标");camera=World.FindMainCamera(scene)!;
        wake=Pick("浮标 · 尾流");feet=Pick("潜水员 · 涉水");air=Pick("浪花");
        water=sea.Get<WaterFlowComponent>()!;fluid=Pick("交互海域").Get<FluidFieldComponent>()!;
        grass=scene.Objects.Where(o=>o.Name.StartsWith("鳗草 · ")).ToArray();
        shoal=new Shoal(scene);rig=new DiverRig(scene);
        Clock=0;phase=.92f;amount=.62f;feetXZ=new(0,1.62f);
        Step(0);
    }

    public void OnUnload(){}
    public void OnFrame(float dt)
    {
        float Down(string k)=>Input.GetKey(k)?1:0;
        walk=new Vector2(Down("D")-Down("A"),Down("S")-Down("W"));
        if(walk.LengthSquared()>1)walk=Vector2.Normalize(walk);
        // Stay within the modeled shelf even at the widest 16:9 view.
        angle=Math.Clamp(angle+dt*(Down("Right")-Down("Left"))*.72f,-.76f,.76f);
        range=Math.Clamp(range+dt*(Down("Down")-Down("Up"))*3,-2.85f,6);
        if(Input.GetKeyDown("R")){angle=range=heading=0;feetXZ=new(0,1.62f);}
        if(Input.GetKeyDown("C")) water.Caustics=water.Caustics>0 ? 0 : .61f;
        if(Input.GetKeyDown("F")) water.FluidChannel=water.FluidChannel<0 ? fluid.Channel : -1;
        if(Input.GetKeyDown("B"))water.WaveHeight=water.WaveHeight>.21f?.16f:.29f;
        Step(dt);
    }
    public void Step(float dt)
    {
        Clock+=dt;
        float t=Clock-3f;
        float a=t*.72f;
        var path=new V(-1.44f+3.5f*Sin(a),0,-.54f-1.25f*Cos(a)-.77f*Sin(a));
        V velocity=new V(3.5f*Cos(a),0,1.25f*Sin(a)-.77f*Cos(a))*.72f;
        Span<Vector4> samples=stackalloc Vector4[1];
        WaterFlow.SampleSurface(sea,Clock,[path],samples);
        path.Y=samples[0].W-.116f+.041f*Sin(2.5f*t);
        ball.Position=path;
        ball.LocalRotation=Quaternion.CreateFromAxisAngle(V.UnitZ,-path.X*.96f);
        var dir=V.Normalize(velocity);
        wake.Position=path-dir*.67f;
        var jet=wake.Get<FluidEmitterComponent>()!;
        jet.Swirl=3.75f*Sin(4.1f*t);
        jet.Velocity=-velocity*.38f+new V(0,0,.19f*Sin(4.5f*t));
        jet.Density=.27f+velocity.Length()*.29f;
        air.Position=path+dir*.11f+V.UnitY*.105f;
        float speed=walk.Length()*1.48f;
        if(speed>.01f)
        {
            float target=Atan2(-walk.X,-walk.Y);
            heading+=Atan2(Sin(target-heading),Cos(target-heading))*(1-Exp(-14*dt));
            feetXZ+=walk*dt*1.48f;
        }
        var push=feetXZ-new Vector2(path.X,path.Z);
        if(push.LengthSquared()<1) feetXZ+=push/Max(.001f,push.Length())*(1-push.Length());
        feetXZ=Vector2.Clamp(feetXZ,new(-3.1f,-2.8f),new(4.5f,3.6f));
        phase+=dt*(speed*6.95f+.68f);
        amount+=(speed>.05f?1-amount:.74f-amount)*(1-Exp(-4*dt));
        hero.Position=new(feetXZ.X,SandBank.Bottom(feetXZ.X,feetXZ.Y),feetXZ.Y);
        hero.LocalRotation=Quaternion.CreateFromAxisAngle(V.UnitY,heading);
        rig.Pose(phase,amount);
        feet.Position=new V(feetXZ.X,0,feetXZ.Y);
        var foot=feet.Get<FluidEmitterComponent>()!;
        foot.Density=.41f+1.03f*speed;
        foot.Swirl=1.28f*Sin(phase*2);
        shoal.Step(dt,Clock,hero.Position,path);
        for(int j=0;j<grass.Length;j++)grass[j].LocalRotation=Quaternion.CreateFromAxisAngle(V.UnitZ,
            .074f*Sin(.97f*t+.71f*j)+.028f*Sin(2.41f*t+.73f*j));
        float d=7.9f+range;
        var view=new FlyCamera{Position=new(-Sin(angle)*d,3.6f+range*.32f,Cos(angle)*d),Yaw=angle,Pitch=-.429f,
            FieldOfView=55*PI/180,FarPlane=840};
        view.Align(camera);
    }
}
