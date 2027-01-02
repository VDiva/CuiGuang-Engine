using System.Numerics;
using CuiGuang.Core;
using V = System.Numerics.Vector3;

static void Require(bool pass,string label)
{
    if (!pass) throw new InvalidOperationException(label);
}

static bool Near(V a,V b,float tolerance=.00005f) => V.Distance(a,b)<tolerance;
static V[] Sheet(int columns,int rows) => Enumerable.Range(0,columns*rows)
    .Select(i=>new V(i%columns/(columns-1f),1-i/columns/(rows-1f),0)).ToArray();
static Mesh Plane(int columns,int rows)
{
    var vertices=Sheet(columns,rows).Select(p=>new Vertex(p,V.UnitZ,Vector4.One,new(p.X,1-p.Y))).ToArray();
    List<int> indices=[];
    for (int y=1;y<rows;y++)
    for (int x=1;x<columns;x++)
    {
        int n=y*columns+x;
        indices.AddRange([n-columns-1,n-1,n,n-columns-1,n,n-columns]);
    }
    return new(vertices,indices.ToArray(),new("cloth"));
}
static GameObject Wind(Scene scene,float strength)
{
    var source=new GameObject("wind") { Rotation=new(0,-90,0) };
    source.Add(new WindZoneComponent {Strength=strength,Turbulence=0});
    scene.AddObject(source);
    return source;
}
static void Simulate(Scene scene,int steps,float dt=1f/60)
{
    for (int j=0;j<steps;j++) scene.Update(dt);
}

void Curtain()
{
    var scene=new Scene();
    var owner=new GameObject("curtain") { Position=new(3,2,-1),Scale=new(2,1,1) };
    var source=Plane(17,19);
    owner.Meshes.Add(source);
    owner.Meshes.Add(new Mesh([source.Vertices[^1],source.Vertices[^2],source.Vertices[^18]],
        [0,1,2],new("embroidery")));
    var cloth=owner.Add(new ClothComponent {FollowMeshes="1", SelfCollision=true});
    cloth.SetGrid(5,7,Sheet(5,7));
    scene.AddObject(owner);
    var wind=Wind(scene,2);
    var camera=new GameObject("camera");
    camera.Add(new CameraComponent());
    scene.AddObject(camera);
    var lamp=new GameObject("sun");
    lamp.Add(new LightComponent());
    scene.AddObject(lamp);
    Require(Near(WindField.Sample(scene,owner.Position,.4f),V.UnitZ*2),"world wind direction");
    wind.Get<WindZoneComponent>()!.Radius=1;
    Require(WindField.Sample(scene,owner.Position,.4f)==V.Zero,"wind radius");
    wind.Get<WindZoneComponent>()!.Radius=0;
    scene.Start();
    Simulate(scene,50);
    Require(cloth.SimulationError==null && cloth.ParticleCount==35,"grid bind");
    Require(Near(cloth.GetWorldPoint(0),new(3,3,-1)) && Near(cloth.GetWorldPoint(4),new(5,3,-1)),"pinned top");
    Require(cloth.GetWorldPoint(34).Z>-.93f,"wind response");
    Require(owner.Meshes[0].RestMesh==source && owner.Meshes[0].Indices==source.Indices,"stable topology");
    Require(Near(owner.Meshes[0].Vertices[^1].Position,owner.Meshes[1].Vertices[0].Position),"hem follows");
    Require(owner.Meshes[0].Vertices.All(v=>Math.Abs(v.Normal.LengthSquared()-1)<.001f),"normals");
    Require(owner.Meshes[0].Vertices.Any(v=>v.Normal.Y>.01f || v.Normal.Y<-.01f),"normals follow bending");
    var snapshot=new RenderSnapshot();
    snapshot.Capture(scene);
    var saved=snapshot.Scene.Objects[0].Meshes[0];
    var frozen=saved.Vertices.ToArray();
    owner.Position+=.6f*V.UnitZ;
    Simulate(scene,8);
    Require(Near(cloth.GetWorldPoint(0),new(3,3,-.4f)),"moving root");
    Require(saved.IsDeformed && saved.Vertices.SequenceEqual(frozen) && !saved.Vertices.SequenceEqual(owner.Meshes[0].Vertices),
        "snapshot isolation");
    var copy=scene.Clone();
    var other=copy.Objects[0].Get<ClothComponent>()!;
    Require(other.ParticleCount==0 && copy.Objects[0].Meshes[0]==source,"no live state in clones");
    other.ControlPoints[0]=V.Zero;
    Require(cloth.ControlPoints[0]!=V.Zero,"independent control points");
    foreach(bool binary in new[]{true,false})
    {
        using var stream=new MemoryStream();
        if (binary) SceneFile.Write(scene,stream); else SceneFile.WriteText(scene,stream);
        using var input=new MemoryStream(stream.ToArray());
        var loaded=SceneFile.Read(input);
        var loadedCurtain=loaded.Objects[0];
        Require(loadedCurtain.Meshes[0].Vertices.SequenceEqual(source.Vertices),"rest geometry serialization");
        Require(loadedCurtain.Get<ClothComponent>()!.ControlPoints.SequenceEqual(cloth.ControlPoints),"grid serialization");
        loaded.Update(1f/60);
        Require(loadedCurtain.Meshes[0].IsDeformed,"loaded scene automatic update");
    }
    cloth.Enabled=false;
    scene.Update(1f/60);
    Require(owner.Meshes[0]==source && !owner.Meshes[1].IsDeformed && cloth.ParticleCount==0,"disable releases stream");
    Console.WriteLine("PASS shared wind, cloth cage, trim, motion, normals, clone, snapshots, CGS1/CGS2");
}

