using CuiGuang.Core;
using CuiGuang.Runtime;
using FrameWork;
using Resources = UnityEngine.Resources;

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
        var right = Wave("Sounds/B/hit.wav",44100);
        Wave("Sounds/Foes/enemy.wav",32000);
        Wave("StreamingAssets/menu.wav",22050);
        Wave("Sounds/not-referenced.wav",44100);
        File.WriteAllBytes(Asset("Video/cut.mp4"),[2,7]);
        File.WriteAllText(Asset("Settings.json"),"private");
        File.WriteAllText(Asset("StreamingAssets/private.json"),"unrelated");
        File.WriteAllText(Asset("Editor/Resources/password.txt"),"unrelated");
        File.WriteAllText(Asset("Content/Resources/Items/readme.txt"),"物品");
        File.WriteAllText(Asset("Content/Resources/Items/code.cs"),"not exported");
        File.WriteAllText(Asset("Content/Resources/Items/plugin.dll"),"not exported");
        File.WriteAllText(Asset("Content/Resources/Twin.txt"),"first");
        File.WriteAllText(Asset("Characters/Resources/Twin.txt"),"second");
        new TableAsset().Save(Asset("Data/linked.cgtable"));
        File.WriteAllText(Asset("Models/hero.gltf"),
            """{"asset":{"version":"2.0"},"buffers":[{"uri":"../Buffers/one%20buffer.bin","byteLength":4}]}""");
        File.WriteAllBytes(Asset("Buffers/one buffer.bin"),[1,2,3,4]);
        var baseMat = Asset("Materials/base.cgmat");
        MaterialAsset.Create().Save(baseMat);
        db.Refresh();
        string Id(string name) => db.At(Asset(name))!.Id;
        new MaterialInstanceAsset { ParentId=Id("Materials/base.cgmat") }.Save(Asset("Materials/hero.cgmi"));
        var tree = World.Create(false);
        var enemy = new GameObject("Enemy");
        tree.Objects.Add(enemy);
        enemy.Add(new AudioSourceComponent { File="Assets/Sounds/Foes/enemy.wav" });
        PrefabAsset.Save(tree,enemy,Asset("FrameWork/Asset/NPC/Enemy.prefab"));
        enemy.Add(new VideoPlayerComponent { File="Video/cut.mp4" });
        PrefabAsset.Save(tree,enemy,Asset("Content/Resources/Foes/Mini.prefab"));
        db.Refresh();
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
            "Materials/hero.cgmi","Models/hero.gltf","Buffers/one buffer.bin","Content/Resources/Foes/Mini.prefab" })
        {
            string target = Exported(relative);
            Verify(File.ReadAllBytes(target).SequenceEqual(File.ReadAllBytes(Asset(relative))),"wrong bytes for "+relative);
            Verify(File.ReadAllText(target+".meta").Contains(Id(relative)),"wrong GUID for "+relative);
        }
        foreach (var excluded in new[] { "Settings.json","StreamingAssets/private.json","Content/Resources/Items/code.cs",
                 "Content/Resources/Items/plugin.dll","Editor/Resources/password.txt","Sounds/not-referenced.wav" })
            Verify(!File.Exists(Exported(excluded)),"unrelated file copied");
        Verify(RuntimeAssets.AudioPath(dest,snapshot.Objects.Single(o=>o.Name=="Left").Get<AudioSourceComponent>()!.File)==
            Exported("Sounds/A/hit.wav"),"cloned path not portable");
        File.Delete(left); File.Delete(right);
        File.Delete(Asset("Sounds/Foes/enemy.wav"));
        File.Delete(Asset("Video/cut.mp4"));
        File.Delete(Asset("Content/Resources/Items/readme.txt"));
        using var player = new PlaySession(snapshot);
        player.Start(projectRoot:dest);
        Verify(Resources.Load<UnityEngine.TextAsset>("Items/readme")?.text=="物品" &&
            Resources.LoadAll<UnityEngine.TextAsset>("Items").Length==1 &&
            Resources.Load<UnityEngine.TextAsset>("Twin")==null &&
            Resources.Load<string>("../Settings")==null, "resource aliases and isolation");
        var template = Resources.Load<UnityEngine.GameObject>("Foes/Mini")!;
        var instance = UnityEngine.Object.Instantiate(template);
        Verify(RuntimeAssets.VideoPath(dest,instance.Raw.Get<VideoPlayerComponent>()!.File) == Exported("Video/cut.mp4"),
            "spawned prefab video");
        var npc = ABMrg.Load<PrefabAsset>("Enemy");
        Verify(RuntimeAssets.AudioPath(dest,npc.Root.Get<AudioSourceComponent>()!.File)==Exported("Sounds/Foes/enemy.wav"),
            "late-loaded prefab sound");
        player.Dispose();
        Verify(Resources.Load<string>("Items/readme")==null,"resource cache retained after session");
        Console.WriteLine("PASS  standalone project export / media collisions / nested dependencies / Resources / source isolation");
    }
}
