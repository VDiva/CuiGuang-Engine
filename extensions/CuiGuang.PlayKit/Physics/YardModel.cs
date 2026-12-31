using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using static CuiGuang.PlayKit.Physics.WorkshopWorld;

namespace CuiGuang.PlayKit.Physics;

/// <summary>Meshes are shared. A single local transform is updated for each moving body.</summary>
internal sealed partial class YardModel
{
    static readonly MeshGeometry3D Cube = CubeMesh();
    static readonly MeshGeometry3D Gem = CrystalMesh();
    static readonly MeshGeometry3D Orb = Round(0, .5, false);
    static readonly MeshGeometry3D Pill = Round(.5, .39, false);
    static readonly MeshGeometry3D Tire = Round(.5, .5, true);
    readonly Dictionary<Part,(Model3DGroup Group,MatrixTransform3D Transform)> visuals = [];
    readonly Dictionary<Part,GeometryModel3D> shadows = [];
    readonly List<MatrixTransform3D> links = [];
    readonly Dictionary<uint,Material> paints = [];
    readonly MeshGeometry3D sail = new();
    readonly WorkshopWorld world;
    readonly Model3DGroup root = new();
    public ModelVisual3D Scene { get; }

    static Point3D P(Vector3 p) => new(p.X,p.Y,p.Z);
    static System.Windows.Media.Media3D.Quaternion Q(System.Numerics.Quaternion q) => new(q.X,q.Y,q.Z,q.W);
    static void Face(MeshGeometry3D mesh,Point3D a,Point3D b,Point3D c,Point3D? d=null)
    {
        int n=mesh.Positions.Count;
        mesh.Positions.Add(a); mesh.Positions.Add(b); mesh.Positions.Add(c);
        mesh.TriangleIndices.Add(n); mesh.TriangleIndices.Add(n+1); mesh.TriangleIndices.Add(n+2);
        if (d is { } p)
        {
            mesh.Positions.Add(p);
            mesh.TriangleIndices.Add(n); mesh.TriangleIndices.Add(n+2); mesh.TriangleIndices.Add(n+3);
        }
    }
    static MeshGeometry3D CubeMesh()
    {
        var m=new MeshGeometry3D();
        for (int i=0;i<3;i++)
        foreach (int sign in new[] { -1,1 })
        {
            Point3D At(double x,double y) => i switch
            {
                0 => new(.5*sign,x*sign,y),
                1 => new(y,.5*sign,x*sign),
                _ => new(x*sign,y,.5*sign)
            };
            Face(m,At(-.5,-.5),At(.5,-.5),At(.5,.5),At(-.5,.5));
        }
        m.Freeze(); return m;
    }
    static MeshGeometry3D CrystalMesh()
    {
        var m=new MeshGeometry3D();
        int[] loop=[2,5,3,4];
        for(int i=0;i<4;i++)
        {
            var a=P(CrystalPoints[loop[i]]); var b=P(CrystalPoints[loop[(i+1)%4]]);
            Face(m,P(CrystalPoints[0]),a,b);
            Face(m,P(CrystalPoints[1]),b,a);
        }
        m.Freeze(); return m;
    }
    static MeshGeometry3D Round(double stem,double radius,bool cylinder)
    {
        var mesh=new MeshGeometry3D();
        const int N=20;
        for(int i=0;i<N;i++)
        {
            Point3D Pt(int longitude,int band)
            {
                double theta=longitude*Math.Tau/N;
                double phi=(Math.Clamp(band>5 ? band-1 : band,0,10)-5)*Math.PI/10;
                double r=radius*Math.Cos(phi);
                return new(r*Math.Cos(theta),radius*Math.Sin(phi)+(band>5?stem:-stem),r*Math.Sin(theta));
            }
            if (cylinder)
            {
                Face(mesh,Pt(i,5),Pt(i,6),Pt(i+1,6),Pt(i+1,5));
                Face(mesh,new(0,stem,0),Pt(i+1,6),Pt(i,6));
                Face(mesh,new(0,-stem,0),Pt(i,5),Pt(i+1,5));
            }
            else
                for(int j=0;j<11;j++)
                {
                    if (stem==0 && j==5) continue;
                    if (j==0) Face(mesh,Pt(i,j),Pt(i,j+1),Pt(i+1,j+1));
                    else if (j==10) Face(mesh,Pt(i,j),Pt(i,j+1),Pt(i+1,j));
                    else Face(mesh,Pt(i,j),Pt(i,j+1),Pt(i+1,j+1),Pt(i+1,j));
                }
        }
        mesh.Freeze(); return mesh;
    }