void WeldedSheet()
{
    var scene=new Scene();
    var owner=new GameObject("mesh");
    var quad=Plane(2,2);
    var mesh=new Mesh(quad.Indices.Select(i=>quad.Vertices[i]).ToArray(),[0,1,2,3,4,5],quad.Material);
    owner.Meshes.Add(mesh);
    scene.AddObject(owner);
    var cloth=owner.Add(new ClothComponent {PinWeights=[1,0,0,1]});
    Wind(scene,2.8f);
    FabricSimulation.Step(scene,1f/60);
    Require(cloth.ParticleCount==4 && owner.Meshes[0].IsDeformed,"weld UV seams");
    Simulate(scene,35);
    var vertices=owner.Meshes[0].Vertices;
    Require(Near(vertices[0].Position,vertices[3].Position) && Near(vertices[2].Position,vertices[4].Position),"welded split corners");
    Require(vertices[2].Position.Z>.12f && Near(vertices[5].Position,mesh.Vertices[5].Position),"explicit pin weights");
    owner.Components.Remove(cloth);
    scene.Update(.02f);
    Require(owner.Meshes[0]==mesh,"removed component restores rest mesh");
    Console.WriteLine("PASS automatic mesh topology, seam welding, explicit weights, removal");
}

void Cable()
{
    var scene=new Scene();
    var owner=new GameObject("cable");
    owner.Meshes.Add(Plane(2,17));
    var cord=owner.Add(new StrandComponent {EndAnchor="whale", EndOffset=new(.1f,.1f,0), BendStiffness=.015f});
    cord.SetPath(Enumerable.Range(0,17).Select(i=>new V(.5f,1-i/16f,.14f*MathF.Sin(MathF.PI*i/16))).ToArray());
    scene.AddObject(owner);
    var anchor=new GameObject("whale") { Position=new(.4f,-.1f,0) };
    scene.AddObject(anchor);
    Wind(scene,2);
    Simulate(scene,35);
    Require(Near(cord.GetWorldPoint(0),new(.5f,1,0)) && Near(cord.GetWorldPoint(16),new(.5f,0,0)),"both anchors");
    anchor.Position=new(.45f,-.08f,-.1f);
    Simulate(scene,120);
    Require(Near(cord.GetWorldPoint(16),new(.55f,.02f,-.1f)),"named endpoint");
    float length=0;
    for (int i=1;i<cord.ParticleCount;i++) length+=V.Distance(cord.GetWorldPoint(i),cord.GetWorldPoint(i-1));
    Require(length is >1 and <1.12f,"cord length");
    scene.AddObject(new GameObject("whale"));
    scene.Update(1f/60);
    Require(cord.SimulationError!=null,"ambiguous anchor");
    Console.WriteLine($"PASS moving cord anchors, constrained length {length:F4} m, ambiguity");
}

