using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Runtime;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckAssetFields(string output)
    {
        static void Require(bool ok, string label)
        {
            if (!ok) throw new InvalidDataException("Asset fields: " + label);
        }
        var doc = new StudioDocument();
        doc.CreateProject(Path.GetFullPath(Path.Combine(output, "AssetFields")));
        string root = doc.ProjectRoot;
        string FileAt(string relative) => Path.Combine(root,relative);
        var camera = new FlyCamera();
        void Change(string op, object data) => doc.Change(op,JsonSerializer.SerializeToElement(data),camera);
        Change("create",new {shape="audio"});
        int id = doc.Selected;
        var owner = doc.Object;
        owner.Add(new VideoPlayerComponent());
        owner.Add(new SpriteRendererComponent());
        owner.Add(new PostProcessVolumeComponent());
        owner.Add(new Skeleton2DComponent());
        owner.Add(new Stage2DComponent());
        JsonElement Snapshot() => JsonSerializer.SerializeToElement(doc.NodeUpdatedMessage([id]));
        JsonElement Field(int slot, string name) => Snapshot().GetProperty("updates")[0].GetProperty("node")
            .GetProperty("properties")[slot].GetProperty("fields").EnumerateArray().Single(p=>p.GetProperty("name").GetString()==name);
        void Set(int index,string name,string value) => Change("property",new { id,index,name,value });
        void Reject(int index,string name,string value)
        {
            long before = doc.EditRevision;
            try { Set(index,name,value); }
            catch (Exception e) when (e is IOException or InvalidDataException or JsonException)
            {
                Require(before == doc.EditRevision,"invalid assignment changed history");
                return;
            }
            throw new InvalidDataException("Invalid file accepted: " + value);
        }
        const string audio = "Assets/Models/效果.WAV", duplicate = "Assets/效果.WAV", video = "Assets/开场.mp4";
        var empty = Field(0,"File");
        Require(empty.GetProperty("type").GetString()=="asset:AudioClip" && empty.GetProperty("value").GetString()=="无"
            && empty.GetProperty("assetExtensions").Deserialize<string[]>()!.SequenceEqual(RuntimeAssets.AudioExtensions),"audio metadata");
        // The files are newer than the inspector and the project's initial database scan.
        foreach (var file in new[]{audio,duplicate,video,"Assets/preview.ogg"}) File.WriteAllBytes(FileAt(file),[1]);
        Directory.CreateDirectory(FileAt("Assets/Editor"));
        File.WriteAllBytes(FileAt("Assets/Editor/private.wav"),[1]);
        Set(0,"File",audio);
        var options = Snapshot().GetProperty("references").GetProperty("asset:AudioClip").Deserialize<string[]>()!;
        Require(options.Length==3 && options[0]=="无" && options.Contains(audio) && options.Contains(duplicate),"typed picker choices");
        Reject(0,"File",video);
        Reject(0,"File","效果.WAV");
        Reject(0,"File","Assets/Editor/private.wav");
        Reject(0,"File","Assets/../Assets/效果.WAV");
        Reject(0,"File","Assets/missing.wav");
        Require(doc.Object.Get<AudioSourceComponent>()!.File==audio,"invalid drops retain the assigned audio");
        Set(0,"File","无");
        Require(doc.Object.Get<AudioSourceComponent>()!.File=="","clear audio");
        doc.History(false);
        Require(doc.Object.Get<AudioSourceComponent>()!.File==audio,"undo clear");
        Set(1,"File",video);
        Reject(1,"File",audio);
        var outside = Path.GetFullPath(Path.Combine(output,"外部.wav"));
        File.WriteAllBytes(outside,[2]);
        Reject(0,"File",outside);
        Require(!Directory.Exists(FileAt("Assets/Audio")),"implicit import");
        Change("create",new {shape="audio"});
        int other = doc.Selected;
        Change("property",new { id,ids=new[]{id,other},index=0,name="File",value=outside,importMedia=true });
        Require(Directory.GetFiles(FileAt("Assets/Audio"),"*.wav").Length==1 &&
            new[]{id,other}.All(i=>doc.Scene.Objects[i].Get<AudioSourceComponent>()!.File=="Assets/Audio/外部.wav"),
            "one explicit media import for the selection");
        doc.History(false);
        doc.Selected = id;
        Require(doc.Object.Get<AudioSourceComponent>()!.File==audio,"undo imported reference");
        const string image = "Assets/图集.png";
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAANSURBVBhXY2ho+P8fAAaCAv+ce/dzAAAAAElFTkSuQmCC");
        File.WriteAllBytes(FileAt(image),png);
        Set(2,"NormalTexture",FileAt(image));
        Reject(2,"Texture",audio);
        Require(doc.Object.Get<SpriteRendererComponent>()!.NormalTexture==image,"project conversion on nullable texture");
        var db = ProjectDatabase.Open(root);
        var sprite = doc.Object.Get<SpriteRendererComponent>()!;
        sprite.Texture = Guid.NewGuid().ToString("N");
        Require(Field(2,"Texture").GetProperty("value").GetString()=="引用已丢失" && Guid.TryParse(sprite.Texture,out _),"missing GUID");
        sprite.Texture = db.At(FileAt(image))!.Id;
        Require(Field(2,"Texture").GetProperty("value").GetString()==image && Guid.TryParse(sprite.Texture,out _),"resolve old GUID without editing");
        new PostProcessProfile { Exposure = 2 }.Save(FileAt("Assets/夜景.cgvolume"));
        Set(3,"ProfilePath","Assets/夜景.cgvolume");
        File.WriteAllText(FileAt("Assets/坏.cube"),"invalid");
        Reject(3,"LutPath","Assets/坏.cube");
        Require(doc.Object.Get<PostProcessVolumeComponent>() is { Exposure:2, ProfilePath:"Assets/夜景.cgvolume" },"invalid LUT retains profile");
        File.WriteAllLines(FileAt("Assets/柔光.cube"),["LUT_3D_SIZE 2",..Enumerable.Repeat("1 1 1",8)]);
        Set(3,"LutPath","Assets/柔光.cube");
        Require(doc.Object.Get<PostProcessVolumeComponent>()?.ColorLut != null,"apply LUT");
        Set(3,"LutPath","无");
        Require(doc.Object.Get<PostProcessVolumeComponent>() is { ColorLut:null, LutPath:"" },"clear LUT");
        const string rig = "Assets/角色.cgrig2d", map = "Assets/关卡.cg2d";
        Rig2D.Sample().Save(FileAt(rig));
        File.WriteAllText(FileAt(map),JsonSerializer.Serialize(new Studio2D.Stage
            { Library=[new(){Name="图片",Png=png}], Frames=[new()] }));
        Set(4,"Asset",rig);
        Set(5,"Asset",map);
        Require(doc.Object.Get<Skeleton2DComponent>() is { Clips.Count: > 0 } actor &&
            doc.Object.AssetLinks[".cgrig2d"]==actor.Asset && doc.Object.AssetLinks[".cg2d"]==doc.Object.Get<Stage2DComponent>()!.Asset &&
            Field(4,"Asset").GetProperty("value").GetString()==rig && Field(5,"Asset").GetProperty("value").GetString()==map,"2D link and display");
        Set(4,"Asset","无");
        Set(5,"Asset","");
        Require(!doc.Object.AssetLinks.ContainsKey(".cg2d") && !doc.Object.AssetLinks.ContainsKey(".cgrig2d"),"detach 2D references");
        doc.Object.Get<Stage2DComponent>()!.Start(doc.Object);
        doc.Save(doc.FilePath,true);
        doc.Open(doc.FilePath);
        Require(doc.Scene.Objects[id].Get<AudioSourceComponent>()!.File==audio && doc.Scene.Objects[id].Get<VideoPlayerComponent>()!.File==video,
            "media references persist");
        _ = RuntimeAssets.Collect(doc.Scene,root);
        Console.WriteLine("PASS typed media, texture, volume and 2D file references, validation, clear, undo and reload");
        CheckPickerGuids(output);
    }

    static void CheckPickerGuids(string output)
    {
        string root = Path.GetFullPath(Path.Combine(output,"PickerA"));
        string other = Path.GetFullPath(Path.Combine(output,"PickerB"));
        var field = SceneAssetField.Describe(new Skeleton2DComponent(),"Asset")!.Value;
        string id = Guid.NewGuid().ToString("N"), replacement = Guid.NewGuid().ToString("N");
        const string rig = "Assets/演员.CGRIG2D", second = "Assets/Resources/演员.cgrig2d", missing = "引用已丢失";
        static void Write(string project,string relative,string? guid)
        {
            var path = Path.Combine(project,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path,[1]);
            if (guid != null) File.WriteAllText(path+".meta",JsonSerializer.Serialize(new { Guid = guid }));
        }
        void Check(string project,string raw,string expected)
        {
            var picker = new ReferenceChoices.AssetFiles(project);
            string label = picker.Label(field,raw);
            string runtime = field.Resolve(raw,project,new(()=>new AssetIndex(project)));
            if (label != expected || label != runtime)
                throw new InvalidDataException($"Picker {raw} · {label} · expected {expected} · runtime {runtime}");
        }
        Write(root,rig,id);
        Write(other,second,id);
        Check(root,Guid.Parse(id).ToString("B"),rig);
        Check(other,id,second);
        Check(root,id,rig);
        var sidecar = Path.Combine(root,rig+".meta");
        var stamp = File.GetLastWriteTimeUtc(sidecar);
        Write(root,rig,replacement);
        File.SetLastWriteTimeUtc(sidecar,stamp);
        Check(root,id,missing);
        Check(root,replacement,rig);
        Write(root,second,replacement);
        Check(root,replacement,missing);
        Check(root,"演员","演员"); // ambiguous short name
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(sidecar,FileAttributes.Hidden);
            Check(root,replacement,missing);
            File.SetAttributes(sidecar,FileAttributes.Normal);
        }
        File.Delete(Path.Combine(root,rig)); // orphaned .meta
        Check(root,replacement,second);
        Check(root,"演员",second);
        var alias = $"Assets/{id}.cgrig2d";
        Write(root,alias,null);
        Check(root,id,alias); // GUID-like filename without a sidecar
        Write(root,"Assets/关卡.cg2d",id);
        Check(root,id,missing); // matching GUID outranks the alias but has the wrong extension
        Write(root,"Assets/Editor/私有.cgrig2d",replacement);
        Write(root,"Assets/说明.txt",replacement);
        Check(root,replacement,second); // only one runtime byte[] match
        var choices = new ReferenceChoices.AssetFiles(root).Choices(field);
        if (!choices.SequenceEqual(["无", .. new[]{second,alias}.Order(StringComparer.OrdinalIgnoreCase)]))
            throw new InvalidDataException("Picker visibility and ordering");

        using (var writer = new GameArchive.Writer(other))
        {
            writer.Add(new("Game.cgs","",null,1),new MemoryStream([1]));
            writer.Add(new(rig,id,null,1),new MemoryStream([1]));
            writer.Finish();
        }
        using (GameFiles.Mount(other)) Check(other,id,rig);
        Check(other,id,second);
        Console.WriteLine("PASS 2D picker GUIDs, external rewrites, duplicates, aliases, project roots and mounted assets");
    }
}