    Material Paint(uint rgb)
    {
        if (paints.TryGetValue(rgb,out var material)) return material;
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb));
        var paint = new DiffuseMaterial(brush);
        paint.Freeze();
        return paints[rgb]=paint;
    }
    void Insert(Model3DGroup group,MeshGeometry3D mesh,uint color,Vector3 size,Vector3 offset)
    {
        var matrix=Matrix3D.Identity;
        matrix.Scale(new(size.X,size.Y,size.Z)); matrix.Translate(new(offset.X,offset.Y,offset.Z));
        var item=new GeometryModel3D(mesh,Paint(color)) {Transform=new MatrixTransform3D(matrix)};
        item.Freeze();
        group.Children.Add(item);
    }
    public YardModel(WorkshopWorld world)
    {
        this.world=world;
        Scene = new ModelVisual3D { Content=root };
        root.Children.Add(new AmbientLight(Color.FromRgb(113,130,148)));
        root.Children.Add(new DirectionalLight(Color.FromRgb(210,215,206), new(-.6,-1,-.47)));
        root.Children.Add(new DirectionalLight(Color.FromRgb(52,94,110), new(.4,-.2,.6)));
        for (int i=-11;i<12;i++) Insert(root,Cube,0x344c5b,new(.018f,.004f,16),new(i,.002f,0));
        for (int i=-7;i<8;i++) Insert(root,Cube,0x344c5b,new(24,.004f,.018f),new(0,.002f,i));
        for(int i=-5;i<5;i++)
            Insert(root,Cube,0xd4c08a,new(.72f,.007f,.075f),new(i*1.53f,.005f,4.25f));
        int rows=world.Cloth.GetLength(1),cols=world.Cloth.GetLength(0);
        for (int j=0;j<rows-1;j++)
        for (int i=0;i<cols-1;i++)
        {
            int n=j*cols+i;
            foreach(int v in new[]{n,n+cols,n+1,n+1,n+cols,n+cols+1}) sail.TriangleIndices.Add(v);
        }
        root.Children.Add(new GeometryModel3D(sail,Paint(0x26bdac)){BackMaterial=Paint(0x218782)});
        foreach(var _ in world.Chain)
        {
            var t=new MatrixTransform3D(); links.Add(t);
            root.Children.Add(new GeometryModel3D(Cube,Paint(0xd7ae73)){Transform=t});
        }
        Update();
    }

    Model3DGroup Make(Part p)
    {
        var group=new Model3DGroup();
        void Block(uint tint,Vector3 size,Vector3 off) => Insert(group,Cube,tint,size,off);
        var mesh = p.Shape switch { Form.Wheel=>Tire, Form.Capsule=>Pill, Form.Sphere=>Orb, Form.Crystal=>Gem, _=>Cube };
        Insert(group,mesh,p.Tint,p.Shape is Form.Capsule or Form.Crystal ? Vector3.One : p.Size,Vector3.Zero);
        if (p == world.Chassis)
        {
            Block(0x317f89,new(1.6f,.63f,1.52f),new(-.14f,.58f,0));
            Block(0xf6c67d,new(1.68f,.08f,1.62f),new(-.14f,.91f,0));
            foreach(int s in new[]{-1,1})
            {
                Block(0x223847,new(1.35f,.34f,.05f),new(-.14f,.62f,s*.765f));
                Block(0xf4e7ac,new(.06f,.16f,.4f),new(1.68f,.05f,s*.5f));
                Block(0xc44e46,new(.06f,.15f,.32f),new(-1.68f,.05f,s*.5f));
            }
        }
        else if (p.Shape == Form.Wheel)
        {
            Insert(group,Tire,0x99b9bd,new(.59f,.36f,.59f),Vector3.Zero);
            Block(0x455865,new(.52f,.37f,.09f),Vector3.Zero);
        }
        else if (p.Kind == Role.Crate)
        {
            foreach (float x in new[]{-.34f,.34f}) Block(0x995c3d,new(.086f,p.Size.Y+.02f,p.Size.Z+.02f),new(x*p.Size.X,0,0));
            Block(0xfce4b7,new(.36f,.3f,.018f),new(0,.1f,p.Size.Z*.5f));
        }
        else if (p.Kind==Role.Door)
        {
            foreach(float y in new[]{-1.2f,1.2f}) Block(0x315862,new(3.21f,.2f,.23f),new(0,y,0));
            Block(0xf2c972,new(.16f,.15f,.3f),new(1.23f,0,0));
        }
        else if (p.Kind==Role.Plate)
            for(int i=-2;i<=2;i++) Block(0x4e4746,new(.22f,.01f,1.35f),new(.4f*i,.05f,0));
        else if (p.Kind == Role.Lid)
            Block(0xf3d692,new(.32f,.36f,.08f),new(0,-.15f,.73f));
        else if (p.Kind==Role.Lift)
            foreach(float z in new[]{-1.45f,1.45f}) Block(0x76e9d1,new(3.25f,.064f,.14f),new(0,.19f,z));
        return group;
    }
    public void Update()
    {
        if (visuals.Count>0)
            foreach (var (p,v) in visuals)
                if (!world.Contains(p))
                {
                    root.Children.Remove(v.Group);
                    visuals.Remove(p);
                    if (shadows.Remove(p,out var old)) root.Children.Remove(old);
                }
        foreach(var p in world.Parts)
        {
            if (p.Shape==Form.Cloth) continue;
            if (!visuals.TryGetValue(p,out var item))
            {
                var group=Make(p);
                var transform=new MatrixTransform3D();
                group.Transform=transform;
                root.Children.Add(group);
                visuals[p]=item=(group,transform);
                if (p.Kind is Role.Crate or Role.Brick or Role.Shard or Role.Vehicle or Role.Chain or Role.Lift or Role.Door)
                {
                    var mesh=((GeometryModel3D)group.Children[0]).Geometry;
                    var shadow=new GeometryModel3D(mesh,Paint(0x101f2c)) { Transform=new MatrixTransform3D() };
                    shadows.Add(p,shadow);
                    root.Children.Add(shadow);
                }
            }
            else if (p.Kind is Role.Fixed or Role.Ground or Role.Plate) continue;
            var matrix=Matrix3D.Identity;
            matrix.Rotate(Q(p.Rotation));
            matrix.Translate((Vector3D)P(p.Position));
            item.Transform.Matrix=matrix;
            if(shadows.TryGetValue(p,out var cast))
            {
                var local=((GeometryModel3D)item.Group.Children[0]).Transform.Value;
                local.Append(matrix);
                // Project the physical hull along the key light onto the workshop floor.
                local.Append(new Matrix3D(1,0,0,0, -.48,.0004,-.33,0, 0,0,1,0, 0,.014,0,1));
                if (Math.Abs(local.OffsetX)>11.7 || Math.Abs(local.OffsetZ)>7.7 || p.Position.Y<0)
                    local.OffsetY=-10;
                ((MatrixTransform3D)cast.Transform).Matrix=local;
            }
        }
        var points=new Point3DCollection(world.Cloth.Length);
        for(int j=0;j<world.Cloth.GetLength(1);j++)
        for(int i=0;i<world.Cloth.GetLength(0);i++) points.Add(P(world.Cloth[i,j].Position));
        sail.Positions=points;
        for(int k=0;k<links.Count;k++)
        {
            var (a,b)=world.Chain[k];
            var start=a.Position+(k==0 ? Vector3.Transform(new Vector3(1.74f,0,0),a.Rotation) : default);
            var v=b.Position-start;
            var axis=Vector3D.CrossProduct(new(0,1,0),(Vector3D)P(v));
            var m=Matrix3D.Identity;
            m.Scale(new(.067,v.Length(),.067));
            if(axis.LengthSquared>1e-10)
                m.Rotate(new System.Windows.Media.Media3D.Quaternion(axis,Vector3D.AngleBetween(new(0,1,0),(Vector3D)P(v))));
            m.Translate((Vector3D)P(start+v*.5f));
            links[k].Matrix=m;
        }
    }
}