void Obstacles()
{
    foreach(var shape in new[]{CollisionShape.Box,CollisionShape.Sphere,CollisionShape.Capsule})
    {
        var scene=new Scene();
        var owner=new GameObject("free");
        owner.Meshes.Add(Plane(3,3));
        var cloth=owner.Add(new ClothComponent{PinTop=false,Gravity=0,StretchStiffness=0,BendStiffness=0,Thickness=.04f});
        scene.AddObject(owner);
        var obstacle=new GameObject("pillar"){Position=new(.5f,.5f,-.09f),Rotation=new(0,15,0)};
        obstacle.Add(new ColliderComponent {Shape=shape,Size=new(.4f,.45f,.4f)});
        scene.AddObject(obstacle);
        scene.Update(1f/120);
        Require(owner.Meshes[0].Vertices[4].Position.Z>.14f,"particle contact "+shape);
    }
    var flowScene=new Scene();
    var current=new GameObject("water"){Position=new(0,1,0),Scale=new(20,1,20)};
    current.Add(new WaterFlowComponent {Speed=1.5f,Drag=8,Buoyancy=2,WaveHeight=.03f});
    flowScene.AddObject(current);
    var item=new GameObject("soaked");
    item.Meshes.Add(Plane(3,4));
    item.Add(new ClothComponent{WaterInfluence=1});
    flowScene.AddObject(item);
    Simulate(flowScene,25);
    Require(item.Meshes[0].Vertices[^1].Position.Z>.12f,"water current");
    Console.WriteLine("PASS oriented box, sphere, capsule and moving water");
}

void Folds()
{
    // Let the unsupported middle row fall onto the anchored hem. With the
    // structural constraints disabled, only point-to-point contacts can stop it.
    var scene=new Scene();
    var owner=new GameObject("fold");
    owner.Meshes.Add(Plane(3,3));
    var cloth=owner.Add(new ClothComponent
    {
        SelfCollision=true, Thickness=.06f, Gravity=4, Damping=2,
        PinWeights=[1,1,1,0,0,0,1,1,1],
        BendStiffness=0, ShearStiffness=0, StretchStiffness=0
    });
    cloth.SetGrid(3,3,Sheet(3,3));
    scene.AddObject(owner);
    Simulate(scene,75);
    Require(Math.Abs(cloth.GetWorldPoint(4).Y-.12f)<.001f,"self-collision");
    cloth.SelfCollision=false;
    Simulate(scene,30);
    Require(cloth.GetWorldPoint(4).Y<0,"self-contact control");
    Console.WriteLine("PASS control-point self contacts");
}

void Streaming()
{
    var scene=new Scene();
    var owner=new GameObject("banner");
    owner.Meshes.Add(Plane(51,53));
    var cloth=owner.Add(new ClothComponent { Columns=7, Rows=9 });
    scene.AddObject(owner);
    Wind(scene,2.6f);
    Simulate(scene,8);
    Require(cloth.ParticleCount==63,"automatic rectangular cage");
    var retired=owner.Meshes[0];
    var point=cloth.GetWorldPoint(cloth.ParticleCount-1);
    long before=GC.GetAllocatedBytesForCurrentThread();
    Simulate(scene,100);
    long bytes=(GC.GetAllocatedBytesForCurrentThread()-before)/100;
    Require(bytes<16000,"dense vertex array was reallocated each step");
    Require(Near(retired.Vertices[^1].Position,point),"retired geometry matches original pose");
    Require(!Near(owner.Meshes[0].Vertices[^1].Position,point),"old and current stream are distinct");
    Console.WriteLine($"PASS delayed frame read and 2703-vertex cloth update ({bytes} B/step)");
}

Curtain();
WeldedSheet();
Cable();
Obstacles();
Folds();
Streaming();
