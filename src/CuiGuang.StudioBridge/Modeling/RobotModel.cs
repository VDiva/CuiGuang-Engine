using System.Numerics;
using AlphaMode = SharpGLTF.Schema2.AlphaMode;

namespace CuiGuang.StudioBridge.Modeling;

// A fully editable example. Every disconnected piece uses the same geometry
// generators and material slots as the workbench and the model tools.
internal static class RobotModel
{
    const int Enamel=0, Brass=1, Ivory=2, Leather=3, Rubber=4, Steel=5, Lamp=6, Glass=7, Lens=8, Bronze=9;
    static ModelMaterial Surface(string name,string rgb,float metal,float roughness) =>
        new(name,ModelMaterial.ParseColor(rgb),metal,roughness);

    internal static readonly ModelMaterial[] Finishes =
    [
        Surface("青漆","#91BAA4",.24f,.4f), Surface("黄铜","#F4AF55",.72f,.28f),
        Surface("象牙","#FFDC9C",.08f,.48f), Surface("皮革","#A65125",0,.66f),
        Surface("橡胶","#57372D",0,.64f), Surface("精钢","#C2C6C8",.86f,.3f),
        Surface("暖灯","#FFB84A",0,.24f) with { Emission=6f },
        Surface("玻璃","#72FFAF43",.05f,.1f) with { Alpha=AlphaMode.BLEND }
    ];

