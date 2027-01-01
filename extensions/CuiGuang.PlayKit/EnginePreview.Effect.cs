using System.Numerics;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;

namespace CuiGuang.PlayKit;

internal enum FxRigMode { Static, Line, Circle, Slash, Dash }

internal sealed record FxRig(FxRigMode Mode,float Radius,float Speed,float Heading,bool Historical,bool Turn)
{
    // Distances are measured along each path, independent of the preview frame rate.
    public Matrix4x4 Sample(float seconds)
    {
        if(Mode==FxRigMode.Static)return Matrix4x4.Identity;
        float d=Speed*seconds,angle=0;
        Vector3 position;
        switch(Mode)
        {
            case FxRigMode.Circle:
                angle=d/Radius;
                position=new(Radius*MathF.Sin(angle),0,Radius*MathF.Cos(angle));
                break;
            case FxRigMode.Slash:
                angle=Math.Min(1.25f,d/Radius-1.25f);
                position=new(Radius*MathF.Sin(angle),1-.55f*MathF.Sin(angle),Radius*(MathF.Cos(angle)-.6f));
                break;
            case FxRigMode.Dash:position=new(Math.Min(Radius,d-Radius),0,0);break;
            default:position=new(d-Radius,0,0);break;
        }
        return Matrix4x4.CreateRotationY(Turn?angle:0)*Matrix4x4.CreateTranslation(position)*
            Matrix4x4.CreateRotationY(Heading*MathF.PI/180);
    }
}

internal readonly record struct FxLens(Vector2 Shake,float Zoom,float Flash,float Split,float Wave,float Radius)
{
    public static FxLens At(FxGraph graph,float seconds)
    {
        float zoom=0,flash=0,split=0,wave=0,radius=0;
        Vector2 shake=default;
        foreach(var m in graph.Markers)
        {
            if(m.Cue==FxCue.Marker)continue;
            float u=(seconds-m.Time)/m.Length;
            if(u<0 || u>=1)continue;
            float impact=m.Strength*(1-u)*(1-u);
            bool all=m.Cue==FxCue.Impact;
            if(all || m.Cue==FxCue.Shake)shake+=new Vector2(MathF.Cos(47*u),MathF.Sin(69*u))*(impact*.024f);
            if(all || m.Cue==FxCue.Zoom)zoom+=impact*.32f;
            if(all || m.Cue==FxCue.Flash)flash+=impact*(all?.4f:1);
            if(all || m.Cue==FxCue.Split)split+=impact*.035f;
            if((all || m.Cue==FxCue.Wave) && wave<impact){wave=impact;radius=u*1.35f;}
        }
        return new(Vector2.Clamp(shake,new(-.15f),new(.15f)),Math.Min(.6f,zoom),Math.Min(1,flash),Math.Min(.1f,split),wave,radius);
    }
    public RenderFrame Camera(RenderFrame frame,float distance)
    {
        if(Shake==Vector2.Zero && Zoom==0)return frame;
        var offset=new Vector3(Shake,Zoom)*distance;
        var view=frame.View*Matrix4x4.CreateTranslation(offset);
        return frame with{View=view,CameraPosition=frame.CameraPosition-Vector3.TransformNormal(offset,Matrix4x4.Transpose(frame.View))};
    }
    // The same deterministic screen pass is used for live frames and both export mattes.
    public byte[] Process(byte[] input,int w,int h)
    {
        if(Flash==0 && Wave==0 && Split==0)return input;
        var pixels=new byte[w*h*4];
        float split=Split,wave=Wave,radius=Radius,flash=Flash;
        Parallel.For(0,h,y=>{
            float dy=y+.5f-h*.5f;
            for(int x=0;x<w;x++)
            {
                float dx=x+.5f-w*.5f;
                float warp=0;
                if(wave>0)
                {
                    float ring=MathF.Sqrt(dx*dx+dy*dy)*2/Math.Min(w,h)-radius;
                    warp=wave*.1f*Math.Max(0,1-Math.Abs(ring)*6);
                }
                int dst=(x+w*y)*4;
                for(int c=0;c<3;c++)
                {
                    float f=warp+(c-1)*split;
                    int px=Math.Clamp((int)MathF.Round(x+dx*f),0,w-1),py=Math.Clamp((int)MathF.Round(y+dy*f),0,h-1);
                    pixels[dst+c]=(byte)Math.Clamp((int)MathF.Round(input[4*(py*w+px)+c]*(1-flash)+255*flash),0,255);
                }
                pixels[dst+3]=255;
            }
        });
        return pixels;
    }
}

internal sealed partial class EnginePreview
{
    FxLens lens;
    internal FxRig Rig {get;set;}=new(FxRigMode.Static,1.6f,2,0,true,false);
    internal bool UsesScene=>inContext;
    internal bool DeviceReady=>renderer!=null;
    internal bool DeviceFailed=>failed;
    internal byte[] CaptureEffect(FxGraph graph,float time,int edge,bool alpha)
    {
        var device=renderer??throw new InvalidOperationException("游戏渲染器尚未就绪。");
        var stage=new SceneParticles{Quality=Quality,PreviewPath=!inContext && Rig.Mode!=FxRigMode.Static && Rig.Historical?Rig.Sample:null};
        stage.Preview(graph,time,inContext?model?.World:Rig.Sample(time),scene,inContext?model:null);
        float distance=radius*2.9f*zoom;
        var eye=focus+Vector3.Transform(Vector3.UnitZ*distance,Quaternion.CreateFromYawPitchRoll(yaw,-pitch,0));
        var frame=new RenderFrame(edge,edge,Matrix4x4.CreateLookAt(eye,focus,Vector3.UnitY),
            Matrix4x4.CreatePerspectiveFieldOfView(.78f,1,Math.Max(.001f,distance*.001f),Math.Max(500,distance*30)),
            eye,Vector3.Normalize(new(MathF.Sin(lightAngle),.9f,MathF.Cos(lightAngle))),sun,time,inContext,false,false,null);
        var shot=FxLens.At(graph,time);
        frame=shot.Camera(frame,distance);
        bool heat=device.ParticleOverdraw;
        try
        {
            device.ParticleQuality=Quality;device.ParticleOverdraw=false;device.EnableGpuParticleMotion=Compute;
            if(!alpha)
            {
                var pixels=shot.Process(device.RenderParticles(scene,frame,stage),edge,edge);
                for(int i=3;i<edge*edge*4;i+=4)pixels[i]=255;
                return pixels;
            }
            var black=shot.Process(device.RenderParticlesOnly(frame,stage,false),edge,edge).AsSpan(0,edge*edge*4).ToArray();
            var white=shot.Process(device.RenderParticlesOnly(frame,stage,true),edge,edge);
            RecoverAlpha(black,white);
            return black;
        }
        finally{device.ParticleOverdraw=heat;Request();}
    }

    internal static void RecoverAlpha(byte[] black,byte[] white)
    {
        // For additive highlights reserve enough coverage to preserve their intensity on black.
        for(int i=0;i<black.Length;i+=4)
        {
            int trans=white[i]-black[i]+white[i+1]-black[i+1]+white[i+2]-black[i+2];
            int a=Math.Clamp(255-(trans+1)/3,Math.Max(black[i],Math.Max(black[i+1],black[i+2])),255);
            if(a!=0)for(int j=0;j<3;j++)black[i+j]=(byte)((black[i+j]*255+a/2)/a);
            black[i+3]=(byte)a;
        }
    }
}
