using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static int CheckOrganizer(string output)
    {
        var db = ProjectDatabase.Create(Path.Combine(output, "Assets-" + Guid.NewGuid().ToString("N")));
        var scene = new Scene();
        var art = db.CreateFolder(db.AssetRoot, "Art");
        var extra = db.CreateFolder(db.AssetRoot, "Extra");
        string source = Path.Combine(art.Path, "木纹.cgmat");
        MaterialAsset.Create().Save(source);
        db.Refresh();
        string id = db.At(source)!.Id;
        string child = Path.Combine(art.Path, "家具.cgmi");
        new MaterialInstanceAsset { ParentId = id }.Save(child);
        db.Refresh();
        void Require(bool ok) { if (!ok) throw new InvalidDataException("Asset operation invariant failed."); }
        void Reject(Action change)
        {
            try { change(); }
            catch (IOException) { return; }
            throw new InvalidDataException("Unsafe asset operation accepted.");
        }

        string Rename(string path,string name) => AssetOrganizer.Apply(db,scene,"","rename",path,name:name,expected:id);
        string renamed = Rename(source, "黑胡桃");
        Require(!File.Exists(source + ".meta") && db.Find(id)?.Path == renamed && renamed.EndsWith(".cgmat"));
        string moved = AssetOrganizer.Apply(db,scene,"","move",renamed,extra.Path);
        Require(db.Find(id)?.Path == moved && ResourceFiles.ReadId(moved) == id);
        MaterialInstanceAsset.Load(child).Resolve(db);
        Reject(() => AssetOrganizer.Apply(db,scene,"","trash",moved));
        Reject(() => AssetOrganizer.Apply(db,scene,"","trash",moved,expected:Guid.NewGuid().ToString("N")));
        Reject(() => AssetOrganizer.Apply(db,scene,"","move",extra.Path,extra.Path));
        Reject(() => AssetOrganizer.Apply(db,scene,moved,"trash",extra.Path));
        string copy = AssetOrganizer.Apply(db,scene,"","copy",moved,extra.Path);
        string copyId = db.At(copy)!.Id;
        Require(copyId != id && File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(moved)));
        Reject(() => Rename(moved, Path.GetFileName(copy)));
        AssetOrganizer.Apply(db,scene,"","trash",copy);
        Require(!File.Exists(copy) && !File.Exists(copy + ".meta"));
        Require(AssetOrganizer.Apply(db,scene,"","restore") == copy && db.Find(copyId)?.Path == copy);
        string folderCopy = AssetOrganizer.Apply(db,scene,"","copy",art.Path,db.AssetRoot);
        string linkedCopy = Path.Combine(folderCopy, Path.GetFileName(child));
        Require(db.At(linkedCopy)?.Id != db.At(child)?.Id && MaterialInstanceAsset.Load(linkedCopy).ParentId == id);

        using var done = new ManualResetEventSlim();
        string external = Path.Combine(art.Path, "Imported");
        string renamedFolder = external + "2";
        using var watcher = new LinkedAssetWatcher(db.Root,(paths,structural,renames) =>
        {
            if (structural && paths.Contains(external) && renames.Any(pair => pair[1] == renamedFolder)) done.Set();
        });
        Directory.CreateDirectory(external);
        Directory.Move(external,renamedFolder);
        Require(done.Wait(TimeSpan.FromSeconds(6)));
        var sound=Path.Combine(db.AssetRoot,"bell.wav");
        File.WriteAllBytes(sound,[1,2,3]);
        var owner=new GameObject("Bell"); scene.Objects.Add(owner);
        owner.Add(new CameraComponent());
        var audio=owner.Add(new AudioSourceComponent{File="Assets/bell.wav"});
        string level=Path.Combine(db.AssetRoot,"test.cgs");
        SceneFile.Save(scene,level);
        var tex=Path.Combine(db.AssetRoot,"icon.png");
        var mesh=Path.Combine(db.AssetRoot,"scene.gltf");
        File.WriteAllBytes(tex,[0,1]);
        File.WriteAllText(mesh,"{\"images\":[{\"uri\":\"icon.png\"}]}");
        db.Refresh();
        _=CuiGuang.Runtime.ProjectAudit.References(scene,null,db.Root,default);
        int reads=CuiGuang.Runtime.ReferenceCache.Reads;
        _=CuiGuang.Runtime.ProjectAudit.References(scene,null,db.Root,default);
        Require(CuiGuang.Runtime.ReferenceCache.Reads==reads);
        File.SetLastWriteTimeUtc(level,DateTime.UtcNow.AddSeconds(-4));
        _=CuiGuang.Runtime.ProjectAudit.References(scene,null,db.Root,default);
        Require(CuiGuang.Runtime.ReferenceCache.Reads==reads+1);
        Reject(()=>AssetOrganizer.Apply(db,scene,level,"rename",sound,name:"chime",repair:_=>false));
        Require(File.Exists(sound) && audio.File=="Assets/bell.wav");
        string updated=AssetOrganizer.Apply(db,scene,level,"rename",sound,name:"chime",repair:_=>true);
        Require(File.Exists(updated) && audio.File=="Assets/chime.wav" && SceneFile.Load(level).Objects.Single().Get<AudioSourceComponent>()!.File==audio.File);
        AssetOrganizer.Apply(db,scene,level,"rename",tex,name:"new icon",repair:_=>true);
        Require(File.ReadAllText(mesh).Contains("new%20icon.png"));
        Console.WriteLine("Asset organizer: identity, dependencies, copy, move, recycle, restore, collision, indexed references, media and glTF repair passed.");
        return 0;
    }
}
