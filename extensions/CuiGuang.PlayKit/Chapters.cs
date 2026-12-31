using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.PlayKit;

public sealed record Chapter(string Name,Labyrinth? Plan,Scene Scene,Scene? Overlay=null)
{
    public Scene Assemble()
    {
        Scene combined=Scene.Clone();
        if(Overlay!=null)
        {
            var extras=Overlay.Clone();
            foreach(var root in extras.Objects.Where(o=>o.Parent?.Source is World.Camera or World.Light))
                if(!extras.Reparent(root,null)) throw new InvalidDataException("无法保留叠加物体的变换");
            combined.Objects.AddRange(extras.Objects.Where(o=>o.Source is not (World.Light or World.Camera)));
        }
        return combined;
    }

    public static Chapter Generate(int seed,int floor,int width=6,int height=5)
    {
        var m=Labyrinth.Create(unchecked(seed+floor*7919),width,height);
        var scene=World.Create(false);
        scene.Objects.RemoveAt(2);
        scene.Name=$"{floor+1:00}  "+new[]{"铜灯渡","碧水庭","落星台","雾隐廊","霁月宫"}[floor%5];
        var cam=scene.Objects[0];
        var follow=cam.Add(new CameraFollowComponent {Offset=new(0,11.4f,6.4f),Smoothing=10});
        cam.Position=m.At(0,.5f)+follow.Offset;
        cam.Rotation=new(-60.7f,0,0);
        scene.Objects[1].Rotation=new(46,-34,0);
        scene.Objects[1].Add(new EnvironmentComponent{Bloom=.65f,Ambient=.91f,Saturation=1.13f,FogDensity=.2f,Exposure=-.28f});
        var cube=World.Primitive("立方体").Meshes.Single();
        var ball=World.Primitive("球体").Meshes.Single();
        static Vector4 Tint(uint v)=>new((v>>16)/255f,((v>>8)&255)/255f,(v&255)/255f,1);
        GameObject Part(string name,Vector3 pos,Vector3 scale,uint rgb,float emit=0,bool solid=false,bool round=false)
        {
            var obj=new GameObject(name){Position=pos,Scale=scale,Tint=Tint(rgb),Source="model"};
            obj.Meshes.Add(round?ball:cube);
            if(emit>0)obj.MaterialSlots[0]=new MaterialSlot{Emission=emit};
            if(solid)obj.Add(new ColliderComponent{Static=true});
            scene.Objects.Add(obj);
            return obj;
        }
        GameObject Child(GameObject parent,string name,Vector3 p,Vector3 s,uint color,float glow=0)
        {
            var obj=Part(name,p,s,color,glow);
            scene.Reparent(obj,parent,false);return obj;
        }
        uint stone=new uint[]{0x244359,0x284D48,0x43345C}[floor%3], gold=0xFFBB52;
        Part("镜湖",new(0,-.67f,0),new(width*4+90,.2f,height*4+90),0x10293D).Metallic=.64f;
        var random=new Random(m.Seed);
        for(int i=0;i<80;i++)
        {
            int side=i%4;
            float offset=1.8f+random.NextSingle()*7;
            float x=side<2?(side==0?1:-1)*(width*2+offset):(random.NextSingle()-.5f)*(width*4+8);
            float z=side>=2?(side==2?1:-1)*(height*2+offset):(random.NextSingle()-.5f)*(height*4+8);
            var p=new Vector3(x,-.38f,z);
            if(i%3==0)
            {
                var lamp=Part("浮灯",p,new(.47f,.58f,.47f),0xFFA341,1.5f);
                lamp.Add(new BobComponent{Height=.14f,Speed=.7f+random.NextSingle()});
                Child(lamp,"灯框",new(0,.51f,0),new(1.16f,.1f,1.16f),0x68291A);
            }
            else
            {
                float size=.5f+random.NextSingle()*1.4f;
                Part("湖石",p,new(size,.74f*size,size),0x163047).Rotation=new(18,i*26,34);
            }
        }
        Part("地基",new(0,-.22f,0),new(width*4,.44f,height*4),0x1C303E,0,true);
        for(int n=0;n<m.Count;n++)
        {
            var center=m.At(n);
            for(int k=0;k<4;k++)
            {
                Vector3 p=center+new Vector3(k%2==0?1:-1,-.022f,k<2?1:-1);
                Part("地砖 "+n,p,new(1.976f,.05f,1.976f),stone+(uint)(random.Next(5)*0x030303));
                var inset=Part("角花",center+(p-center)*1.48f+Vector3.UnitY*.041f,new(.18f,.014f,.18f),0xAB885B);
                inset.Rotation=new(0,45,0);
            }
            for(int i=0;i<4;i++)
            {
                var delta=new[]{-1,1,-width,width}[i];
                bool border=i switch {0=>n%width==0,1=>n%width==width-1,2=>n<width,_=>n>=m.Count-width};
                if(!border && i%2==0)continue;
                bool door=!border && m.Gate.Matches(n,n+delta);
                if(!border && !door && m.Paths.Any(e=>e.Matches(n,n+delta)))continue;
                var pos=center+(i<2?Vector3.UnitX:Vector3.UnitZ)*(i%2==0?-2:2);
                var wall=Part(door?"星门":"回廊",pos+Vector3.UnitY*.72f,i<2?new(.32f,1.44f,4.24f):new(4.24f,1.44f,.32f),door?0xA95424u:0x203646,0,true);
                Child(wall,"琉璃压顶",new(0,.5f,0),new(1.05f,.08f,1.05f),door?gold:0x668992,door?1.2f:0);
                Child(wall,"嵌铜",new(0,.41f,0),new(1.025f,.035f,1.025f),0xC69B5B,.12f);
                if(door)Child(wall,"封印",new(0,.59f,0),new(.58f,.04f,.58f),gold,2);
            }
        }
        for(int x=0;x<=width;x++)
        for(int z=0;z<=height;z++)
        {
            var p=m.At(0)+new Vector3(x*4-2,0,z*4-2);
            Part("柱",p+Vector3.UnitY*.8f,new(.47f,1.6f,.47f),0x273949);
            Part("铜帽",p+Vector3.UnitY*1.62f,new(.54f,.1f,.54f),gold,.2f);
            if((x+z)%2==0)
            {
                var lamp=Part("廊灯",p+Vector3.UnitY*1.98f,new(.36f,.58f,.36f),0xFF8B2A,1.52f);
                Child(lamp,"灯檐",new(0,.54f,0),new(1.58f,.13f,1.58f),0x222F44);
                Child(lamp,"灯尖",new(0,.73f,0),new(.48f,.3f,.48f),gold,.36f);
                if((x+z)%4==0 && x<7 && z<6)lamp.Add(new PointLightComponent{Range=3.5f,Intensity=5,Color=new(1,.39f,.08f)});
            }
        }
        var hero=Part("玩家",m.At(0,.53f),new(.96f),0x22C4AE,.21f,false,true);
        hero.Rotation=new(0,180,0);
        hero.Add(new ColliderComponent{Shape=CollisionShape.Sphere});
        hero.Add(new RigidBodyComponent());
        hero.Add(new CharacterComponent{Speed=5.7f,JumpSpeed=5});
        hero.Add(new PointLightComponent{Color=new(.1f,.85f,1),Range=3,Intensity=3});
        Child(hero,"披风",new(0,.08f,.31f),new(.61f,.51f,.33f),0xDD482E);
        Child(hero,"面具",new(0,.23f,-.35f),new(.61f,.36f,.24f),0x0B213A).Rotation=new(25,0,0);
        foreach(int sign in new[]{-1,1})
        {
            Child(hero,"灵耳",new(sign*.3f,.45f,.05f),new(.17f,.39f,.17f),0x2BC6BB,.24f).Rotation=new(0,0,-sign*23);
            Child(hero,"眼",new(sign*.15f,.3f,-.48f),new(.078f,.13f,.068f),0xFFEB9B,1.85f);
        }
        Child(hero,"冠冕",new(0,.53f,0),new(.22f,.19f,.22f),gold,.55f).Rotation=new(0,45,0);
        hero.Add(new ParticlesComponent{Color="#70FFE3",Rate=9,Size=3,Lifetime=.56f,Speed=1.35f});
        var wisp=Part("引路萤",m.At(0,1.1f)+new Vector3(1,0,0),new(.21f),0x92FFC8,1.15f,false,true);
        wisp.Add(new ParticlesComponent{Color="#A0FFCF",Rate=11,Size=2,Lifetime=.58f,Speed=.55f});
        foreach(int side in new[]{-1,1})
            Child(wisp,"翅",new(side*.73f,.16f,0),new(.69f,.12f,.43f),0x95FCE7,.58f).Rotation=new(0,0,side*27);
        void Circle(int n,float r,uint tint)
        {
            for(int k=0;k<24;k++)
            {
                float a=k*MathF.Tau/24;
                Part("法阵",m.At(n,.08f)+new Vector3(r*MathF.Sin(a),0,r*MathF.Cos(a)),new(r*.21f,.03f,k%6==0?.23f:.055f),tint,.7f).Rotation=new(0,a/GameObject.Rad,0);
            }
        }
        Circle(0,1.25f,0x60E2DA);Circle(m.Camp,1.32f,0x5AEDBB);Circle(m.Key,1.12f,gold);
        var key=Part("星钥",m.At(m.Key,.92f),new(.64f),gold,1.3f);
        key.Rotation=new(45,0,45);
        key.Add(new RotateComponent{DegreesPerSecond=68});key.Add(new BobComponent{Height=.14f});
        key.Add(new ColliderComponent{Trigger=true,Shape=CollisionShape.Sphere,Size=new(1.7f)});
        key.Add(new PickupComponent());
        key.Add(new VisualLogicComponent{Event=EventKind.Trigger,Action=GameAction.ToggleObject,Target="星门"});
        key.Add(new PointLightComponent{Range=4,Intensity=6});
        var chest=Part("宝箱",m.At(m.Chest,.4f),new(1,.72f,.8f),0x993F21);
        Child(chest,"锁扣",new(0,0,0),new(.21f,1.08f,1.08f),gold,.6f);
        Part("陷阱",m.At(m.Trap,.045f),new(2.15f,.07f,2.15f),0xE34C34,.5f);
        Part("营地",m.At(m.Camp,.09f),new(1.8f,.14f,1.8f),0x39EBCD,.8f);
        Part("入口",m.At(0,.065f),new(1.52f,.09f,1.52f),0x72CAD8,.45f);
        Part("传送阵",m.At(m.End,.11f),new(2.55f,.18f,2.55f),0x876AFF,1.1f);
        var boss=Part("镇守者",m.At(m.End,.95f),new(1.3f,1.8f,1.3f),0xA42B36);
        Child(boss,"面甲",new(0,.26f,0),new(1.06f,.12f,1.06f),gold,1.7f);
        Part("巡守",m.At(m.Guard,.72f),new(1.02f),0xFF5438,.28f,false,true);
        var decor=World.Create(false);decor.Objects.RemoveAt(2);decor.Name="星环";
        for(int i=0;i<16;i++)
        {
            var angle=i*MathF.Tau/16;
            var orb=new GameObject("星环 "+i){Position=m.At(m.End,.5f)+new Vector3(MathF.Cos(angle)*1.52f,0,MathF.Sin(angle)*1.52f),Scale=new(.15f,.8f,.15f),Tint=Tint(0xA07BFF),Source="model"};
            orb.Meshes.Add(cube);orb.MaterialSlots[0]=new(){Emission=1.6f};
            orb.Add(new BobComponent{Height=.25f,Speed=1+i*.2f});decor.Objects.Add(orb);
        }
        return new(scene.Name,m,scene,decor);
    }
}

