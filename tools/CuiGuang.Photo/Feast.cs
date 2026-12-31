using System.Numerics;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using CuiGuang.Rendering;
using static System.MathF;

sealed class Feast
{
    public readonly Scene scene=World.Create(false);
    readonly GameObject actor=Rider.Create(),buddy=Buddy.Create(), foam=Spray(1),sprinkles=Spray(.84f);
    public readonly EnvironmentComponent env;
    readonly GameObject fill=new("反射补光");
    public float Angle, Elevation, Zoom=1;
    public bool Tracking;
    public Feast()
    {
        scene.Objects.RemoveAt(2);
        scene.Name="黄油滑行";
        env=scene.Objects[1].Add(new EnvironmentComponent{
            Exposure=-1.02f, Ambient=.82f, Bloom=1.04f, AmbientOcclusion=1.05f,
            FocusDistance=4.95f,Aperture=7.2f,FogDensity=.14f,FogTint=new(1,.69f,.43f),
            Saturation=1.075f,Contrast=1.04f, Vignette=1.12f, Cascades=false
        });
        actor.Scale=new(.83f);buddy.Scale=new(.86f);
        foam.Scale=new(.83f);sprinkles.Scale=new(.70f);
        fill.Add(new PointLightComponent { Range=1.42f,Intensity=.76f,Color=new(1,.47f,.094f) });
        scene.Objects.Add(fill);
        scene.Objects.AddRange([Room(),Kitchen.Create(),Tabletop.Props(),Track(),actor,buddy,foam,sprinkles]);
        void Light(Vector3 pos,Vector3 tint,float power,float range)
        {
            var item=new GameObject("面光") {Position=pos};scene.Objects.Add(item);
            item.Add(new PointLightComponent{Color=tint,Intensity=power,Range=range});
        }
        Light(new(-.32f,1.61f,3.47f),new(1,.67f,.36f),12.2f,6.9f);
        Light(new(-1.12f,3.07f,-3.65f),new(1,.56f,.19f),29,8.5f);
        Light(new(-4.32f,3.68f,-5.98f),new(1,.44f,.07f),11,4);
        Light(new(-5.5f,2.88f,-4.7f),new(.45f,.63f,1),11,8.4f);
        Light(new(1.76f,2.84f,1.96f),new(1,.67f,.37f),9,7.5f);
        Light(new(-2.8f,2.19f,1.7f),new(1,.65f,.25f),7.6f,4.5f);
        Light(new(5.7f,2.28f,-5.6f),new(.52f,.76f,1),18.6f,6);
    }
    static GameObject Room()
    {
        var m=new CookMesh();var plaster=m.Mat("石灰",.9f);
        var trim=m.Mat("橡木",.4f,0,0,10);
        foreach(int side in new[]{-1,1})
        {
            m.Box(plaster,0xAB7449,new(10*side,3,-6.8f),new(3.2f,10,.13f));
            m.Box(plaster,0x926347,new(11.45f,3,-1.3f),new(.1f,10,12.5f));
            m.Box(trim,0x613823,new(9.9f*side,1.6f,-6.65f),new(.135f,6,.28f));
            m.Box(trim,0x664638,new(11.26f*side,2.8f,-1.8f),new(.28f,9,15));
            for(int j=0;j<7;j++)
                m.Box(trim,0x96572B,new(11.14f*side,1.5f,-6+j*1.4f),new(.28f,5.55f,.094f));
        }
        m.Box(plaster,0xB4774A,new(0,5.8f,-6.82f),new(24,2.7f,.15f));
        m.Box(plaster,0x655043,new(0,-1.43f,0),new(25,.21f,21));
        return m.Build("室内");
    }
    static Vector3 PathPoint(float a)=>new(2.90f*Sin(a),.009f,-.15f+1.781f*Cos(a));
    static GameObject Track()
    {
        var m=new CookMesh();var syrup=m.Mat("蜂蜜",.147f,.31f,1.4f);
        var sparkle=m.Mat("碎光",.19f,.14f,4.25f);
        var r=new Random(910);
        Vector3 Lane(float a,float width)
            =>PathPoint(a)+new Vector3(width*Sin(a),.001f,width*Cos(a));
        for(int i=0;i<320;i++)
        {
            float a=Tau*i/320,b=Tau*(i+1)/320;
            float w=.153f+.044f*Cos(18*a)+.014f*Sin(47*a);
            float z=.153f+.044f*Cos(18*b)+.014f*Sin(47*b);
            m.Quad(syrup,0xFD9F0C,Lane(a,w),Lane(a,-w),Lane(b,-z),Lane(b,z));
            for(int j=-2;j<=2;j++)
            {
                float start=j*.108f+.024f*Sin(a*15+j*8)+.01f*Cos(a*53+j);
                float end=j*.108f+.024f*Sin(b*15+j*8)+.01f*Cos(b*53+j);
                if(Abs(j)==2&&Sin(a*7+j)<-.4) continue;
                float f=Abs(j)==2?.006f:.013f;
                var h=Vector3.UnitY*.0017f;
                m.Quad(sparkle,j%2==0?0xFFDB5F:0xFFBD32,Lane(a,start+f)+h,Lane(a,start-f)+h,Lane(b,end-f)+h,Lane(b,end+f)+h);
            }
            var p=Lane(a,(r.NextSingle()-.5f)*.76f);
            float radius=.004f+r.NextSingle()*.017f;
            m.Ball(syrup,0xFFC535,p,new(radius,.006f,radius),sides:5,rings:3);
        }
        return m.Build("融化轨迹");
    }
    static GameObject Spray(float size)
    {
        var m=new CookMesh();var drops=m.Mat("飞溅",.165f,.21f,2.7f,17);
        var dust=m.Mat("糖霜",.37f,0,3.2f,17);
        var rng=new Random(71);
        float R()=>rng.NextSingle();
        for(int i=0;i<560;i++)
        {
            float a=Tau*R(),r=.0015f+.012f*Pow(R(),4);
            float x=(.73f+.33f*R())*Cos(a);
            float z=(.38f+.19f*R())*Sin(a);
            m.Ball(i%2==0?drops:dust,i%2==0?0xFFB40D:0xFFF4C6,new(x,r+.006f,z),new(r,r*1.45f,r),sides:5,rings:3);
        }
        var splash=m.Mat("蜜浪",.21f,.02f,2.14f);
        for(int side=-1;side<=1;side+=2)
        {
            for(int j=0;j<19;j++)
            {
                float x=-.57f+1.25f*R(),z=side*(.247f+.087f*R()),height=.055f+.18f*R();
                var path=Enumerable.Range(0,9).Select(i=>
                {
                    float t=i/8f;
                    return new Vector3(x-.19f*t,.019f+height*(1-(1-t)*(1-t)),z+side*.107f*t);
                }).ToArray();
                m.Tube(splash,0xFFAE0B,path,.004f+R()*.004f,5);
                m.Ball(splash,0xFFDF55,path[^1],new(.012f,.019f,.012f),sides:7,rings:4);
            }
        }
        var obj=m.Build("水珠");obj.Scale=new(size);
        foreach(var mesh in obj.Meshes)
        {
            Vector2 pair=default;
            for(int j=0;j<mesh.Vertices.Length;j++)
            {
                if(j%24==0) pair=new(R(),.024f+.45f*Pow(R(),3));
                mesh.Vertices[j]=mesh.Vertices[j] with { UV=pair };
            }
        }
        return obj;
    }
    public RenderFrame Update(float t,int w,int h)
    {
        float a=t*.79f-.312f;
        void Slide(GameObject rider, GameObject dust,float angle)
        {
            Vector3 p=PathPoint(angle);
            float dir=Atan2(1.781f*Sin(angle),2.90f*Cos(angle))/GameObject.Rad;
            rider.Position=dust.Position=p;
            rider.Rotation=new(0,dir + (rider==actor?17:56)*Max(0,(.5f+.5f*Cos(angle))) +.8f*Sin(t*7),0);
            dust.Rotation=rider.Rotation;
        }
        Slide(actor,foam,a);
        Slide(buddy,sprinkles,a-.688f);
        fill.Position=actor.Position+Vector3.Transform(new Vector3(.14f,.29f,.48f),Quaternion.CreateFromAxisAngle(Vector3.UnitY,actor.Rotation.Y*GameObject.Rad));
        var origin=new Vector3(.0f,.85f,0);
        Vector3 eye=origin+new Vector3(6.3f*Sin(Angle),1.048f+Elevation,6.3f*Cos(Angle))*Zoom;
        if(Tracking)
        {
            origin=actor.Position+new Vector3(0,.57f,0);
            eye=origin+new Vector3(-1.7f,1.18f,3.17f)*Zoom;
        }
        var view=Matrix4x4.CreateLookAt(eye,origin,Vector3.UnitY);
        env.FocusDistance=Tracking?Vector3.Distance(eye,origin):Vector3.Distance(eye,new Vector3(0,.6f,1.18f));
        env.Aperture=h/240f;
        return new(w,h,view,Matrix4x4.CreatePerspectiveFieldOfView(40*GameObject.Rad,(float)w/h,.035f,80),
           eye,Vector3.Normalize(new(-.65f,1,-.48f)),1.09f,t,true,false,false,null);
    }
    public static void Save(byte[] pixels,int w,int h,string path)
    {
        var image=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
        using var file=File.Create(path);png.Save(file);
    }
    public static void Clip(string[] args)
    {
        const int w=1600,h=900,fps=30,count=240;
        using var encode=Process.Start(new ProcessStartInfo(args[1]){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            ArgumentList={"-v","error","-f","rawvideo","-pixel_format","bgra","-s","1600x900","-framerate","30","-i","pipe:0",
                "-an","-c:v","libx264","-threads","6","-preset","veryfast","-crf","15","-pix_fmt","yuv420p","-movflags","+faststart",args[2]}
        })!;
        using var renderer=new Renderer(false,RenderProfile.Studio);
        var stage=new Feast();
        var watch=Stopwatch.StartNew();
        using(var stream=encode.StandardInput.BaseStream)
        {
            for(int i=0;i<count;i++)
            {
                float sec=i/(float)fps;
                stage.Angle=.102f*Sin(sec*.7854f);
                stage.Elevation=.18f*(1-Cos(sec*.7854f));
                float t=-.024f+sec*Tau/(8*.79f);
                byte[] frame=renderer.Render(stage.scene,stage.Update(t,w,h));
                stream.Write(frame);
            }
        }
        encode.WaitForExit();
        if(encode.ExitCode!=0)throw new IOException("Video encoder failed.");
        Console.WriteLine($"Encoded {count} frames, total {watch.Elapsed.TotalSeconds:F2}s");
    }
    public static void Test(string[] args)
    {
        int width=int.Parse(args[2]), height=width*9/16;
        int n=int.Parse(args[3]);
        var folder=Directory.CreateDirectory(args[1]).FullName;
        var s=new Feast();
        using var renderer=new Renderer(false,RenderProfile.Studio);
        byte[] Render(float sec)=>renderer.Render(s.scene,s.Update(sec,width,height));
        Save(Render(0),width,height,Path.Combine(folder,"kitchen.png"));
        Save(Render(.56f),width,height,Path.Combine(folder,"turn.png"));
        s.Tracking=true; Save(Render(.12f),width,height,Path.Combine(folder,"follow.png"));s.Tracking=false;
        Console.WriteLine($"{renderer.DeviceName}  {width}x{height}  {renderer.Samples}x MSAA  {renderer.VisibleTriangleCount:N0} tris, {renderer.DrawCalls} draws");
        if(n<0)
        {
            for(int i=1;i<=-n;i++)
            {
                s.Angle=.102f*Sin(Tau*i/-n);
                s.Elevation=.18f*(1-Cos(Tau*i/-n));
                Save(Render(-.024f+i*Tau/(-n*.79f)),width,height,Path.Combine(folder,"path"+i+".png"));
            }
        }
        if(n<1)return;
        for(int i=0;i<36;i++)Render(i/60f);
        var values=new double[n];var watch=Stopwatch.StartNew();
        for(int i=0;i<n;i++)
        {
            double start=watch.Elapsed.TotalMilliseconds;
            s.Angle=.083f*Sin(i*.043f);
            Render(i/60f);
            values[i]=watch.Elapsed.TotalMilliseconds-start;
        }
        var sorted=values.Order().ToArray();
        string report=$"{renderer.DeviceName}, {width}x{height}, {renderer.Samples}x MSAA, {n} frames, mean {values.Average():F2} ms, P95 {sorted[(int)(n*.95)]:F2} ms, max {sorted[^1]:F2} ms, throughput {1000/values.Average():F1} fps (includes synchronous readback, excludes presentation)";
        Console.WriteLine(report);File.WriteAllText(Path.Combine(folder,"render.txt"),report);
    }
}