    public static ModelDocument Build()
    {
        var doc = new ModelDocument { Materials = [..Finishes,
            Surface("黑晶镜片","#301E19",.24f,.16f), Surface("古铜包边","#9F592B",.65f,.38f)] };
        doc.Materials[Enamel]=ModelPatina.Weather(doc.Materials[Enamel]) with { Name="旧漆外壳" };
        var forward=Quaternion.CreateFromAxisAngle(Vector3.UnitX,MathF.PI/2);
        var sideways=Quaternion.CreateFromAxisAngle(Vector3.UnitZ,MathF.PI/2);
        void Turn(int start,Vector3 center,Quaternion rotation)
        {
            if (rotation==default) return;
            for(int i=start;i<doc.Vertices.Count;i++)
                doc.Vertices[i]=center+Vector3.Transform(doc.Vertices[i]-center,rotation);
        }
        int Box(Vector3 center,Vector3 size,float radius,int slot,Quaternion rotation=default)
        {
            int start=doc.Vertices.Count;
            int face=doc.AddRoundedBox(center,size,radius,radius<.08f ? 3 : 6,slot);
            Turn(start,center,rotation);
            return face;
        }
        int Wheel(Vector3 center,float radius,float height,float bevel,int slot,Quaternion rotation=default,int sides=32)
        {
            int start=doc.Vertices.Count;
            int face=doc.AddRoundCylinder(center,radius,height,bevel,sides,3,slot);
            Turn(start,center,rotation);
            return face;
        }
        void Ring(Vector3 center,float radius,float tube,int slot,Quaternion rotation=default,int sides=40)
        {
            int start=doc.Vertices.Count;
            doc.AddTorus(center,radius,tube,sides,10,slot);
            Turn(start,center,rotation);
        }
        void Ball(Vector3 center,Vector3 radii,int slot)
        {
            int start=doc.Vertices.Count;
            int first=doc.AddPrimitive("sphere",default);
            for(int i=start;i<doc.Vertices.Count;i++) doc.Vertices[i]=center+doc.Vertices[i]*radii;
            for(int f=first;f<doc.FaceCount;f++) doc.FaceMaterials[f]=slot;
        }
        void Bend(Vector3 a,Vector3 b,Vector3 c,float radius,int slot,int ribs=0) =>
            doc.AddTube(ModelDocument.QuadraticPath(a,b,c,16),radius,16,ribs,slot);

        // Lamp socket, tinted globe and luminous core.
        Box(new(0,1.67f,0),new(3.28f,1.86f,2.44f),.62f,Enamel);
        Wheel(new(0,2.65f,0),.38f,.2f,.08f,Brass);
        Wheel(new(0,2.91f,0),.155f,.42f,.035f,Bronze);
        Ring(new(0,2.93f,0),.15f,.018f,Brass);
        Wheel(new(0,3.12f,0),.235f,.16f,.04f,Brass);
        Wheel(new(0,3.32f,0),.045f,.3f,.02f,Brass);
        Ball(new(0,3.51f,0),new(.148f),Lamp);
        Ball(new(0,3.49f,0),new(.46f),Glass);
        Wheel(new(0,.675f,0),.95f,.27f,.115f,Rubber);
        Box(new(0,1.69f,1.29f),new(.6f,.77f,.28f),.13f,Brass);
        for(int sign=-1;sign<=1;sign+=2)
        {
            // Concentric lens rings and twelve rivets at 30-degree intervals.
            float x=.69f*sign;
            Wheel(new(x,1.66f,1.25f),.685f,.33f,.065f,Bronze,forward,56);
            Wheel(new(x,1.66f,1.405f),.67f,.2f,.057f,Brass,forward,56);
            Ring(new(x,1.66f,1.51f),.506f,.031f,Bronze,forward,56);
            Ball(new(x,1.66f,1.465f),new(.496f,.496f,.118f),Lens);
            var pin=Wheel(new(x,2.245f,1.513f),.026f,.032f,.012f,Bronze,forward,10);
            doc.CopyPart(pin,default,11,rotationAxis:2,stepDegrees:30,pivot:new(x,1.66f,0));
            var arc = Enumerable.Range(0,21).Select(i =>
            {
                float t=MathF.PI*i/20;
                return new Vector3(x+.216f*MathF.Cos(t),1.61f+.193f*MathF.Sin(t),1.575f);
            }).ToArray();
            doc.AddTube(arc,.059f,12,0,Lamp);
            Wheel(new(sign*1.66f,1.49f,0),.4f,.26f,.05f,Bronze,sideways);
            Wheel(new(sign*1.875f,1.49f,0),.441f,.32f,.082f,Enamel,sideways);
            Ring(new(sign*2.016f,1.49f,0),.345f,.023f,Brass,sideways);
            Wheel(new(sign*2.07f,1.49f,0),.257f,.17f,.082f,Brass,sideways);
        }

        // Sandwich front and rear service panels around the chassis.
        Box(new(0,-.75f,0),new(3.28f,2.68f,2.08f),.455f,Enamel);
        foreach(int side in new[]{-1,1})
        {
            float y=side>0 ? -.78f : -.74f;
            Box(new(0,y,1.055f*side),new(2.57f,2.21f,.18f),.09f,Bronze);
            Box(new(0,y,1.104f*side),new(2.51f,2.15f,.24f),.12f,side>0?Ivory:Enamel);
            foreach(int sx in new[]{-1,1})
            foreach(int sy in new[]{-1,1})
            {
                var p=new Vector3(sx*.991f,y+sy*.815f,1.25f*side);
                Wheel(p,.155f,.11f,.048f,Brass,forward,20);
                Box(p+Vector3.UnitZ*(side*.055f),new(.25f,.032f,.016f),.008f,Rubber,
                    Quaternion.CreateFromAxisAngle(Vector3.UnitZ,.75f*sx*sy));
            }
        }
        var vent=Box(new(0,-1.135f,-1.24f),new(1.34f,.155f,.15f),.075f,Enamel);
        doc.CopyPart(vent,new(0,.27f,0),3);

        // Tools tucked behind the stitched leather pocket.
        Box(new(.16f,-.596f,1.31f),new(.154f,.57f,.12f),.048f,Steel);
        var jaw = Enumerable.Range(0,25).Select(i =>
        {
            float t=(.70f+1.60f*i/24)*MathF.PI;
            return new Vector3(.16f+.216f*MathF.Cos(t),-.139f+.216f*MathF.Sin(t),1.31f);
        }).ToArray();
        doc.AddTube(jaw,.084f,12,0,Steel);
        Ring(new(.655f,-.223f,1.31f),.136f,.048f,Steel,forward,12);
        Bend(new(.59f,-.37f,1.31f),new(.55f,-.59f,1.31f),new(.5f,-.77f,1.31f),.058f,Steel);
        Wheel(new(-.39f,-.482f,1.31f),.086f,.45f,.04f,Steel);
        Wheel(new(-.39f,-.244f,1.31f),.041f,.23f,.017f,Steel);
        Box(new(0,-1.135f,1.362f),new(1.794f,1.18f,.38f),.187f,Leather);
        Box(new(0,-.733f,1.53f),new(1.83f,.318f,.18f),.083f,Leather);
        for(int i=0;i<14;i++)
        {
            float x=-.773f+.119f*i;
            foreach(float y in new[]{-.841f,-1.603f})
                Box(new(x,y,y< -1?1.54f:1.62f),new(.078f,.018f,.021f),.008f,Brass);
        }
        foreach(float x in new[]{-.796f,.796f})
        {
            int stitch=Box(new(x,-1.512f,1.537f),new(.019f,.078f,.021f),.008f,Brass);
            doc.CopyPart(stitch,new(0,.113f,0),5);
        }
        Box(new(0,-.942f,1.632f),new(.359f,.411f,.123f),.061f,Bronze);
        Wheel(new(0,-.942f,1.714f),.114f,.085f,.042f,Brass,forward,20);

        foreach(int s in new[]{-1,1})
        {
            // Corrugations follow the centreline, including the bent shoulders.
            Wheel(new(s*1.576f,-.196f,0),.54f,.213f,.083f,Bronze,sideways);
            Bend(new(s*1.68f,-.21f,0),new(s*2.22f,-.26f,0),new(s*2.51f,-.966f,.07f),.461f,Rubber,8);
            var tilt=Quaternion.CreateFromAxisAngle(Vector3.UnitZ,s*.333f);
            Wheel(new(s*2.547f,-1.077f,.072f),.512f,.35f,.081f,Ivory,tilt);
            Wheel(new(s*2.61f,-1.235f,.072f),.435f,.105f,.049f,Bronze,tilt);
            Box(new(s*2.66f,-1.502f,.09f),new(.747f,.77f,.826f),.286f,Ivory,tilt);
            for(int i=0;i<3;i++)
                Bend(new(s*2.886f,-1.698f,-.19f+.272f*i),new(s*2.782f,-2.075f,-.19f+.272f*i),
                    new(s*2.55f,-1.925f,-.19f+.272f*i),.164f,Ivory);
            Bend(new(s*2.517f,-1.431f,.388f),new(s*2.25f,-1.52f,.487f),
                new(s*2.232f,-1.703f,.356f),.152f,Ivory);

            doc.AddTube([new(s*.853f,-2.02f,0),new(s*1.007f,-3.081f,0)],.548f,24,6,Rubber);
            float x=1.06f*s;
            Box(new(x,-3.385f,.147f),new(1.78f,.814f,2.007f),.39f,Enamel);
            Box(new(x,-3.768f,.147f),new(1.883f,.341f,2.128f),.153f,Bronze);
            Box(new(x,-3.895f,.147f),new(1.843f,.101f,2.091f),.05f,Rubber);
            foreach(float dx in new[]{-.55f,0,.55f})
                Wheel(new(x+dx,-3.493f,1.126f),.098f,.087f,.041f,Brass,forward,16);
        }
        doc.Validate();
        return doc;
    }
}

internal sealed partial class ModelStudio
{
    void OpenRobot()
    {
        if (!MayDiscard()) return;
        var robot=RobotModel.Build();
        smooth=true;
        Replace(robot,"发条修理工");
        Look(.26f,.08f);
        view.Fit();
        SetStage(Stage.Material);
        Tell("已打开机器人示例。单击查看材质，切换到部件模式可单独调整每个零件。");
    }
}
