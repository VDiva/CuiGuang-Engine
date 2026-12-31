using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using CuiGuang.Rendering;
using static System.MathF;

if(args.Length==0 || args[0] is "--live" or "--window-check") { LiveWindow.Launch(args); return; }
if(args.FirstOrDefault()=="--clip") { Feast.Clip(args); return; }
if(args.FirstOrDefault()=="--kitchen") { Feast.Test(args); return; }

// The framing is independent of the monitor's DPI and the editor's viewport.
var cameras = new Shot[]
{
    new("stock",new(0,2.15f,9),0,0,52,9.5f,0,4.57f,4.67f),
    new("court",new(0,2.15f,9),0,0,52,9.5f,.026f,4.57f,4.67f),
    new("steps",new(-.87f,1.32f,7.1f),.136f,.116f,51,7.2f,.026f,5.1f,6.9f),
    new("bridge",new(1.03f,1.13f,7.88f),-.132f,.135f,50,8,.023f,-4.7f,7.5f),
    new("jade",new(.04f,.70f,6.45f),-.01f,.237f,54,6.5f,.026f,2.7f,12.1f),
    new("moon",new(0,1.65f,8.7f),0,.054f,51.5f,8.9f,.026f,3.7f,7.5f,true),
    new("blue",new(-.82f,1.36f,7.36f),.131f,.122f,50,7.3f,.031f,4.9f,8.7f,true),
    new("lotus",new(-2.30f,.114f,-3.11f),.061f,-.045f,48,2.12f,.004f,4.57f,4.67f),
    new("east",new(2.81f,.09f,-3.2f),-.08f,-.055f,46,1.85f,.007f,-3.8f,4.8f),
    new("petals",new(-2.39f,.08f,-3.99f),-.17f,-.17f,44,1.17f,.008f,4.57f,4.67f),
    new("reverse",new(0,.15f,-8.3f),PI,.16f,58,7,.025f,159,13),
    new("lake",new(-2.31f,.114f,-3.11f),.061f,-.045f,48,2.25f,.004f,5,7.4f,true),
    new("maple",new(-1.49f,1.72f,8.45f),.16f,.074f,50,8.51f,.038f,5f,6.9f),
    new("arch",new(.77f,1.38f,8.2f),-.085f,.14f,51,8.9f,.036f,-3.98f,6.95f),
    new("quiet",new(.61f,1.44f,8.55f),-.07f,.102f,49,9.32f,.036f,-3f,6.8f,true),
    new("rose",new(-2.72f,.066f,-3.54f),.226f,-.145f,48,1.33f,.012f,9.1f,6.1f),
    new("evening",new(-2.65f,.002f,-3.57f),.182f,-.136f,44,1.25f,.006f,8.9f,4.8f,true),
    new("lantern",new(-1.03f,1.6f,5.82f),-.211f,-.13f,44,1.71f,.028f,1.5f,5.8f,true)
};
string folder = Path.GetFullPath(args.ElementAtOrDefault(0) ?? "work/Photo/renders");
Directory.CreateDirectory(folder);
int width = Math.Clamp(int.Parse(args.ElementAtOrDefault(1) ?? "1280"),320,4096);
int height = (int)Math.Round(width*9.0/16);
int passes = Math.Clamp(int.Parse(args.ElementAtOrDefault(2) ?? "1"),1,128);
string[] requested = args.Skip(3).ToArray();
var shots = cameras.Where(c => requested.Length == 0 || requested.Contains(c.Name)).ToArray();
if(shots.Length == 0) throw new ArgumentException("Unknown shot");
float[] linear = Enumerable.Range(0,256).Select(x => x < 11 ? x/3294.6f : Pow((x/255f+.055f)/1.055f,2.4f)).ToArray();
byte[] srgb = Enumerable.Range(0,65536).Select(i => (byte)Math.Clamp(Round(255*(i<=205 ? 12.92f*i/65535 : 1.055f*Pow(i/65535f,1/2.4f)-.055f)),0,255)).ToArray();
foreach (var group in shots.GroupBy(c=>c.Name=="stock" ? RenderProfile.Standard : c.Night ? RenderProfile.Moonlight : RenderProfile.GoldenHour))
{
    using var renderer = new Renderer(false,group.Key);
    Console.WriteLine($"{renderer.DeviceName} | {renderer.Samples}x MSAA | {group.Key}");
    var scene = Garden.Create();
    var light = scene.Objects.Single(x=>x.Source==World.Light);
    var water = scene.Objects.Single(x=>x.Name=="烟波湖");
    bool standard = group.Key==RenderProfile.Standard;
    if (!standard)
    {
        Accents.Apply(scene);
        bool night=group.Key==RenderProfile.Moonlight;
        light.Add(new EnvironmentComponent
        {
            Exposure=night?-.93f:-.90f, Ambient=night?.78f:.72f,
            FogTint=night?new(.06f,.27f,.7f):new(1,.72f,.49f), FogDensity=night?.75f:1.03f,
            Vignette=1.26f, Saturation=night?.96f:1.08f, Contrast=1.035f,
            Bloom=night?1.14f:.91f, AmbientOcclusion=1.65f, Reflections=.46f
        });
        foreach(var x in new[]{-1,1})
        {
            void Glow(Vector3 p, float power, Vector3 color, float range)
            {
                var lamp = new GameObject("补光") { Position=p };
                lamp.Add(new PointLightComponent{Color=color,Intensity=power,Range=range});
                scene.Objects.Add(lamp);
            }
            Glow(new(x*1.64f,2.76f,-.61f),night?3.5f:1.6f,new(1,.21f,.043f),3.45f);
            Glow(new(x*2.58f,1.25f,1.28f),night?4.75f:1.8f,new(1,.3f,.055f),3.4f);
        }
    }
    foreach(var shot in group)
    {
        var watch=Stopwatch.StartNew();
        var cam=new FlyCamera{Position=shot.Pos};cam.Look(shot.Yaw,shot.Pitch);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(shot.Fov*PI/180,(float)width/height,.045f,350f);
        light.Rotation = new(shot.SunPitch,shot.SunYaw,0);
        var sun=World.Sun(light);
        var frame = new RenderFrame(width,height,cam.View,projection,cam.Position,sun,shot.Night?.28f:1,1.2f,true,false,false,null);
        renderer.PlanarReflection=null;
        if(!standard)
        {
            // Reflect both the optical center and basis, preserving clip-space coordinates on the water.
            var mirror = Matrix4x4.CreateReflection(new Plane(Vector3.UnitY,-water.WorldPosition.Y));
            var secondary = frame with { View=mirror*frame.View, CameraPosition=Vector3.Transform(cam.Position,mirror) };
            water.Enabled=false;
            try { renderer.PlanarReflection = new TextureMap("Reflection",width,height,renderer.Render(scene,secondary).ToArray()); }
            finally { water.Enabled=true; }
        }
        int count = standard?1:passes;
        float[] sum=new float[width*height*3];
        for (int pass=0;pass<count;pass++)
        {
            var data=frame;
            if(count>1)
            {
                var jitter = new Vector2(Halton(pass+1,2)-.5f,Halton(pass+1,3)-.5f);
                float phi = pass*2.3999632f;
                float radius = Sqrt((pass+.5f)/count)*shot.Aperture;
                var aperture = new Vector2(Cos(phi),Sin(phi))*radius;
                var pos=shot.Pos+cam.Right*aperture.X+cam.Up*aperture.Y;
                var proj=projection;
                proj.M31-=aperture.X*proj.M11/shot.Focus+jitter.X*2/width;
                proj.M32-=aperture.Y*proj.M22/shot.Focus+jitter.Y*2/height;
                var view=Matrix4x4.CreateLookAt(pos,pos+cam.Forward,cam.Up);
                data=frame with {CameraPosition=pos,View=view,Projection=proj};
            }
            var px=renderer.Render(scene,data);
            Parallel.For(0,height,y=>
            {
                int src=y*width*4, dst=y*width*3;
                for(int x=0;x<width;x++,src+=4)
                {
                    sum[dst++]+=linear[px[src]];
                    sum[dst++]+=linear[px[src+1]];
                    sum[dst++]+=linear[px[src+2]];
                }
            });
        }
        var pixels=new byte[sum.Length];
        Parallel.For(0,height,y=>{
            int end=(y+1)*width*3;
            for(int i=y*width*3;i<end;i++) pixels[i]=srgb[Math.Min(65535,(int)(.5f+sum[i]*65535/count))];
        });
        var image=BitmapSource.Create(width,height,96,96,PixelFormats.Bgr24,null,pixels,width*3);
        var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(image));
        using var file=File.Create(Path.Combine(folder,shot.Name+".png"));png.Save(file);
        Console.WriteLine($"{shot.Name} | {width} x {height} | {count} camera samples | {renderer.VisibleTriangleCount} triangles | {renderer.DrawCalls} draws | {watch.Elapsed.TotalSeconds:F2}s including readback + PNG");
    }
}
static float Halton(int n,int b)
{
    float sample=0, factor=1f/b;
    while(n>0) { sample+=factor*(n%b); n/=b; factor/=b; }
    return sample;
}
record Shot(string Name, Vector3 Pos, float Yaw, float Pitch, float Fov, float Focus, float Aperture, float SunYaw, float SunPitch, bool Night=false);
