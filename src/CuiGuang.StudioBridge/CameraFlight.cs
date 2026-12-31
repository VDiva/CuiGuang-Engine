using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

/// <summary>Integrate key changes, turns and frames on the same monotonic timeline.</summary>
internal sealed class CameraFlight
{
    const double FrameLimit = .1;
    const int W=1, S=2, A=4, D=8, Q=16, E=32, Shift=64;
    Vector3 velocity;
    double last, spent;
    public int Mask { get; private set; }
    public bool Moving => velocity != Vector3.Zero;
    public float SpeedScale { get; set; } = 1;

    public void Reset()
    {
        Mask=0;
        velocity=Vector3.Zero;
        last=spent=0;
    }

    public bool Set(FlyCamera camera,int mask,double time)
    {
        if ((uint)mask>127) throw new ArgumentOutOfRangeException(nameof(mask));
        if (mask==Mask) return false;
        bool wasMoving=Moving;
        Advance(camera,time);
        Mask=mask;
        Orient(camera);
        return wasMoving || Moving;
    }

    public void Look(FlyCamera camera,float yaw,float pitch,double time)
    {
        if (Mask!=0) Advance(camera,time);
        camera.Look(yaw,pitch);
        if (Mask!=0) Orient(camera);
    }

    void Orient(FlyCamera camera)
    {
        int Key(int bit) => (Mask & bit)==0 ? 0 : 1;
        var direction = camera.Forward*(Key(W)-Key(S)) + camera.Right*(Key(D)-Key(A)) + Vector3.UnitY*(Key(E)-Key(Q));
        velocity = direction.LengthSquared() < 1e-10f ? Vector3.Zero
            : Vector3.Normalize(direction) * ((Key(Shift)==0 ? 4.8f : 18f)*SpeedScale);
    }

    void Advance(FlyCamera camera,double time)
    {
        // A message can arrive while the previous frame is being submitted.
        // Never integrate backwards, or bank a stall for later frames.
        if (time<=last) return;
        if (Moving && spent<FrameLimit)
        {
            double dt=Math.Min(time-last,FrameLimit-spent);
            camera.Position+=velocity*(float)dt;
            spent+=dt;
        }
        last=time;
    }

    public void Frame(FlyCamera camera,double time)
    {
        Advance(camera,time);
        spent=0;
    }
}
