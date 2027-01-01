using System.Numerics;
using static System.MathF;

namespace CuiGuang.StudioBridge.Modeling;

// Author the orthographic profiles in a common 800-unit drawing space.
// X points right, Y down and Z towards the viewer. The soles sit on world Y=0.
internal sealed partial class FoxModel
{
    const int Fur=0, Cream=1, Cocoa=2, Moss=3, Leaf=4, Linen=5, Boot=6, Hide=7, Tan=8,
        Gold=9, Bronze=10, Thread=11, Flax=12, Dark=13, White=14, Iris=15, Pupil=16,
        Spark=17, Mouth=18, Tongue=19, Nose=20;
    const float Scale=.0025f;
    static Vector3 World(Vector3 p) => new(p.X*Scale,(834-p.Y)*Scale,p.Z*Scale);
    static ModelMaterial Finish(string name,string color,float rough=.65f,float metal=0) =>
        new(name,ModelMaterial.ParseColor(color),metal,rough);
    static ModelMaterial Fabric(string name,string color,TextileKind kind=TextileKind.Terry,bool twoSided=false) =>
        ModelTextile.Apply(Finish(name,color) with {DoubleSided=twoSided},kind);

    readonly ModelDocument doc=new() { Materials=[
        Fabric("赤狐 · 毛圈绒","#FF7823"), Fabric("奶油白 · 毛圈绒","#FFF0D7"), Fabric("可可 · 毛圈绒","#61352B"),
        Fabric("苔绿 · 针织披风","#526D38",TextileKind.Knit,twoSided:true),
        Fabric("叶绿 · 毛线滚边","#78944E",TextileKind.Yarn), Fabric("亚麻 · 外衣","#E6C398",TextileKind.Weave),
        Fabric("栗棕 · 靴子","#603A33",TextileKind.Leather), Fabric("鞍棕 · 皮带","#8B4D35",TextileKind.Leather),
        Fabric("蜂蜜 · 挎包","#E9A95E",TextileKind.Leather), Finish("鎏金","#FFC55C",.3f,.72f),
        Finish("古铜","#B16B35",.4f,.6f), Finish("金色绣线","#FFD464"), Finish("本色绣线","#F9D6A6"),
        Finish("深棕包边","#3B211C"), Finish("瓷白 · 眼睛","#FFF4E7",.36f), Finish("琥珀 · 虹膜","#994719",.26f),
        Finish("墨晶 · 瞳孔","#1C1010",.22f), Finish("眼神光","#FFFFFF",.2f) with {Emission=.45f},
        Finish("口腔","#561C18",.9f), Fabric("舌尖","#E05A5B",TextileKind.Weave), Fabric("鼻尖","#59302A",TextileKind.Leather)
    ] };
    readonly List<(int First,string Name)> groups=[];

    public static ModelDocument Build(bool fibers=true)
    {
        var fox=new FoxModel();
        fox.Head();
        fox.Tail();
        fox.Limbs();
        fox.Outfit();
        fox.GroupParts();
        if(fibers) fox.Fibers();
        fox.doc.Validate();
        return fox.doc;
    }

    void Fibers()
    {
        // Displace the cloth before adding the pile. Keep the tight facial
        // details, exposed mouth, stitching and buckles clear of flyaways.
        int[] Faces(Func<int,bool> include) => Enumerable.Range(0,doc.FaceCount)
            .Where(f=>include(doc.FaceMaterials[f])).ToArray();
        ModelTextileRelief.Apply(doc,Faces(m=>m==Moss),TextileKind.Knit,.0045f,1);
        ModelTextileRelief.Apply(doc,Faces(m=>m is Fur or Cream or Cocoa),TextileKind.Terry,.005f,1);
        bool Clear(Vector3 p)
        {
            float x=Abs(p.X/Scale), y=834-p.Y/Scale, z=p.Z/Scale;
            return z<55 || x>100 || y<194 || y>407;
        }
        var surface=Faces(m=>m is Fur or Cream or Cocoa)
            .Where(f=>Clear(doc.Vertices[doc.Indices[3*f]])).ToArray();
        ModelFiberFuzz.Add(doc,surface,12800,.014f,.00175f);
    }

    void Part(string name,Action draw)
    {
        groups.Add((doc.Vertices.Count,name));
        draw();
    }

    // The workbench represents each connected mesh by an anchor vertex.
    // Parent small disconnected details (catchlights, stitches) to their piece.
    void GroupParts()
    {
        doc.ObjectParts();
        int group=-1, parent=0, child=0;
        for(int i=0;i<doc.Objects.Count;i++)
        {
            var node=doc.Objects[i];
            if(group+1<groups.Count && node.Anchor>=groups[group+1].First)
            {
                group++;
                parent=node.Id;
                child=0;
                doc.Objects[i]=node with { Name=groups[group].Name };
            }
            else doc.Objects[i]=node with { Parent=parent, Name=$"{groups[group].Name} · {++child}" };
        }
    }

