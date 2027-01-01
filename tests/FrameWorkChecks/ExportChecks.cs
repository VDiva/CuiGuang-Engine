using CuiGuang.Core;
using CuiGuang.Runtime;

static class ExportChecks
{
    static void Verify(bool condition,string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void Run(string temp)
    {
        var db = ProjectDatabase.Create(Path.Combine(temp,"ExportSource"));
        string Asset(string name)
        {
            string path = Path.GetFullPath(name,db.AssetRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return path;
        }
        string Wave(string relative,int rate)
        {
            var path = Asset(relative);
            using var writer = new BinaryWriter(File.Create(path));
            writer.Write("RIFF"u8); writer.Write(40); writer.Write("WAVEfmt "u8);
            writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(rate);
            writer.Write(rate*2); writer.Write((short)2); writer.Write((short)16);
            writer.Write("data"u8); writer.Write(4); writer.Write(0);
            return path;
        }
        var left = Wave("Sounds/A/hit.wav",22050);
        Wave("Sounds/B/hit.wav",44100);
        Wave("Sounds/Foes/enemy.wav",32000);
        Wave("StreamingAssets/menu.wav",22050);
        var unusedSound = File.ReadAllBytes(Wave("Sounds/not-referenced.wav",44100));
        File.WriteAllBytes(Asset("Video/cut.mp4"),[2,7]);
        File.WriteAllText(Asset("Settings.json"),"""{"difficulty":3}""");
        File.WriteAllText(Asset("StreamingAssets/private.json"),"""{"music":true}""");
        File.WriteAllText(Asset("Balance/Levels/forest.json"),"""{"level":7}""");
        File.WriteAllText(Asset("Editor/Resources/password.txt"),"editor only");
        File.WriteAllText(Asset("Balance/Editor/keys.json"),"editor only");
        File.WriteAllText(Asset("Balance/.local/notes.txt"),"private");
        File.WriteAllText(Asset("Xlsx/Source.xlsx"),"authoring file");
        File.WriteAllText(Asset("Content/Resources/Items/readme.txt"),"物品");
        File.WriteAllText(Asset("Content/Resources/Items/code.cs"),"not exported");
        File.WriteAllText(Asset("Content/Resources/Items/plugin.dll"),"not exported");
        File.WriteAllText(Asset("Content/Resources/Twin.txt"),"first");
        File.WriteAllText(Asset("Characters/Resources/Twin.txt"),"second");
        File.WriteAllText(Asset("Base/title.txt"),"legacy");
        File.WriteAllText(Asset("UI/English/title.txt"),"ordinary");
        new TableAsset().Save(Asset("Data/linked.cgtable"));
        File.WriteAllText(Asset("Models/hero.gltf"),
            """{"asset":{"version":"2.0"},"buffers":[{"uri":"../Buffers/one%20buffer.bin","byteLength":4}]}""");
        File.WriteAllBytes(Asset("Buffers/one buffer.bin"),[1,2,3,4]);
        var crate = "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n"u8.ToArray();
        File.WriteAllBytes(Asset("Scenery/Props/Crate.obj"),crate);
        var baseMat = Asset("Materials/base.cgmat");
        MaterialAsset.Create().Save(baseMat);
        db.Refresh();
        string Id(string name) => db.At(Asset(name))!.Id;
        new MaterialInstanceAsset { ParentId=Id("Materials/base.cgmat") }.Save(Asset("Materials/hero.cgmi"));
        var tree = World.Create(false);
        var enemy = new GameObject("Enemy");
        tree.Objects.Add(enemy);
        enemy.Add(new AudioSourceComponent { File="Assets/Sounds/Foes/enemy.wav" });
        PrefabAsset.Save(tree,enemy,Asset("NPC/Enemy.prefab"));
        enemy.Add(new VideoPlayerComponent { File="Video/cut.mp4" });
        PrefabAsset.Save(tree,enemy,Asset("Content/Resources/Foes/Mini.prefab"));
        PrefabAsset.Save(tree,enemy,Asset("Characters/Units/Scout.prefab"));
        db.Refresh();
        var crateId = Id("Scenery/Props/Crate.obj");
        var scoutId = Id("Characters/Units/Scout.prefab");
        string[] excluded = ["Content/Resources/Items/code.cs","Content/Resources/Items/plugin.dll",
            "Editor/Resources/password.txt","Balance/Editor/keys.json","Balance/.local/notes.txt","Xlsx/Source.xlsx"];
        void CheckRuntimeFiles(string root)
        {
            var addresses = RuntimeAssets.InspectAssets(root);
            Verify(addresses.Count(a=>a.Path=="Assets/Scenery/Props/Crate.obj" && a.Id==crateId)==1,
                "missing or duplicated ordinary asset address");
            foreach (var path in excluded)
                Verify(!addresses.Any(a=>a.Path=="Assets/"+path) &&
                    Resources.Load<string>(path)==null && Resources.Load<byte[]>(path)==null,
                    "non-runtime address exposed: "+path);
            foreach (var bad in new[] {"../Settings", @"Assets\Balance\..\Settings.json",
                         "/Settings.json", @"\\server\Settings.json", "https://example.invalid/Settings.json"})
                Verify(Resources.Load<string>(bad)==null,"unsafe address: "+bad);
            Verify(Resources.Load<string>("Settings")=="""{"difficulty":3}""" &&
                Resources.Load<string>(@"Assets\Settings.json")=="""{"difficulty":3}""" &&
                Resources.Load<string>(@"StreamingAssets\private")=="""{"music":true}""" &&
                Resources.Load<string>("Assets/StreamingAssets/private")=="""{"music":true}""" &&
                Resources.Load<string>("Assets/Balance/Levels/forest")=="""{"level":7}""" &&
                Resources.Load<string>(@"Balance\Levels\forest.json")=="""{"level":7}""",
                "root, nested and StreamingAssets JSON");
            Verify(Resources.Load<byte[]>("not-referenced")!.SequenceEqual(unusedSound) &&
                Resources.Load<byte[]>("Sounds/not-referenced.wav")?.SequenceEqual(unusedSound)==true,
                "unreferenced audio was unavailable");
            var model = Resources.Load<byte[]>(@"Assets\Scenery\Props\Crate");
            Verify(model!.SequenceEqual(crate) && ReferenceEquals(model,Resources.Load<byte[]>(crateId)),
                "model path and GUID must share one cache slot");
            Verify(Resources.Load<byte[]>(crateId)?.SequenceEqual(crate)==true &&
                Resources.Load<byte[]>("Crate")?.SequenceEqual(crate)==true,"model GUID and short name");
            Verify(Resources.Load<string>("Twin")==null && Resources.Load<string>("title")==null &&
                Resources.Load<string>("Base/title.txt")=="legacy" && Resources.Load<string>("UI/English/title")=="ordinary" &&
                Resources.Load<string>("Assets/Content/Resources/Twin.txt")=="first" &&
                Resources.Load<string>("Characters/Resources/Twin")=="second",
                "ambiguous names must require a qualified address");
            var texts = Resources.LoadAll<string>("");
            Verify(texts.Count(t=>t=="物品")==1 && texts.Count(t=>t is "first" or "second")==2 &&
                Resources.LoadAll<string>("Twin").Length==2 &&
                Resources.LoadAll<string>(@"Assets\Content\Resources\Items").Length==1 &&
                Resources.LoadAll<string>("Items").Length==1,
                "LoadAll should enumerate each physical file once regardless of aliases");
            var scout = Resources.Load<PrefabAsset>("Characters/Units/Scout");
            Verify(scout!.Root.Name=="Enemy" && ReferenceEquals(scout,Resources.Load<PrefabAsset>(scoutId)) &&
                Resources.Load<PrefabAsset>(@"Assets\Characters\Units\Scout.prefab")?.Root.Name=="Enemy" &&
                Resources.Load<PrefabAsset>(scoutId )?.Root.Name=="Enemy" &&
                Resources.Load<PrefabAsset>("Scout")?.Root.Name=="Enemy",
                "ordinary prefab lookup");
        }
        using (var preview = new PlaySession(World.Create(false)))
        {
            preview.Start(projectRoot:db.Root);
            CheckRuntimeFiles(db.Root);
        }
        var scene = World.Create(false);
        var a = new GameObject("Left") { AssetId=Id("Models/hero.gltf"),MaterialId=Id("Materials/hero.cgmi") };
        a.AssetLinks[".cgtable"] = Id("Data/linked.cgtable");
        var b = new GameObject("Right");
        a.Add(new AudioSourceComponent { File=@"Assets\Sounds\A\hit.wav" });
        b.Add(new AudioSourceComponent { File="./Sounds/B/hit.wav" });
        scene.Objects.AddRange([a,b]);
        Verify(RuntimeAssets.AudioPath(db.Root,"hit.wav") == null,"ambiguous basename selected");
        Verify(RuntimeAssets.AudioPath(db.Root,"enemy.wav") == Asset("Sounds/Foes/enemy.wav"),"legacy basename");
        foreach (var bad in new[] {left,"../left.wav","Assets/Sounds/A/../B/hit.wav",
            @"\\server\asset.wav","https://example.invalid/hit.wav","Assets/left.wav:stream.wav","Assets/hidden.cs"})
            Verify(RuntimeAssets.AudioPath(db.Root,bad)==null,"unsafe path accepted");
        var snapshot = scene.Clone();
        a.AssetLinks.Clear();
        a.Get<AudioSourceComponent>()!.File = "hit.wav";
        var badTarget = Path.Combine(temp,"Broken");
        try { RuntimeAssets.Export(scene,db.Root,badTarget); throw new Exception("ambiguous sound accepted"); }
        catch (FileNotFoundException) { Verify(!Directory.Exists(badTarget),"partial output before validation"); }
        var brokenAudit = ProjectAudit.Scan(scene,null,db.Root,db.Items.ToArray());
        Verify(brokenAudit.Any(r=>r.Kind=="音频" && r.Level==Finding.Error),"ambiguous sound missing in audit");
        Verify(brokenAudit.Any(r=>r.Kind=="Resources" && r.Level==Finding.Warning),"duplicate Resources keys not reported");
        var gltf = Asset("Models/hero.gltf");
        var initialGltf = File.ReadAllText(gltf);
        File.WriteAllText(gltf,initialGltf.Replace("one%20buffer.bin","missing.bin"));
        try { RuntimeAssets.Export(snapshot,db.Root,badTarget); throw new Exception("missing mesh buffer exported"); }
        catch (FileNotFoundException) { Verify(!Directory.Exists(badTarget),"missing dependency left output"); }
        Verify(ProjectAudit.Scan(snapshot,null,db.Root,db.Items.ToArray()).Any(r=>r.Kind=="glTF" && r.Level==Finding.Error),
            "missing glTF dependency not reported");
        File.WriteAllText(gltf,initialGltf);
        var dest = Path.Combine(temp,"Exported");
        string Exported(string file) => Path.GetFullPath(Path.Combine("Assets",file),dest);
        RuntimeAssets.Export(snapshot,db.Root,dest);
        foreach (var relative in new[] { "Sounds/A/hit.wav","Sounds/B/hit.wav","StreamingAssets/menu.wav",
            "Sounds/Foes/enemy.wav","Video/cut.mp4","Data/linked.cgtable","Materials/base.cgmat",
            "Materials/hero.cgmi","Models/hero.gltf","Buffers/one buffer.bin","Content/Resources/Foes/Mini.prefab",
            "Settings.json","StreamingAssets/private.json","Balance/Levels/forest.json","Sounds/not-referenced.wav",
            "Scenery/Props/Crate.obj","Characters/Units/Scout.prefab" })
        {
            string target = Exported(relative);
            Verify(File.ReadAllBytes(target).SequenceEqual(File.ReadAllBytes(Asset(relative))),"wrong bytes for "+relative);
            Verify(File.ReadAllText(target+".meta").Contains(Id(relative)),"wrong GUID for "+relative);
        }
        foreach (var file in excluded)
            Verify(!File.Exists(Exported(file)) && !File.Exists(Exported(file)+".meta"),"non-runtime file copied: "+file);
        Verify(RuntimeAssets.AudioPath(dest,snapshot.Objects.Single(o=>o.Name=="Left").Get<AudioSourceComponent>()!.File)==
            Exported("Sounds/A/hit.wav"),"cloned path not portable");
        var packed = Path.Combine(temp,"Packed");
        var second = Path.Combine(temp,"Second");
        var streamBytes = new byte[620000];
        new Random(7).NextBytes(streamBytes);
        File.WriteAllBytes(Asset("zzz.bytes"),streamBytes);
        GameFiles.Build(snapshot,db.Root,packed,null);
        GameFiles.Build(snapshot,db.Root,second,null);
        var archive = Directory.GetFiles(packed,"*",SearchOption.AllDirectories).Single();
        var bytes = File.ReadAllBytes(archive);
        Verify(!bytes.SequenceEqual(File.ReadAllBytes(Path.Combine(second,"Game_Data","resources.cgdata"))) &&
            bytes.AsSpan().IndexOf("Scenery/Props/Crate.obj"u8)<0 && bytes.AsSpan().IndexOf(crate)<0 &&
            bytes.AsSpan().IndexOf("difficulty"u8)<0 && bytes.AsSpan().IndexOf("物品"u8)<0,"archive exposed cleartext or reused ciphertext");
        Directory.Move(db.AssetRoot,Path.Combine(temp,"DisconnectedAssets"));
        using (GameFiles.Mount(packed))
        using (var encrypted = new PlaySession(SceneFile.Load(Path.Combine(packed,"Game.cgs"))))
        {
            encrypted.Start(projectRoot:packed);
            CheckRuntimeFiles(packed);
            Verify(RuntimeAssets.AudioPath(packed,"hit.wav")==null &&
                RuntimeAssets.AudioPath(packed,"enemy.wav")==Path.Combine(packed,"Assets","Sounds","Foes","enemy.wav"),
                "packed media lookup");
            using var aStream = Resources.OpenStream("zzz.bytes");
            using var bStream = Resources.OpenStream("zzz.bytes");
            var chunk = new byte[1000];
            aStream.Seek(262100,SeekOrigin.Begin);
            aStream.ReadExactly(chunk);
            Verify(chunk.SequenceEqual(streamBytes[262100..263100]) && bStream.ReadByte()==streamBytes[0],
                "cross-block read and independent cursors");
            aStream.Seek(-1000,SeekOrigin.End);
            aStream.ReadExactly(chunk);
            Verify(chunk.SequenceEqual(streamBytes[^1000..]) && aStream.ReadByte()==-1,"end-relative seek");
        }
        Verify(!GameFiles.Exists(Path.Combine(packed,"Game.cgs")) && !Directory.Exists(Path.Combine(packed,"Assets")),
            "mount or cleartext survived session");
        bytes[^1]^=1;
        File.WriteAllBytes(archive,bytes);
        using (GameFiles.Mount(packed))
        {
            try { GameFiles.ReadAllBytes(Path.Combine(packed,"Assets","zzz.bytes")); throw new Exception("tampered block accepted"); }
            catch (InvalidDataException) { }
        }
        Console.WriteLine("PASS  encrypted asset contents, media, stream seeks, independent cursors, integrity and unmount");
        using var player = new PlaySession(snapshot);
        player.Start(projectRoot:dest);
        CheckRuntimeFiles(dest);
        Verify(Resources.Load<string>("Items/readme")=="物品" &&
            Resources.LoadAll<string>("Items").Length==1 &&
            Resources.Load<string>("Twin")==null &&
            Resources.Load<string>("../Settings")==null, "resource aliases and isolation");
        var template = Resources.Load<PrefabAsset>("Foes/Mini")!;
        var instance = template.Instantiate(snapshot);
        Verify(RuntimeAssets.VideoPath(dest,instance.Get<VideoPlayerComponent>()!.File) == Exported("Video/cut.mp4"),
            "spawned prefab video");
        var npc = Resources.Load<PrefabAsset>("Enemy");
        Verify(RuntimeAssets.AudioPath(dest,npc!.Root.Get<AudioSourceComponent>()!.File)==Exported("Sounds/Foes/enemy.wav"),
            "late-loaded prefab sound");
        player.Dispose();
        Verify(Resources.Load<string>("Items/readme")==null,"resource cache retained after session");
        Console.WriteLine("PASS  global Assets lookup / standalone export / media collisions / nested dependencies / Resources / source isolation");
    }
}