public sealed class Campaign
{
    public List<Chapter> Levels {get;}=[];
    public Effects.FxGraph? Trail {get;set;}
    public static Campaign Generate(int seed,int count=3,int width=6,int height=5)
    {
        var result=new Campaign();
        for(int i=0;i<count;i++) result.Levels.Add(Chapter.Generate(seed,i,width,height));
        return result;
    }
    sealed record Header(int Version,Info[] Levels);
    sealed record Info(string Name,Labyrinth? Plan,bool Layer);
    public void Pack(string path)
    {
        if(Levels.Count is <1 or >32) throw new InvalidDataException("关卡数应在 1 至 32 之间");
        var temp=path+"."+Guid.NewGuid()+".tmp";
        try
        {
            using(var zip=ZipFile.Open(temp,ZipArchiveMode.Create))
            {
                void Write(string key,Scene s)
                {
                    using var file=zip.CreateEntry(key,CompressionLevel.NoCompression).Open();
                    SceneFile.Write(s,file);
                }
                for(int i=0;i<Levels.Count;i++)
                {
                    var chapter=Levels[i];chapter.Plan?.Validate();
                    Write($"{i}.cgs",chapter.Scene);
                    if(chapter.Overlay!=null) Write($"{i}.layer.cgs",chapter.Overlay);
                }
                if(Trail!=null)
                {
                    Trail.Validate();
                    using var effect=zip.CreateEntry("trail.json").Open();
                    JsonSerializer.Serialize(effect,Trail);
                }
                using var manifest=zip.CreateEntry("campaign.json").Open();
                JsonSerializer.Serialize(manifest,new Header(1,Levels.Select(l=>new Info(l.Name,l.Plan,l.Overlay!=null)).ToArray()));
            }
            File.Move(temp,path,true);
        }
        finally{if(File.Exists(temp)) File.Delete(temp);}
    }
    public static Campaign Read(string path,IProgress<double>? progress=null)
    {
        using var zip=ZipFile.OpenRead(path);
        ZipArchiveEntry FileEntry(string name,long max)
        {
            var e=zip.GetEntry(name);
            if(e==null || e.Length>max) throw new InvalidDataException($"缺少或过大的条目 {name}");
            return e;
        }
        Scene Load(string name)
        {
            using var s=FileEntry(name,256L<<20).Open();
            return SceneFile.Read(s);
        }
        Header? header;
        using(var s=FileEntry("campaign.json",4L<<20).Open())header=JsonSerializer.Deserialize<Header>(s);
        if(header is not {Version:1,Levels.Length:>=1 and <=32}) throw new InvalidDataException("不支持此关卡包版本");
        var result=new Campaign();
        if(zip.GetEntry("trail.json")!=null)
        {
            using var effect=FileEntry("trail.json",8L<<20).Open();
            result.Trail=JsonSerializer.Deserialize<Effects.FxGraph>(effect);
            result.Trail?.Validate();
        }
        for(int i=0;i<header.Levels.Length;i++)
        {
            var meta=header.Levels[i];meta.Plan?.Validate();
            result.Levels.Add(new(meta.Name,meta.Plan,Load($"{i}.cgs"),meta.Layer?Load($"{i}.layer.cgs"):null));
            progress?.Report((i+1d)/header.Levels.Length);
        }
        return result;
    }
    public static Campaign ReopenProject(string projectPath,IProgress<double>? progress=null)
    {
        var folder=Path.GetDirectoryName(Path.GetFullPath(projectPath))!;
        var result=Read(Path.Combine(folder,"Adventure.cgplay"));
        for(int i=0;i<result.Levels.Count;i++)
        {
            var scene=SceneFile.Load(Path.Combine(folder,"Assets","Scenes",$"Chapter-{i+1:00}.cgs"));
            var chapter=result.Levels[i] with{Scene=scene,Overlay=null};
            if(chapter.Plan!=null)
            {
                using var probe=new Expedition(chapter,scene,new());
            }
            result.Levels[i]=chapter;
            progress?.Report((i+1d)/result.Levels.Count);
        }
        return result;
    }
    public string Export(string folder)
    {
        var db=ProjectDatabase.Create(folder);
        for(int i=0;i<Levels.Count;i++)
            SceneFile.Save(Levels[i].Assemble(),Path.Combine(db.AssetRoot,"Scenes",$"Chapter-{i+1:00}.cgs"));
        db.Refresh();
        Pack(Path.Combine(folder,"Adventure.cgplay"));
        return db.ProjectFile;
    }
    public string ExportPlayer(string parent)
    {
        var source=AppContext.BaseDirectory;
        string exe=Path.Combine(source,"CuiGuang.PlayKit.exe");
        if(!File.Exists(exe)||File.Exists(Path.Combine(source,"CuiGuang.PlayKit.dll")))
            throw new InvalidOperationException("请使用独立发布版导出游戏。源码目录运行 Publish-PlayKit.ps1 可生成独立版。");
        var dest=Path.Combine(parent,"Adventure-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..5]);
        if(Directory.Exists(dest))throw new IOException("目标已存在");
        Directory.CreateDirectory(dest);
        Pack(Path.Combine(dest,"Game.cgplay"));
        foreach(var rel in new[]{"Licenses","Physics","Effects","Animation"})
        {
            string path=Path.Combine(source,rel);
            if(!Directory.Exists(path))continue;
            string folder=Directory.CreateDirectory(Path.Combine(dest,rel)).FullName;
            foreach(string file in Directory.GetFiles(path))
                if(Path.GetExtension(file).ToLowerInvariant() is ".txt" or ".md")
                    File.Copy(file,Path.Combine(folder,Path.GetFileName(file)));
        }
        string player=Path.Combine(dest,"Game.exe");
        File.Copy(exe,player);
        string native=Path.Combine(source,NativeEngine.Library+".dll");
        if(File.Exists(native)) File.Copy(native,Path.Combine(dest,Path.GetFileName(native)));
        return player;
    }
}