    // Use arc length for fabric density. On a closed profile an integral repeat
    // count keeps the rear seam aligned as successive rings shrink or grow.
    // Keep a split UV seam, but collapse coincident rows at poles to triangle fans.
    void Patch(int columns,int rows,Func<float,float,Vector3> point,int slot,bool flip=false,
        Func<float,float,int>? color=null,int repeats=0)
    {
        int[] previous=new int[columns+1], current=new int[columns+1];
        var line=new Vector3[columns+1];
        var distance=new float[columns+1];
        float height=0;
        void Triangle(int a,int b,int c,int material)
        {
            if(a==b || b==c || c==a) return;
            doc.Indices.Add(a);
            doc.Indices.Add(flip?c:b);
            doc.Indices.Add(flip?b:c);
            doc.FaceMaterials.Add(material);
        }
        for(int j=0;j<=rows;j++)
        {
            float v=(float)j/rows;
            float step=0;
            for(int i=0;i<=columns;i++)
            {
                line[i]=point((float)i/columns,v);
                if(i>0) distance[i]=distance[i-1]+Vector3.Distance(line[i-1],line[i]);
                if(j>0) step+=Vector3.Distance(doc.Vertices[previous[i]],World(line[i]))/Scale;
            }
            height+=step/(columns+1);
            for(int i=0;i<=columns;i++)
            {
                if(j>0 && Vector3.DistanceSquared(doc.Vertices[previous[i]],World(line[i]))<1e-6f*Scale*Scale)
                    current[i]=previous[i];
                else if(i>0 && Vector3.DistanceSquared(line[i],line[i-1])<1e-6f) current[i]=current[i-1];
                else
                {
                    current[i]=doc.Vertices.Count;
                    doc.Vertices.Add(World(line[i]));
                    float u=repeats>0 ? repeats*((float)i/columns-.5f) : (distance[i]-distance[columns]*.5f)/128;
                    doc.UV.Add(new(distance[columns]<.001f?0:u,height/128));
                    doc.Weights.Add(ModelWeight.Rigid(0));
                }
                if(j==0 || i==0) continue;
                int material=color?.Invoke((i-.5f)/columns,(j-.5f)/rows)??slot;
                Triangle(previous[i-1],current[i-1],current[i],material);
                Triangle(previous[i-1],current[i],previous[i],material);
            }
            (previous,current)=(current,previous);
        }
    }

    static Vector3 Rotate(Vector3 p,float angle)
    {
        var (s,c)=SinCos(angle);
        return new(p.X*c-p.Y*s,p.X*s+p.Y*c,p.Z);
    }

    void Ball(Vector3 center,Vector3 radii,int slot,int sides=24,int rows=14,float angle=0) =>
        Patch(sides,rows,(u,v)=>
        {
            var (s,c)=SinCos((u-.5f)*Tau);
            var (r,y)=SinCos(v*PI);
            return center+Rotate(radii*new Vector3(s*r,-y,c*r),angle);
        },slot,repeats:Math.Max(1,(int)Round(PI*(radii.X+radii.Z)/128)));

    void Box(Vector3 center,Vector3 size,float radius,int slot,float angle=0,int segments=3)
    {
        int start=doc.Vertices.Count;
        doc.AddRoundedBox(Vector3.Zero,size,radius,segments,slot);
        for(int i=start;i<doc.Vertices.Count;i++)
        {
            var p=doc.Vertices[i];
            doc.Vertices[i]=World(center+Rotate(new(p.X,-p.Y,p.Z),angle));
            doc.UV[i]*=new Vector2(size.X,size.Y)/128;
        }
    }

    void Tube(IReadOnlyList<Vector3> path,float radius,int slot,int sides=8)
    {
        int start=doc.Vertices.Count;
        doc.AddTube(path.Select(World).ToArray(),radius*Scale,sides,0,slot);
        float length=2*radius;
        for(int i=1;i<path.Count;i++) length+=Vector3.Distance(path[i-1],path[i]);
        for(int i=start;i<doc.Vertices.Count;i++) doc.UV[i]*=new Vector2(Tau*radius,length)/128;
    }

    void Stitch(IReadOnlyList<Vector3> path,int slot,float dash=11,float gap=6,float radius=1.3f)
    {
        var lengths=new float[path.Count];
        for(int i=1;i<path.Count;i++) lengths[i]=lengths[i-1]+Vector3.Distance(path[i-1],path[i]);
        int index=1;
        Vector3 At(float d)
        {
            while(index<path.Count-1 && lengths[index]<d) index++;
            return Vector3.Lerp(path[index-1],path[index],(d-lengths[index-1])/Max(.0001f,lengths[index]-lengths[index-1]));
        }
        int count=(int)((lengths[^1]+gap)/(dash+gap));
        for(int i=0;i<count;i++)
        {
            float d=(lengths[^1]+gap-count*(dash+gap))*.5f+i*(dash+gap);
            var a=At(d);
            var b=At(d+dash);
            Patch(5,3,(u,v)=>
            {
                var axis=Vector3.Normalize(b-a);
                var side=Vector3.Normalize(Vector3.Cross(axis,Abs(axis.Y)>.9f?Vector3.UnitX:Vector3.UnitY));
                var (s,c)=SinCos(u*Tau);
                return Vector3.Lerp(a,b,v==0?0:v==1?1:v<.5f?.12f:.88f)
                    +(v==0||v==1?0:radius)*(c*side+s*Vector3.Cross(axis,side));
            },slot);
        }
    }
}

internal sealed partial class ModelStudio
{
    void OpenFox(bool fibers=true)
    {
        if(!MayDiscard()) return;
        var fox=FoxModel.Build(fibers);
        smooth=true;
        Replace(fox,fibers?"橡果小游侠":"橡果小游侠 · 基础网格");
        fiberSelection=false;
        Look(0,0);
        view.Fit();
        SetStage(Stage.Material);
        Tell(fibers?"毛绒狐狸已包含织物起伏和绒毛。要调整生成参数，可打开「示例 → 狐狸基础网格」。"
            :"已载入织物材质。请在「纤维造型」中先生成表面起伏，再生成绒毛。");
    }
}
