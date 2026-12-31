using System.Numerics;

namespace CuiGuang.Core;

public static class GameDemo
{
    public static Scene Create()
    {
        var world = Garden.Create();
        world.Name = "拾光试炼";
        foreach (var item in world.Objects.Where(x => x.Parent == null && x.Source is not (World.Camera or World.Light)))
            item.Position += new Vector3(0,-.24f,-12.5f);
        var camera = world.Objects[0];
        camera.Position = new(0,10.5f,11.4f);
        camera.Rotation = new(-42,0,0);
        var light = world.Objects[1];
        light.Rotation = new(39,-32,0);
        light.Add(new EnvironmentComponent { Bloom=1.15f, FogDensity=.42f, Saturation=1.12f, Ambient=1.08f, Exposure=-.15f });
        var box = World.Primitive("立方体").Meshes[0];
        var sphere = World.Primitive("球体").Meshes[0];
        var platform = Group("水上试炼台");
        var objects = Group("星芒");
        var ui = Group("界面与输入");
        GameObject Group(string name) { var g = new GameObject(name); world.Objects.Add(g); return g; }
        static Vector4 Color(uint rgb) => new((rgb>>16)/255f, ((rgb>>8)&255)/255f, (rgb&255)/255f, 1);
        GameObject Piece(string name, GameObject? parent, Vector3 p, Vector3 size, uint color, Mesh? mesh=null, float glow=0)
        {
            var obj = new GameObject(name) { Parent=parent, Position=p, Scale=size, Tint=Color(color), Source="model" };
            obj.Meshes.Add(mesh ?? box);
            if (glow>0) obj.MaterialSlots[0] = new MaterialSlot { Emission=glow };
            world.Objects.Add(obj);
            return obj;
        }
        void Block(string name, Vector3 center, Vector3 size)
        {
            var tile=Piece(name, platform, center, size, 0x3A5764);
            tile.Add(new ColliderComponent { Static=true });
            Piece("铜饰", platform, center+Vector3.UnitY*(size.Y*.5f), new(size.X+.025f,.05f,size.Z+.025f), 0xDFAB59);
            Piece("青石", platform, center+Vector3.UnitY*(size.Y*.5f+.045f), new(size.X-.05f,.065f,size.Z-.05f), 0x617B86);
        }
        Piece("基座", platform, new(0,-.39f,0),new(14,.72f,10),0x294451)
            .Add(new ColliderComponent { Static=true, Center=new(0,.042f,0) });
        for (int z=-5; z<5; z++)
            for (int x=-7; x<7; x++)
                Piece("石板",platform,new(x+.5f,-.04f,z+.5f),new(.979f,.08f,.979f), ((x+z)&1)==0 ? 0x567786u : 0x5F7F8Du);
        foreach (int side in new[]{-1,1})
        {
            Block("护栏",new(0,.16f,side*5),new(14.4f,.32f,.22f));
            Block("护栏",new(side*7,.16f,0),new(.22f,.32f,10));
            Block("矮墙",new(side*2.6f,.33f,side*1.1f),new(.82f,.66f,3.5f));
            Block("矮墙",new(side*4.9f,.33f,-side*1.25f),new(2.2f,.66f,.8f));
            foreach (float z in new[]{-4.95f,0,4.95f})
            {
                float x=side*6.93f;
                Piece("灯座",platform,new(x,.47f,z),new(.52f,.86f,.52f),0x873D33);
                Piece("灯火",platform,new(x,1.02f,z),new(.42f,.48f,.42f),0xFFA64D,null,2.3f);
                Piece("灯檐",platform,new(x,1.33f,z),new(.73f,.14f,.73f),0x29434D);
                Piece("灯尖",platform,new(x,1.5f,z),new(.19f),0xF2BC68,sphere,.6f);
            }
        }
        // Tall invisible boundaries prevent jumping over the parapet.
        var bounds = Group("场地边界");
        foreach (int s in new[]{-1,1})
        {
            var edge = new GameObject("边界") { Parent=bounds,Position=new(7.12f*s,1.6f,0) };
            edge.Add(new ColliderComponent { Static=true,Size=new(.3f,4,11) }); world.Objects.Add(edge);
            edge = new GameObject("边界") { Parent=bounds,Position=new(0,1.6f,5.12f*s) };
            edge.Add(new ColliderComponent { Static=true,Size=new(15,4,.3f) }); world.Objects.Add(edge);
        }
        // A faceted octahedron and a narrow hollow ring share their buffers across pickups.
        Mesh Crystal()
        {
            var vertices = new List<Vertex>(); var indices = new List<int>();
            for (int i=0; i<6; i++)
            {
                float a=i*MathF.Tau/6, b=(i+1)*MathF.Tau/6;
                var p = new Vector3(.345f*MathF.Sin(a),0,.345f*MathF.Cos(a));
                var q = new Vector3(.345f*MathF.Sin(b),0,.345f*MathF.Cos(b));
                foreach (int side in new[]{-1,1})
                {
                    var pole = new Vector3(0,side*.53f,0);
                    var normal = Vector3.Normalize(Vector3.Cross(q-p,pole-p))*side;
                    var tint = side>0 ? new Vector4(1,.91f,.51f,1) : new Vector4(1,.56f,.15f,1);
                    foreach (var point in new[]{p,q,pole})
                    {
                        indices.Add(vertices.Count);
                        vertices.Add(new Vertex(point,normal,tint,default));
                    }
                }
            }
            return new Mesh(vertices.ToArray(),indices.ToArray(),new Material("琥珀晶体",.18f,.32f,.7f));
        }
        Mesh Halo()
        {
            var vertices = new List<Vertex>(); var indices = new List<int>();
            for(int i=0;i<=40;i++)
            {
                float a=i*MathF.Tau/40;
                foreach(float radius in new[]{.44f,.49f})
                    vertices.Add(new(new Vector3(MathF.Sin(a),0,MathF.Cos(a))*radius,Vector3.UnitY,Vector4.One,default));
                if(i!=0) { int n=i*2; indices.AddRange([n-2,n-1,n,n,n-1,n+1]); }
            }
            return new Mesh(vertices.ToArray(),indices.ToArray(),new Material("星环",.28f,.4f,.42f));
        }
        var crystal = Crystal(); var halo = Halo();
        var player = Piece("玩家",null,new(0,.46f,3.5f),new(.85f),0x57E7FF,sphere,.38f);
        player.Rotation = new(0,180,0);
        player.Add(new ColliderComponent { Shape=CollisionShape.Sphere });
        player.Add(new RigidBodyComponent());
        player.Add(new CharacterComponent { Speed=4.5f, JumpSpeed=6.3f });
        player.Add(new ParticlesComponent { Rate=16, Lifetime=.5f, Size=4, Speed=1.8f, Color="#90F5FF" });
        player.Add(new PointLightComponent { Color=new(.1f,.77f,1), Intensity=1.9f, Range=1.75f });
        foreach (int side in new[]{-1,1})
        {
            var ear = Piece("耳朵",player,new(.28f*side,.39f,0),new(.21f,.32f,.22f),0x4FD7EA);
            ear.Rotation=new(0,0,-side*20);
            Piece("眼睛",player,new(.19f*side,.205f,-.414f),new(.11f,.165f,.105f),0x143348,sphere);
        }
        Piece("围巾",player,new(0,-.18f,0),new(1,.15f,1),0xFF6C3A,sphere,.21f);
        int index = 0;
        foreach (var (x,z) in new (float,float)[]{(0,0),(-5.5f,3.4f),(5.5f,3.4f),(-5.5f,-3.4f),(5.5f,-3.4f),(0,-3.7f)})
        {
            var item = new GameObject("星芒 " + ++index) { Position=new(x,.74f,z), Parent=objects };
            world.Objects.Add(item);
            item.Add(new PickupComponent());
            item.Add(new ColliderComponent { Size=new(.9f,1.35f,.9f),Trigger=true });
            item.Add(new RotateComponent { DegreesPerSecond=73 });
            item.Add(new BobComponent { Height=.12f,Speed=2.5f });
            item.Add(new PointLightComponent { Range=2.2f, Color=new(1,.48f,.09f), Intensity=1.5f });
            item.Add(new ParticlesComponent { Color="#FFF1AC", Rate=7, Speed=1.8f, Lifetime=.8f, Size=3 });
            Piece("星核",item,default,Vector3.One,0xFFFFFF,crystal);
            Piece("光环",item,new(0,-.21f,0),Vector3.One,0xFFAC32,halo).Rotation=new(12,0,14);
        }
        ui.Add(new HudComponent { Text="拾光试炼    /    {score}  ·  {goal}", FontSize=21, Color="#FFD88B" });
        ui.Add(new HudComponent { X=3, Y=90,Text="WASD  移动      空格  跳跃      R  重开",Color="#CAEBF8", FontSize=16 });
        ui.Add(new HudComponent { X=83,Y=4,Kind=HudKind.Button, Text="暂停 / 继续", Click=GameAction.Pause, FontSize=16 });
        ui.Add(new HudComponent { X=34,Y=40,Text="星芒集齐！  {time} 秒",FontSize=30, OnlyOnWin=true, Color="#FFD384" });
        ui.Add(new HudComponent { X=43,Y=54,Kind=HudKind.Button, Text="再玩一次   R", Click=GameAction.Restart,OnlyOnWin=true });
        ui.Add(new VisualLogicComponent { Event=EventKind.KeyPress,Key="P",Action=GameAction.Pause });
        ui.Add(new VisualLogicComponent { Event=EventKind.KeyPress,Key="R",Action=GameAction.Restart });
        return world;
    }
}
