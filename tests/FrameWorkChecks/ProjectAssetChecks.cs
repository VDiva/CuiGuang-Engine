using System.IO.Compression;
using System.Text.Json;
using CuiGuang.Core;
using FrameWork;
using Resources = UnityEngine.Resources;

static class ProjectAssetChecks
{
    static void Check(bool valid,string label)
    {
        if (!valid) throw new InvalidDataException(label);
    }

    public static async Task Run(string temp)
    {
        var db = ProjectDatabase.Create(Path.Combine(temp,"GlobalRelease"));
        string Put(string name,string value)
        {
            var file = Path.GetFullPath(name,db.AssetRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file,value);
            return file;
        }
        var config = Put("Settings/ConfigData.json","""{"versions":"1"}""");
        var old = Put("old.bytes","old");
        Put("Items/note.txt","project");
        Put("Packs/Resources/Items/note.txt","resources");
        Put("FrameWork/Asset/Items/note.txt","framework");
        Put("Items/Generic.asset","""{"type":"Generic","fields":{}}""");
        Put("Editor/private.json","{}");
        Put("Tools/Editor/Test.txt","editor");
        Put("Scripts/Source.cs","source");
        Put("Plugins/Native.dll","plugin");
        Put("Xlsx/Data.xlsx","xlsx");
        Put("Broken.asset","invalid");
        db.Refresh();
        var id = db.At(config)!.Id;
        var release = Path.Combine(temp,"Global.cgpack");
        var baseline = Path.Combine(temp,"Baseline");
        var full = ContentRelease.Build(db.Root,null,release);
        Check(full.Changed.Length == 6 && full.After.Files.Any(f=>f.Guid==id),"unexpected release contents");
        ContentRelease.Rebuild(null,release,baseline);
        Check(FrameworkLauncher.InspectAssets(baseline).SequenceEqual(FrameworkLauncher.InspectAssets(db.Root)),
            "full package paths and GUIDs");
        File.WriteAllText(config,"""{"versions":"2"}""");
        File.Delete(old);
        Put("地图/内容.bytes","new");
        db.Refresh();
        var patch = Path.Combine(temp,"GlobalUpdate.cgpack");
        var updated = Path.Combine(temp,"Updated");
        var delta = ContentRelease.Build(db.Root,baseline,patch);
        Check(delta.Changed.SequenceEqual(["Assets/Settings/ConfigData.json","Assets/地图/内容.bytes"]) &&
            delta.Removed.SequenceEqual(["Assets/old.bytes"]),"ordinary content changes");
        var rebuilt = ContentRelease.Rebuild(baseline,patch,updated);
        Check(rebuilt.Files.SequenceEqual(ContentRelease.Capture(db.Root).Files),"update paths, GUIDs and hashes");
        using (var session = new PlaySession(World.Create(false)))
        {
            session.Start(projectRoot:updated);
            using (var reader = new StreamReader(ABMrg.LoadStream(id)))
                Check(reader.ReadToEnd() == """{"versions":"2"}""" && ABMrg.GetRefCount<string>(id) == 0,
                    "stream updated content by GUID without populating the text cache");
            await Config.InitializeAsync();
            Check(Config.ClientVersion=="2" && ABMrg.GetRefCount<string>(id)==0,"config outside FrameWork");
            Check(!ABMrg.HasAsset<byte[]>("old") && (await ABMrg.LoadAsync<byte[]>("地图/内容")).SequenceEqual("new"u8.ToArray()) &&
                ABMrg.ReleaseAsset<byte[]>("Assets/地图/内容.bytes"),"new and removed content");
            Check(await ABMrg.LoadAsync<string>("Items/note")=="project" &&
                Resources.Load<string>("Assets/FrameWork/Asset/Items/note.txt")=="framework" &&
                Resources.Load<string>("Assets/Packs/Resources/Items/note")=="resources" &&
                Resources.Load<string>("note")==null && Resources.LoadAll<string>("Assets/Items").Length==1 &&
                Resources.LoadAll<string>("Items").SequenceEqual(["project"]),
                "explicit project addresses take precedence over legacy aliases");
        }
        // A content update must refuse editor data and non-asset paths even in a hand-written manifest.
        foreach (var invalid in new[] {"Assets/Editor/secret.txt","Assets/../outside.json","Assets/.source/tool.json",
            "Assets/Bad.dll","Assets/Bad.cs","Assets/Bad.xlsx","Other/data.json"})
        {
            string package = Path.Combine(temp,Guid.NewGuid().ToString("N")+".cgpack");
            using (var archive = ZipFile.Open(package,ZipArchiveMode.Create))
            using (var manifest = archive.CreateEntry("release.json").Open())
                JsonSerializer.Serialize(manifest,new ContentRelease.Delta(new(1,[]),
                    new(1,[new(invalid,"",0,"")]),[invalid],[]));
            try
            {
                ContentRelease.Rebuild(null,package,Path.Combine(temp,"BadVersion"));
                throw new Exception("accepted invalid path "+invalid);
            }
            catch (InvalidDataException error) when (error.Message.Contains("无效资源路径")) { }
        }
        Console.WriteLine("PASS  global content baseline / update / removal / address priority / excluded paths");
        CheckStreams(db);
    }

