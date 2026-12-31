using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckFlight()
    {
        static void Near(Vector3 actual,Vector3 expected,string note)
        {
            if (!(Vector3.DistanceSquared(actual,expected)<1e-8f))
                throw new InvalidDataException($"{note}: {actual} / {expected}");
        }
        static FlyCamera Origin() => new() { Position=Vector3.Zero };
        static Vector3 Move(int fps,int mask)
        {
            var camera=Origin();
            var flight=new CameraFlight();
            flight.Set(camera,mask,100);
            for (int i=1;i<=fps;i++) flight.Frame(camera,100+i/(double)fps);
            flight.Set(camera,0,101);
            flight.Frame(camera,102);
            if (flight.Moving || flight.Mask!=0) throw new InvalidDataException("Camera did not stop");
            return camera.Position;
        }

        foreach (int fps in new[] { 10,24,30,60,90,144,240 })
        {
            Near(Move(fps,1),new(0,0,-4.8f),"W");
            Near(Move(fps,1|4),Vector3.Normalize(new Vector3(-1,0,-1))*4.8f,"W+A");
            Near(Move(fps,2|8|32|64),Vector3.Normalize(Vector3.One)*18,"S+D+E+Shift");
            Near(Move(fps,1|2|16),new(0,-4.8f,0),"W+S+Q");
        }
        Console.WriteLine("PASS flight multi-key normalization, vertical motion, Shift and 10–240 Hz timing");

        var camera=Origin();
        var drive=new CameraFlight();
        if (drive.Set(camera,64,0) || drive.Set(camera,63,.01) || drive.Moving)
            throw new InvalidDataException("Idle modifier or opposed keys forced a redraw");
        drive.Set(camera,1,.02);
        drive.Set(camera,1|64,.04);
        drive.Set(camera,8,.06);
        drive.Set(camera,0,.08);
        drive.Frame(camera,.2);
        var expected=new Vector3(.02f*4.8f,0,-.02f*(4.8f+18));
        Near(camera.Position,expected,"coalesced speed and direction changes");
        drive.Frame(camera,10);
        if (drive.Moving || drive.Set(camera,0,10.1)) throw new InvalidDataException("Idle flight");
        Near(camera.Position,expected,"no motion after release");
        Console.WriteLine("PASS flight time-sliced key changes, modifier only, opposite keys, no drift or idle redraw");

        camera=Origin();
        drive.Reset();
        drive.Set(camera,1,20);
        drive.Look(camera,MathF.PI/2,0,20.025);
        drive.Frame(camera,20.05);
        Near(camera.Position,new(.12f,0,-.12f),"turn while moving");
        drive.Frame(camera,21);
        Near(camera.Position,new(.6f,0,-.12f),"stall cap");
        drive.Frame(camera,21.01);
        Near(camera.Position,new(.648f,0,-.12f),"no backlog");
        drive.Set(camera,8,21.005);
        drive.Frame(camera,21.02);
        Near(camera.Position,new(.648f,0,-.072f),"late commands cannot rewind");
        drive.Set(camera,8|64,21.10);
        drive.Frame(camera,21.5);
        Near(camera.Position,new(.648f,0,.672f),"stall cap shared across key changes");
        drive.Reset();
        drive.Frame(camera,25);
        Near(camera.Position,new(.648f,0,.672f),"mode reset");
        if (drive.Mask!=0 || drive.Moving) throw new InvalidDataException("Reset retained input");
        Console.WriteLine("PASS flight turn timing, frame stall clamp, late input and mode reset");
    }
}
