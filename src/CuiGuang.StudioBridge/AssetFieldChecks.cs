using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Rendering;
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
        CheckMediaNames(output);
        CheckMediaGuids(output);
        CheckGuidConflicts(output);
        CheckTextureAssets(output);
        CheckTextureAliases(output);
        CheckFontFiles(output);
        CheckThumbnailParents(output);
    }

    static void CheckFontFiles(string output)
    {
        string root = Path.GetFullPath(Path.Combine(output,"FontChoices"));
        string assets = Directory.CreateDirectory(Path.Combine(root,"Assets")).FullName;
        string Write(string relative,int length)
        {
            string path = Path.Combine(assets,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var file = File.Create(path);
            file.SetLength(length);
            return path;
        }
        void Check(params string[] expected)
        {
            var files = UiTextInspector.FontFiles(root);
            if (!files.SequenceEqual(expected)) throw new InvalidDataException("Font menu · " + string.Join(", ",files));
        }
        Directory.CreateDirectory(Path.Combine(assets,"folder.ttf"));
        string valid = Write("UI/字体.OTf",28);
        Write("Editor/test.ttf",UiFontFile.MaxBytes);
        Write("large.ttf",UiFontFile.MaxBytes+1);
        Write("short.otf",27);
        Write("extra.ttf.txt",64);
        File.SetAttributes(Write("hidden.ttf",32),FileAttributes.Hidden);
        Check("Editor/test.ttf","UI/字体.OTf");
        File.Move(valid,Path.Combine(assets,"moved.TTF"));
        Write("short.otf",28);
        Write("Editor/test.ttf",0);
        Check("moved.TTF","short.otf");
        if (UiTextInspector.FontFiles("").Any() || UiTextInspector.FontFiles(Path.Combine(root,"empty")).Any())
            throw new InvalidDataException("Empty project returned font choices.");
        Console.WriteLine("PASS font menu extensions, size limits, hidden files, Editor paths, changes and ordering");
    }

    static void CheckTextureAliases(string output)
    {
        string root = Path.GetFullPath(Path.Combine(output,"TextureAliases"));
        string Write(string path)
        {
            string file = Path.Combine(root,path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file,[1]);
            return file;
        }
        var texture = SceneAssetField.Describe(new SpriteRendererComponent(),"Texture")!.Value;
        var panorama = SceneAssetField.Describe(new ReflectionProbeComponent(),"PanoramaPath")!.Value;
        void Check(params (string Address,string Expected)[] cases)
        {
            // Reuse one reply for different aliases, then start a new one after
            // each disk or mount change. Compare to the full runtime index.
            var picker = new ReferenceChoices.AssetFiles(root);
            _ = picker.Choices(texture);
            var runtime = new Lazy<AssetIndex>(()=>new(root));
            foreach (var (raw,expected) in cases)
            foreach (var field in new[]{texture,panorama})
            {
                string label = picker.Label(field,raw);
                string full = field.Resolve(raw,root,runtime);
                if (label != expected || label != full)
                    throw new InvalidDataException($"Texture alias {raw} · {label} · expected {expected} · runtime {full}");
            }
        }
        const string snow = "Assets/Art/Resources/Tiles/雪.PNG", direct = "Assets/Tiles/雪.jpg";
        const string water = "Assets/UI/water.png";
        string file = Write(snow);
        Write(water);
        Write("Assets/Editor/water.png");
        Write("Assets/water.txt");
        Write("Assets/water.png.wav");
        Check(("water.png",water)); // exact name outranks the .wav stem
        Check(("UI/water",water)); // narrow lookup still includes relative paths
        Check(("雪",snow),(@"Tiles\雪",snow),("tiles/雪.png",snow),("Art/Resources/Tiles/雪",snow),
            ("WATER",water),("water.png",water),("absent","absent"));
        Write(direct);
        Check(("雪","雪"),("雪.PNG",snow),("Tiles/雪",direct),("Tiles/雪.png",snow));
        string audio = Write("Assets/Sound/water.wav");
        Check(("water","water"),("water.png",water),("UI/water",water));
        // Cover both the streamed name and the grouped candidates, including
        // a literal extension that is itself another file's stem.
        Check(("missing","missing"),("雪.PNG",snow),("water","water"),("water.png",water),
            ("ui/WATER",water),("Tiles/雪",direct),("Tiles/雪.png",snow));
        Write("Assets/UI/water.png.bytes");
        Check(("雪", "雪"),("missing","missing"),("UI/water.png",water),("WATER.PNG",water));
        File.Delete(audio);
        string extra = Write("Assets/Extra/water.bytes");
        Check(("雪","雪"),("water","water"),("ui/water",water));
        for (int i=0;i<70;i++) Write($"Assets/Tiles/tiles{i}.png");
        Write("Assets/UI/water.cgvolume");
        Check(("tiles0","Assets/Tiles/tiles0.png"),("雪","雪"),("water","water"),
            ("water.png",water),("UI/water",water));
        // Overflow the supplement. The disk path must still see the byte
        // conflict outside the image menu, including on the second name.
        for (int i=0;i<12;i++) Write($"Assets/Extra/blob{i}.bytes");
        Check(("雪","雪"),("water","water"),("ui/water",water),("water.png",water));
        File.Delete(extra);
        File.Move(file,Path.Combine(root,"Assets/UI/moved.PNG"));
        Check(("water",water),("雪",direct),("moved","Assets/UI/moved.PNG"));
        string id = Guid.NewGuid().ToString("N");
        Write($"Assets/{id}.png");
        File.WriteAllText(Path.Combine(root,water+".meta"),JsonSerializer.Serialize(new { Guid=id }));
        Check(("water",water),(id,water),(Guid.Parse(id).ToString("D"),water));
        using (var writer = new GameArchive.Writer(root))
        {
            foreach (string path in new[]{"Game.cgs","Assets/Packed/water.png","Assets/Packed/Resources/Tiles/雪.png",
                         "Assets/Packed/moved.png","Assets/Packed/moved.ogg"})
                writer.Add(new(path,"",null,1),new MemoryStream([1]));
            writer.Finish();
        }
        using (GameFiles.Mount(root))
            Check(("water","Assets/Packed/water.png"),("Tiles/雪","Assets/Packed/Resources/Tiles/雪.png"),("moved","moved"));
        Check(("water",water),("Tiles/雪",direct),("moved","Assets/UI/moved.PNG"));
        Console.WriteLine("PASS texture aliases, Resources priority, byte asset ambiguity, moves, GUIDs and mounted archives");
    }

    static void CheckTextureAssets(string output)
    {
        string root = Path.GetFullPath(Path.Combine(output,"TextureAssets"));
        string other = Path.GetFullPath(Path.Combine(output,"TextureOther"));
        const string image = "Assets/A/星灯.PNG", moved = "Assets/B/星灯.png", missing = "引用已丢失";
        string id = Guid.NewGuid().ToString("N"), changed = Guid.NewGuid().ToString("N");
        var texture = SceneAssetField.Describe(new SpriteRendererComponent(),"Texture")!.Value;
        var panorama = SceneAssetField.Describe(new ReflectionProbeComponent(),"PanoramaPath")!.Value;
        static string Write(string project,string relative,string? guid = null,int size = 1)
        {
            string path = Path.Combine(project,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var stream = File.Create(path)) stream.SetLength(size);
            if (guid != null) File.WriteAllText(path+".meta",JsonSerializer.Serialize(new { Guid = guid }));
            return path;
        }
        static void Check(string project,SceneAssetField field,string raw,string expected)
        {
            var picker = new ReferenceChoices.AssetFiles(project);
            var label = picker.Label(field,raw);
            var runtime = field.Resolve(raw,project,new(()=>new AssetIndex(project)));
            if (label != expected || label != runtime)
                throw new InvalidDataException($"Texture picker {raw} · {label} · expected {expected} · runtime {runtime}");
        }
        var file = Write(root,image,id);
        Write(other,"Assets/other.hdr",id);
        Check(root,texture,Guid.Parse(id).ToString("D"),image);
        Check(other,panorama,id,"Assets/other.hdr");
        Check(root,panorama,id,image);
        string target = Path.Combine(root,moved);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(file,target);
        File.Move(file+".meta",target+".meta");
        Write(root,image,changed);
        Check(root,texture,id,moved);
        Check(root,texture,changed,image);
        Check(root,texture,"星灯","星灯"); // two matching short names
        var stamp = File.GetLastWriteTimeUtc(file+".meta");
        Write(root,image,id);
        File.SetLastWriteTimeUtc(file+".meta",stamp);
        Check(root,texture,id,missing);
        Check(root,texture,changed,missing);
        File.Delete(file);
        Check(root,texture,id,moved);
        Check(root,texture,changed,missing); // orphaned sidecar
        string alias = $"Assets/{changed}.png";
        Write(root,alias);
        Check(root,texture,changed,alias);
        Check(root,panorama,Guid.Parse(changed).ToString("B").ToUpperInvariant(),alias);
        string duplicate = Write(root,$"Assets/other/{changed}.bytes");
        Check(root,texture,changed,missing); // byte asset outside the picker
        File.Delete(duplicate);
        var pair = new ReferenceChoices.AssetFiles(root);
        _ = pair.Choices(texture);
        if (pair.Label(texture,Guid.NewGuid().ToString("N")) != missing ||
            pair.Label(panorama,Guid.Parse(changed).ToString("D")) != alias ||
            pair.Label(texture,id) != moved)
            throw new InvalidDataException("Mixed missing IDs, filename aliases and valid texture IDs");
        for (int i=0;i<70;i++) Write(root,$"Assets/large/tile{i}.png");
        Check(root,texture,changed,alias);
        Check(root,texture,Guid.NewGuid().ToString("N"),missing);
        if (OperatingSystem.IsWindows())
        {
            var hidden = Write(root,"Assets/hiddenId.png",changed);
            File.SetAttributes(hidden+".meta",FileAttributes.Hidden);
            Check(root,texture,changed,"Assets/hiddenId.png");
            File.SetAttributes(hidden+".meta",FileAttributes.Normal);
            File.Delete(hidden+".meta");
        }
        string textId = Guid.NewGuid().ToString("N");
        Write(root,"Assets/file.txt",textId);
        Check(root,texture,textId,missing);
        string textAlias = $"Assets/{textId}.png";
        Write(root,textAlias);
        Check(root,texture,textId,textAlias); // non-byte IDs cannot mask a byte alias
        string soundId = Guid.NewGuid().ToString("N");
        Write(root,"Assets/music.wav",soundId);
        Check(root,texture,soundId,missing);
        Write(root,$"Assets/{soundId}.png");
        Check(root,texture,soundId,missing); // genuine audio ID still outranks the image
        string hiddenId = Guid.NewGuid().ToString("N");
        Write(root,"Assets/Editor/ignored.wav",hiddenId);
        string visible = $"Assets/{hiddenId}.png";
        Write(root,visible);
        Check(root,texture,hiddenId,visible);
        string blobId = Guid.NewGuid().ToString("N");
        Write(root,"Assets/payload.bytes",blobId);
        Check(root,texture,blobId,missing);
        Write(root,$"Assets/{blobId}.png");
        Check(root,texture,blobId,missing);
        Write(root,"Assets/other.wav",changed);
        Check(root,texture,changed,missing);
        using (var writer = new GameArchive.Writer(other))
        {
            writer.Add(new("Game.cgs","",null,1),new MemoryStream([1]));
            writer.Add(new(image,id,null,1),new MemoryStream([1]));
            writer.Add(new(alias,"",null,1),new MemoryStream([1]));
            writer.Finish();
        }
        using (GameFiles.Mount(other))
        {
            Check(other,texture,id,image);
            Check(other,texture,changed,alias);
        }
        Check(other,texture,id,"Assets/other.hdr");
        Check(other,texture,changed,missing);

        // UI embeds local copies, including Editor images. Preserve its distinct
        // formats, size bounds and full relative paths for duplicate names.
        const int max = 4 * 1024 * 1024;
        Write(other,"Assets/Editor/图标.BMP");
        Write(other,"Assets/UI/图标.BMP");
        Write(other,"Assets/limit.JpEg",size:max);
        Write(other,"Assets/zero.jpg",size:0);
        Write(other,"Assets/oversize.png",size:max+1);
        Write(other,"Assets/ignore.gif");
        if (OperatingSystem.IsWindows()) File.SetAttributes(Write(other,"Assets/hidden.png"),FileAttributes.Hidden);
        if (!UiPictureAsset.Names(other).SequenceEqual(["Editor/图标.BMP","limit.JpEg","UI/图标.BMP"]))
            throw new InvalidDataException("UI picture visibility, formats, size bounds or order changed");
        Write(other,"Assets/zero.jpg");
        Write(other,"Assets/limit.JpEg",size:max+1);
        File.Move(Path.Combine(other,"Assets/UI/图标.BMP"),Path.Combine(other,"Assets/UI/moved.png"));
        if (!UiPictureAsset.Names(other).SequenceEqual(["Editor/图标.BMP","UI/moved.png","zero.jpg"]))
            throw new InvalidDataException("UI picture choices stale after move or resize");
        Console.WriteLine("PASS texture and panorama GUIDs, moves, duplicate IDs, aliases, mounted packs and UI image menus");
    }

    static void CheckMediaNames(string output)
    {
        string root = Path.GetFullPath(Path.Combine(output,"MediaNames"));
        var audio = SceneAssetField.Describe(new AudioSourceComponent(),"File")!.Value;
        var video = SceneAssetField.Describe(new VideoPlayerComponent(),"File")!.Value;
        string Write(string path)
        {
            string file = Path.Combine(root,path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file,[1]);
            return file;
        }
        var picker = new ReferenceChoices.AssetFiles(root);
        void Check(SceneAssetField field,string raw,string expected)
        {
            string label = picker.Label(field,raw);
            string runtime = field.Resolve(raw,root,new(()=>new AssetIndex(root)));
            if (label != expected || label != runtime)
                throw new InvalidDataException($"Media picker {raw} · {label} · expected {expected} · runtime {runtime}");
        }
        Write("Assets/Audio/钟.WAV");
        Write("Assets/Editor/钟.wav");
        Write("Assets/.cache/钟.wav");
        Write("Assets/Clips/intro.mp4");
        Write("Assets/Other/intro.mp4");
        string stream = Write("Assets/StreamingAssets/intro.mp4");
        Check(audio,"钟.wav","Assets/Audio/钟.WAV");
        Check(audio,"./Audio/钟.WAV","Assets/Audio/钟.WAV");
        Check(audio,"../钟.wav","../钟.wav");
        Check(audio,"unknown.wav","unknown.wav");
        Check(video,"intro.mp4","Assets/StreamingAssets/intro.mp4");
        Check(video,"Clips/intro.mp4","Assets/Clips/intro.mp4");
        Check(video,"./intro.mp4","./intro.mp4");
        Check(audio,"intro.mp4","intro.mp4");

        File.Delete(stream);
        string duplicate = Write("Assets/StreamingAssets/钟.wav");
        Write("Assets/Audio/unknown.wav");
        picker = new(root);
        Check(audio,"钟.wav","钟.wav"); // audio has no streaming override
        Check(audio,"unknown.wav","Assets/Audio/unknown.wav");
        Check(video,"intro.mp4","intro.mp4");
        File.Delete(duplicate);
        File.Delete(Path.Combine(root,"Assets/Other/intro.mp4"));
        picker = new(root);
        Check(audio,"钟.wav","Assets/Audio/钟.WAV");
        Check(video,"intro.mp4","Assets/Clips/intro.mp4");

        using (var writer = new GameArchive.Writer(root))
        {
            foreach (var path in new[]{"Game.cgs","Assets/Pack/钟.wav","Assets/StreamingAssets/intro.mp4",
                "Assets/Pack/intro.mp4","Assets/A/unknown.wav","Assets/B/unknown.wav"})
                writer.Add(new(path,"",null,1),new MemoryStream([1]));
            writer.Finish();
        }
        using (GameFiles.Mount(root))
        {
            picker = new(root);
            Check(audio,"钟.wav","Assets/Pack/钟.wav");
            Check(audio,"unknown.wav","unknown.wav");
            Check(video,"intro.mp4","Assets/StreamingAssets/intro.mp4");
        }
        picker = new(root);
        Check(audio,"钟.wav","Assets/Audio/钟.WAV");
        Check(video,"intro.mp4","Assets/Clips/intro.mp4");
        Console.WriteLine("PASS legacy media picker names, duplicates, streaming priority, disk edits and mounted archives");
    }

    static void CheckMediaGuids(string output)
    {
        string root = Path.GetFullPath(Path.Combine(output,"MediaIds"));
        string other = Path.GetFullPath(Path.Combine(output,"MediaIdsOther"));
        var audio = SceneAssetField.Describe(new AudioSourceComponent(),"File")!.Value;
        var video = SceneAssetField.Describe(new VideoPlayerComponent(),"File")!.Value;
        string a = Guid.NewGuid().ToString("N"), v = Guid.NewGuid().ToString("N");
        const string sound = "Assets/Audio/开场.WAV", clip = "Assets/Clips/intro.MP4";
        const string stream = "Assets/StreamingAssets/intro.mp4", missing = SceneAssetField.Missing;
        static string Write(string project,string path,string? id = null)
        {
            string file = Path.Combine(project,path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file,[1]);
            if (id != null) File.WriteAllText(file+".meta",JsonSerializer.Serialize(new { Guid=id }));
            return file;
        }
        void Check(string project,params (SceneAssetField Field,string Raw,string Expected)[] cases)
        {
            var picker = new ReferenceChoices.AssetFiles(project);
            var runtime = new Lazy<AssetIndex>(()=>new(project));
            foreach (var (field,raw,expected) in cases)
            {
                _ = picker.Choices(field);
                string label = picker.Label(field,raw), full = field.Resolve(raw,project,runtime);
                if (label != expected || label != full)
                    throw new InvalidDataException($"Media ID {raw} · {label} · expected {expected} · runtime {full}");
            }
        }
        string file = Write(root,sound,a);
        Write(root,clip,v);
        Write(root,stream);
        Write(root,$"Assets/{a}.mp4");
        Write(other,"Assets/other.wav",a);
        Check(root,(audio,Guid.Parse(a).ToString("D").ToUpperInvariant(),sound),(video,a,missing),
            (video,Guid.Parse(v).ToString("B"),clip),(video,"intro.mp4",stream),(audio,v,missing));
        Check(other,(audio,a,"Assets/other.wav"),(video,v,missing));
        string dupe = Write(root,"Assets/other.wav",a);
        Check(root,(audio,a,missing),(video,v,clip));
        File.Delete(dupe); // orphaned sidecar
        const string moved = "Assets/Audio/new.wav";
        string target = Path.Combine(root,moved);
        File.Move(file,target);
        File.Move(file+".meta",target+".meta");
        Check(root,(audio,a,moved));
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(target+".meta",FileAttributes.Hidden);
            Check(root,(audio,a,moved));
            File.SetAttributes(target+".meta",FileAttributes.Normal);
        }
        string x = Guid.NewGuid().ToString("N"), y = Guid.NewGuid().ToString("N");
        string xFile = $"Assets/{x}.wav", yFile = $"Assets/{y}.mp4";
        Write(root,xFile);
        Write(root,yFile);
        Write(root,"Assets/Editor/ignored.wav",x);
        Write(root,"Assets/note.txt",y);
        Check(root,(audio,x,xFile),(video,y,yFile));
        // A disk fallback must still consider GUID-shaped media stems.
        for (int i=0;i<12;i++) Write(root,$"Assets/blob{i}.bytes");
        Check(root,(video,y,yFile),(audio,x,xFile));
        Write(root,$"Assets/Another/{x}.bytes");
        string alt = $"Assets/StreamingAssets/{y}.mp4";
        Write(root,alt);
        Check(root,(audio,x,missing),(video,y,missing),(video,y+".mp4",alt));
        using (var writer = new GameArchive.Writer(root))
        {
            writer.Add(new("Game.cgs","",null,1),new MemoryStream([1]));
            writer.Add(new("Assets/Packed/music.wav",a,null,1),new MemoryStream([1]));
            writer.Add(new("Assets/Packed/movie.mp4",v,null,1),new MemoryStream([1]));
            writer.Finish();
        }
        using (GameFiles.Mount(root))
            Check(root,(audio,a,"Assets/Packed/music.wav"),(video,v,"Assets/Packed/movie.mp4"),(audio,x,missing));
        Check(root,(audio,a,moved),(video,v,clip));
        Console.WriteLine("PASS media GUIDs, aliases, wrong types, duplicate IDs, moves, projects and mounts");
    }

    static void CheckGuidConflicts(string output)
    {
        string root = Path.GetFullPath(Path.Combine(output,"GuidConflicts"));
        var audio = SceneAssetField.Describe(new AudioSourceComponent(),"File")!.Value;
        string unique = Guid.NewGuid().ToString("N"), shared = Guid.NewGuid().ToString("N");
        const string song = "Assets/Audio/song.wav", other = "Assets/Audio/other.wav";
        string Write(string path,string? id = null)
        {
            string file = Path.GetFullPath(path,root);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file,[1]);
            if (id != null) File.WriteAllText(file+".meta",JsonSerializer.Serialize(new { Guid=id }));
            return file;
        }
        void Check(string id,string expected)
        {
            var picker = new ReferenceChoices.AssetFiles(root);
            _ = picker.Choices(audio);
            string actual = picker.Label(audio,id);
            string full = audio.Resolve(id,root,new(()=>new AssetIndex(root)));
            if (actual != expected || actual != full)
                throw new InvalidDataException($"Conflicting IDs · {actual} · expected {expected} · runtime {full}");
        }
        static void Reject(Action read)
        {
            try { read(); }
            catch (InvalidDataException) { return; }
            throw new InvalidDataException("A strict reader accepted duplicate metadata");
        }
        string first = Write(song,unique);
        string alias = $"Assets/{shared}.wav";
        Write(alias);
        string text = Write("Assets/A.txt",shared);
        var old = SceneGuidIndex.RuntimeEntries(root);
        Write("Assets/B.txt",shared);
        string copy = Write("Assets/C.txt",shared);
        var snapshot = SceneGuidIndex.RuntimeEntries(root);
        if (old != null)
        {
            if (snapshot == null || snapshot.Unique.GetValueOrDefault(unique) != song ||
                snapshot.Conflicts?.Count != 1 || !snapshot.Conflicts.ContainsKey(shared) ||
                snapshot.Unique.ContainsKey(shared) || old.Unique[shared] != "Assets/A.txt" ||
                !ReferenceEquals(snapshot,SceneGuidIndex.RuntimeEntries(root)))
                throw new InvalidDataException("Unrelated duplicates invalidated or mutated the GUID lookup");
            Reject(()=>SceneGuidIndex.ResolveStandalone(root,false));
            Reject(()=>SceneGuidIndex.ResolveStandalone(root,true));
            Reject(()=>new SceneGuidIndex().Resolve(root,false));
        }
        Check(unique,song);
        Check(shared,alias); // only text IDs conflict, so the byte alias wins
        void Group(string? path,bool ambiguous=false)
        {
            if (old == null) return;
            var current=SceneGuidIndex.RuntimeEntries(root);
            if (current?.Conflicts?.TryGetValue(shared,out var match) != true || match.NeedsFallback ||
                match.BytePath != path && !ambiguous || match.Ambiguous != ambiguous ||
                current.Unique.ContainsKey(shared))
                throw new InvalidDataException("Incorrect byte candidate set for conflicting GUID");
            Reject(()=>SceneGuidIndex.ResolveStandalone(root,false));
        }
        Group(null);
        string second = Write(other,shared);
        Check(shared,other); // one byte ID outranks the alias
        Group(other);
        string wrong = Write("Assets/Voice/hidden-type.bytes",shared);
        Group(null,true);
        Check(shared,SceneAssetField.Missing); // filter field extensions after resolving all byte IDs
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(wrong,FileAttributes.Hidden);
            Group(other);
            Check(shared,other);
            File.SetAttributes(second,FileAttributes.Hidden);
            Group(null);
            Check(shared,alias);
            File.SetAttributes(wrong,FileAttributes.Normal);
            Group("Assets/Voice/hidden-type.bytes");
            Check(shared,SceneAssetField.Missing);
            File.SetAttributes(second,FileAttributes.Normal);
            Group(null,true);
        }
        File.Delete(wrong);
        Group(other);
        string third = Write("Assets/Audio/third.wav",shared);
        Group(null,true);
        Check(shared,SceneAssetField.Missing);
        Check(unique,song);
        File.Delete(third); // orphaned metadata no longer conflicts
        Write("Assets/Editor/ignored.wav",shared);
        Group(other);
        Check(shared,other);
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(first+".meta",FileAttributes.Hidden);
            if (old != null && SceneGuidIndex.RuntimeEntries(root)?.Unique.GetValueOrDefault(unique) != song)
                throw new InvalidDataException("Runtime lookup skipped hidden metadata");
            Check(unique,song);
            File.SetAttributes(first+".meta",FileAttributes.Normal);
        }
        using (var writer = new GameArchive.Writer(root))
        {
            writer.Add(new("Game.cgs","",null,1),new MemoryStream([1]));
            writer.Add(new("Assets/Pack/song.wav",unique,null,1),new MemoryStream([1]));
            writer.Finish();
        }
        using (GameFiles.Mount(root))
        {
            if (SceneGuidIndex.RuntimeEntries(root) != null) throw new InvalidDataException("Pack used a disk snapshot");
            Check(unique,"Assets/Pack/song.wav");
        }
        Check(unique,song);
        foreach (string path in new[]{text,copy,Path.Combine(root,"Assets/B.txt"),Path.Combine(root,"Assets/Editor/ignored.wav")})
            File.Delete(path);
        if (old != null && (SceneGuidIndex.ResolveStandalone(root,false)?[shared] != second ||
            SceneGuidIndex.RuntimeEntries(root)?.Unique.GetValueOrDefault(shared) != other ||
            snapshot?.Conflicts?.ContainsKey(shared) != true))
            throw new InvalidDataException("Resolving duplicates did not restore strict lookup or mutated the old snapshot");
        Check(shared,other);
        Console.WriteLine("PASS per-ID byte conflicts, strict readers, aliases, type order, hidden file changes, mounts and repair");
        if (!OperatingSystem.IsWindows()) return;

        // Runtime IDs include hidden sidecars. Scene and prefab validation must
        // never inherit them, even when both views alternate on the same root.
        string meta = first+".meta";
        File.SetAttributes(meta,FileAttributes.Hidden);
        string visible = Write("Assets/Audio/visible.wav",unique);
        var conflict = SceneGuidIndex.RuntimeEntries(root);
        Check(unique,SceneAssetField.Missing);
        if (old != null && (conflict?.Conflicts?.GetValueOrDefault(unique).Ambiguous != true ||
            SceneGuidIndex.ResolveStandalone(root,false)?[unique] != visible ||
            SceneGuidIndex.ResolveStandalone(root,true)?[unique] != "Assets/Audio/visible.wav" ||
            !ReferenceEquals(conflict,SceneGuidIndex.RuntimeEntries(root))))
            throw new InvalidDataException("Runtime and strict GUID views interfered");
        File.SetAttributes(meta,FileAttributes.Normal);
        if (old != null) Reject(()=>SceneGuidIndex.ResolveStandalone(root,true));
        File.SetAttributes(meta,FileAttributes.System);
        Check(unique,SceneAssetField.Missing);
        var strict = new SceneGuidIndex();
        if (old != null && strict.Resolve(root,false)?[unique] != visible)
            throw new InvalidDataException("Strict reader included system metadata");
        var written = File.GetLastWriteTimeUtc(meta);
        string replacement = Guid.NewGuid().ToString("N");
        using (var stream = File.Open(meta,FileMode.Open,FileAccess.Write))
            JsonSerializer.Serialize(stream,new { Guid=replacement });
        File.SetLastWriteTimeUtc(meta,written);
        Check(replacement,song);
        Check(unique,"Assets/Audio/visible.wav");
        if (old != null && (SceneGuidIndex.RuntimeEntries(root)?.Unique.GetValueOrDefault(replacement) != song ||
            strict.Resolve(root,true)?.ContainsKey(replacement) != false ||
            conflict?.Conflicts?.GetValueOrDefault(unique).Ambiguous != true))
            throw new InvalidDataException("System metadata rewrite or snapshot isolation");
        File.SetAttributes(meta,FileAttributes.Normal);
        if (old != null && strict.Resolve(root,false)?[replacement] != first)
            throw new InvalidDataException("Strict reader missed restored metadata");
        Console.WriteLine("PASS hidden and system sidecars, alternating strict and runtime IDs and same-length rewrites");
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
        var stage = SceneAssetField.Describe(new Stage2DComponent(),"Asset")!.Value;
        var fields = new ReferenceChoices.AssetFiles(root);
        _ = fields.Choices(field);
        if (fields.Label(field,"演员")!=second || fields.Label(stage,"关卡")!="Assets/关卡.cg2d")
            throw new InvalidDataException("Mixed skeleton and stage aliases");
        Write(root,"Assets/关卡.bytes",null);
        fields = new(root);
        _ = fields.Choices(stage);
        if (fields.Label(field,"演员")!=second || fields.Label(stage,"关卡")!="关卡")
            throw new InvalidDataException("Ambiguous stage alias");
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
        using (GameFiles.Mount(other))
        {
            Check(other,id,rig);
            Check(other,"演员",rig);
        }
        Check(other,id,second);
        Console.WriteLine("PASS 2D picker GUIDs, external rewrites, duplicates, aliases, project roots and mounted assets");
    }
}