    static void CheckStreams(ProjectDatabase db)
    {
        static void Reject<T>(string address) where T : Exception
        {
            try { using var unexpected = ABMrg.LoadStream(address); }
            catch (T) { return; }
            throw new InvalidDataException($"LoadStream accepted {address} instead of throwing {typeof(T).Name}");
        }

        // Create the large fixture only after all content packages have been built.
        const string path = "Assets/Items/Generic.mp4";
        const int length = 32 * 1024 * 1024;
        var file = Path.Combine(db.Root,path);
        using (var writer = File.Create(file))
        {
            writer.WriteByte(17);
            writer.Position = length - 1;
            writer.WriteByte(93);
        }
        db.Refresh();
        string id = db.At(file)!.Id;
        using var session = new PlaySession(World.Create(false));
        session.Start(projectRoot:db.Root);
        Reject<InvalidDataException>("note.txt");
        Reject<InvalidDataException>("Generic"); // Generic.asset and Generic.mp4 have different types.
        using (var asset = ABMrg.LoadStream("Assets/Items/Generic.asset"))
            Check(asset.ReadByte() == '{',"stream the raw registered script asset");
        foreach (var blocked in new[] { file,"../Items/Generic.mp4","Assets/Items/../Items/Generic.mp4",
            "Assets/Editor/private.json","Assets/Tools/Editor/Test.txt","Assets/Scripts/Source.cs",
            "Assets/Plugins/Native.dll","Assets/Broken.asset",path+".meta" })
            Reject<FileNotFoundException>(blocked);

        long before = GC.GetAllocatedBytesForCurrentThread();
        using (var first = ABMrg.LoadStream(path))
        {
            using (var second = ABMrg.LoadStream(id))
            {
                Check(first.CanRead && first.CanSeek && !first.CanWrite && first.Length == length &&
                    second.CanRead && second.CanSeek && !second.CanWrite && second.Length == length,
                    "read-only seekable streams by path and GUID");
                first.Seek(-1,SeekOrigin.End);
                Check(first.ReadByte() == 93 && second.Position == 0 && second.ReadByte() == 17 &&
                    first.Position == length,"each LoadStream has its own cursor");
                Check(ABMrg.GetRefCount<object>(id) == 0 && ABMrg.GetRefCount<byte[]>(path) == 0 &&
                    !ABMrg.TryGetLoaded<object>(path,out _) && !ABMrg.TryGetLoaded<byte[]>(id,out _),
                    "open streams bypass the asset cache");
            }
            first.Position = 0;
            Check(first.ReadByte() == 17,"disposing one stream leaves the other usable");
        }
        Check(GC.GetAllocatedBytesForCurrentThread() - before < length / 4,
            "opening and probing large assets must not allocate a full-file buffer");
        File.Delete(file);
        Check(ABMrg.HasAsset<byte[]>(id),"missing file is still indexed");
        Reject<FileNotFoundException>(id);
        Console.WriteLine("PASS  LoadStream / independent cursors / bounded allocation / aliases / exclusions / missing file");
    }
}
