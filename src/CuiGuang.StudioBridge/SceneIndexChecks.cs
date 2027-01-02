using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Rendering;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckIndexedScene(string output)
    {
        static void Reject(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new InvalidDataException("Invalid scene reference accepted.");
        }
        static void Sidecar(string path,string id) =>
            File.WriteAllText(path+".meta",JsonSerializer.Serialize(new {Guid=id}));
        static MaterialAsset Surface(byte value) => new(Vector4.One,.2f,.7f,new()
        {
            [0]=new MaterialSlot { Albedo=new TextureMap("a",1,1,[value,2,3,255]), Roughness=.3f }
        });
        var root=Path.Combine(output,"IndexedScene");
        var assets=Directory.CreateDirectory(Path.Combine(root,"Assets")).FullName;
        var path=Path.Combine(assets,"main.cgs");
        var mat=Path.Combine(assets,"one.cgmat");
        var other=Path.Combine(assets,"other.txt");
        string id=Guid.NewGuid().ToString("N");
        string unrelated=Guid.NewGuid().ToString("N");
        Surface(1).Save(mat);
        Sidecar(mat,id);
        File.WriteAllText(other,"unrelated");
        Sidecar(other,unrelated);
        var doc=new StudioDocument();
        doc.Open("",true);
        var cube=World.Primitive("立方体");
        Surface(1).Apply(cube,id);
        doc.Scene.AddObject(cube);
        doc.Scene.AddObject(cube.Clone());
        doc.Save(path,false);
        doc.Open(path);
        MaterialSlot First() => doc.Scene.Objects[^2].MaterialSlots[0];
        MaterialSlot Second() => doc.Scene.Objects[^1].MaterialSlots[0];
        if (First()==Second() || !ReferenceEquals(First().Albedo,Second().Albedo) ||
            !File.ReadAllText(path).Contains("ExternalSlots"))
            throw new InvalidDataException("Scene material slot sharing.");
        First().Roughness=.65f;
        doc.Save(path,true);
        doc.Open(path);
        if (First().Roughness!=.65f || Second().Roughness!=.3f)
            throw new InvalidDataException("Material override lost.");
        First().Roughness=.3f;
        First().Albedo=new TextureMap("a",1,1,[99,2,3,255]);
        doc.Save(path,true);
        Surface(8).Save(mat);
        doc.Open(path);
        if (First().Albedo?.Bgra[0]!=99 || Second().Albedo?.Bgra[0]!=8)
            throw new InvalidDataException("Edited map or refreshed asset lost.");
        Console.WriteLine("PASS  External material texture sharing, mutable slots, map overrides and disk reload");

        // An unrelated sidecar can be rewritten in place to duplicate the
        // referenced ID without changing the length or last-write time.
        var original=File.ReadAllText(path);
        var stamp=File.GetLastWriteTimeUtc(other+".meta");
        Sidecar(other,id);
        File.SetLastWriteTimeUtc(other+".meta",stamp);
        Reject(()=>doc.Save(path,true));
        Reject(()=>doc.Open(path));
        if (File.ReadAllText(path)!=original || !File.ReadAllText(other+".meta").Contains(id))
            throw new InvalidDataException("Failed save replaced a scene or repaired a sidecar.");
        Sidecar(other,unrelated);
        File.SetLastWriteTimeUtc(other+".meta",stamp);
        doc.Open(path);
        var moved=Path.Combine(Directory.CreateDirectory(Path.Combine(assets,"nested")).FullName,"renamed.cgmat");
        File.Move(mat,moved);
        File.Move(mat+".meta",moved+".meta");
        Surface(9).Save(mat);
        Sidecar(mat,Guid.NewGuid().ToString("N"));
        doc.Open(path);
        doc.Save(path,true);
        if (Second().Albedo?.Bgra[0]!=8 || !File.ReadAllText(path).Contains("nested/renamed.cgmat"))
            throw new InvalidDataException("Reused old path shadowed a moved GUID.");
        File.Delete(moved);
        Reject(()=>doc.Open(path));
        Surface(10).Save(moved);
        doc.Open(path);
        if (Second().Albedo?.Bgra[0]!=10) throw new InvalidDataException("Restored target missed.");
        var secondRoot=Directory.CreateDirectory(Path.Combine(output,"OtherScene","Assets")).FullName;
        var copy=Path.Combine(secondRoot,"copy.cgs");
        var copyMat=Path.Combine(secondRoot,"new.cgmat");
        File.Copy(path,copy);
        Surface(12).Save(copyMat);
        Sidecar(copyMat,id);
        doc.Open(copy);
        if (Second().Albedo?.Bgra[0]!=12) throw new InvalidDataException("Index leaked across projects.");
        Console.WriteLine("PASS  Scene GUID index, same-stamp duplicates, rename, path reuse, orphan recovery and project switch");

        // Reuse the same material GUID in both projects. The first prefab's
        // relative path is deliberately invalid under the second root.
        var source=new Scene();
        var item=World.Primitive("立方体");
        source.AddObject(item);
        Surface(10).Apply(item,id);
        item.Layer=4;
        var prefab=new ProjectAsset(Guid.NewGuid().ToString("N"),Path.Combine(assets,"cube.prefab"),false,0,0);
        PrefabAsset.Save(source,item,prefab.Path);
        Sidecar(prefab.Path,prefab.Id);
        var otherPrefab=prefab with { Path=Path.Combine(secondRoot,"cube.prefab") };
        File.Copy(prefab.Path,otherPrefab.Path);
        Sidecar(otherPrefab.Path,prefab.Id);
        int lookups=0;
        var index=new SceneGuidIndex();
        var scope=new SceneFile.ReadScope((r,relative)=>{ lookups++; return index.Resolve(r,relative); });
        var prior=PrefabAsset.Load(prefab,scope);
        var otherTree=PrefabAsset.Load(otherPrefab,scope);
        var again=PrefabAsset.Load(prefab,scope);
        static byte Pixel(GameObject obj)=>obj.MaterialSlots[0].Albedo!.Bgra[0];
        if(lookups!=1 || Pixel(prior.Root)!=10 || Pixel(otherTree.Root)!=12 || Pixel(again.Root)!=10 ||
            prior.Root.MaterialSlots[0]==again.Root.MaterialSlots[0] ||
            !ReferenceEquals(prior.Root.MaterialSlots[0].Albedo,again.Root.MaterialSlots[0].Albedo))
            throw new InvalidDataException("Prefab load scope mixed project roots or mutable slots.");
        var stale=new SceneFile.ReadScope(saveRoot:root,relative:new Dictionary<string,string>
        {
            [id]=Path.GetRelativePath(root,mat) // The old path now belongs to another material.
        });
        try { stale.Find(root,id); throw new InvalidDataException("Stale template sidecar accepted."); }
        catch(IOException) {}

        doc.Open("",true);
        var firstRevision=prior.Instantiate(doc.Scene);
        firstRevision.Layer=5;
        item.Layer=8;
        PrefabAsset.Save(source,item,prefab.Path);
        var next=PrefabAsset.Load(prefab);
        var nextRevision=next.Instantiate(doc.Scene);
        nextRevision.Layer=9;
        var nested=new Scene();
        var outer=new GameObject("Outer");
        nested.AddObject(outer);
        next.Instantiate(nested,outer);
        var parentAsset=prefab with { Path=Path.Combine(assets,"outer.prefab"), Id=Guid.NewGuid().ToString("N") };
        PrefabAsset.Save(nested,outer,parentAsset.Path);
        Sidecar(parentAsset.Path,parentAsset.Id);
        var nestedChild=PrefabAsset.Load(parentAsset).Instantiate(doc.Scene).Children.Single();
        nestedChild.MaterialSlots[0].Albedo=new TextureMap("a",1,1,[35,2,3,255]);
        var repeated=Path.Combine(assets,"repeated.cgs");
        doc.Save(repeated,false);
        static string? BaseLayer(GameObject obj)=>obj.PrefabOverrides?.Properties.Single(p=>p.Property=="Layer").BaseJson;
        if(BaseLayer(firstRevision)!="4" || BaseLayer(nextRevision)!="8" ||
            nextRevision.PrefabOverrides?.Properties.Count!=1 ||
            nestedChild.PrefabOverrides?.Properties.Single().Property!="MaterialSlots")
            throw new InvalidDataException("Prefab baseline revision or nested override mixed.");
        Surface(11).Save(moved);
        doc.Save(repeated,true);
        if(nextRevision.PrefabOverrides?.Properties.Any(p=>p.Property=="MaterialSlots")!=true)
            throw new InvalidDataException("Reused a stale material across saves.");
        var restored=SceneFile.Load(repeated);
        if(Pixel(restored.Objects[2])!=10 || Pixel(restored.Objects[3])!=10 || Pixel(restored.Objects[^1])!=35 ||
            Pixel(PrefabAsset.Load(prefab).Root)!=11)
            throw new InvalidDataException("Lost a local texture edit or ignored an external update.");
        Console.WriteLine("PASS  Prefab scoped asset reads, project isolation, independent revisions, nested overrides and external edits");

        var firstLoad=PrefabAsset.Load(prefab);
        Surface(13).Save(moved);
        if(Pixel(firstLoad.Root)!=11 || Pixel(PrefabAsset.Load(prefab).Root)!=13)
            throw new InvalidDataException("Standalone prefab cached material contents.");
        var priorPaths=SceneGuidIndex.ResolveStandalone(root,false);
        string relocated=Path.Combine(assets,"again.cgmat");
        File.Move(moved,relocated);
        File.Move(moved+".meta",relocated+".meta");
        Surface(14).Save(moved);
        Sidecar(moved,Guid.NewGuid().ToString("N"));
        if(Pixel(PrefabAsset.Load(prefab).Root)!=13 ||
            priorPaths!=null && priorPaths[id]!=moved)
            throw new InvalidDataException("Standalone index changed a previous reader or reused an old path.");
        stamp=File.GetLastWriteTimeUtc(other+".meta");
        Sidecar(other,id);
        File.SetLastWriteTimeUtc(other+".meta",stamp);
        Reject(()=>PrefabAsset.Load(prefab));
        Reject(()=>PrefabAsset.Load(prefab));
        Sidecar(other,unrelated);
        File.SetLastWriteTimeUtc(other+".meta",stamp);
        File.Delete(relocated);
        Reject(()=>PrefabAsset.Load(prefab));
        Surface(15).Save(relocated);
        Parallel.For(0,12,new ParallelOptions { MaxDegreeOfParallelism=2 },i=>
        {
            var loaded=PrefabAsset.Load(i%2==0 ? prefab : otherPrefab);
            if(Pixel(loaded.Root)!=(i%2==0 ? 15 : 12))
                throw new InvalidDataException("Concurrent template loads crossed project roots.");
        });
        doc.Open(prefab.Path);
        if(Pixel(doc.Scene.Objects[^1])!=15) throw new InvalidDataException("Studio missed restored template asset.");
        doc.Open(otherPrefab.Path);
        if(Pixel(doc.Scene.Objects[^1])!=12) throw new InvalidDataException("Studio reused another project's template.");
        if(SceneGuidIndex.ResolveStandalone(root,false) is {} warm)
        {
            if(!ReferenceEquals(warm,SceneGuidIndex.ResolveStandalone(root,false)))
                throw new InvalidDataException("Unchanged standalone project index rebuilt.");
            var third=Path.Combine(output,"ThirdIndex");
            var text=Path.Combine(Directory.CreateDirectory(Path.Combine(third,"Assets")).FullName,"test.txt");
            File.WriteAllText(text,"test");
            Sidecar(text,id);
            _=SceneGuidIndex.ResolveStandalone(Path.GetDirectoryName(secondRoot)!,false);
            _=SceneGuidIndex.ResolveStandalone(third,false);
            if(ReferenceEquals(warm,SceneGuidIndex.ResolveStandalone(root,false)) || warm[id]!=relocated)
                throw new InvalidDataException("Standalone index cache retained too many roots or mutated a prior snapshot.");
        }
        Console.WriteLine("PASS  Standalone and Studio prefab loads, live edits, duplicate retries, orphan recovery, parallel projects");
    }

    static void CheckAtlasRefresh()
    {
        var doc=new StudioDocument();
        var scene=new Scene();
        for(int i=0;i<81;i++)
        {
            var node=new GameObject("Sprite"+i);
            node.Add(new SpriteRendererComponent { Texture=$"{i:D3}.png" });
            scene.AddObject(node);
        }
        var first=new Renderer.AtlasStats("080.png",8,8,256,2,true,false,null);
        var second=new Renderer.AtlasStats("079.png",4,4,64,1,false,false,null);
        var page=doc.Diagnostics(scene,"textures",0,null,[first,second]);
        if(page.pages!=3 || page.rows.Length!=40 || page.rows[0].address!=first.Address || page.rows[1].address!=second.Address)
            throw new InvalidDataException("Atlas order or pagination.");
        first=first with { LastUsedFrame=312, Visible=false, Error="missing" };
        page=doc.Diagnostics(scene,"textures",0,null,[second,first]);
        if(!page.rows[0].title.Contains("312") || !page.rows[0].title.Contains("missing"))
            throw new InvalidDataException("Atlas cache reused stale frame or error.");
        second=second with { Bytes=512 };
        scene.Objects[80].Get<SpriteRendererComponent>()!.Texture="079.PNG";
        scene.Objects[80].Enabled=false;
        page=doc.Diagnostics(scene,"textures",0,null,[second,first]);
        if(page.rows[0].address!=second.Address || page.rows[1].address!=null)
            throw new InvalidDataException("Atlas rerank or reference refresh.");
        var refs=doc.Diagnostics(scene,"references",0,"079.png",[]);
        if(!refs.rows.Select(r=>r.id).SequenceEqual([79,80])) throw new InvalidDataException("Lost inactive reference.");
        scene.Objects.RemoveAt(80);
        page=doc.Diagnostics(scene,"textures",8,null,[]);
        if(page.page!=1 || page.pages!=2 || page.rows[^1].address!=second.Address)
            throw new InvalidDataException("Stale atlas after removal.");
        scene=new Scene();
        var a=new GameObject("A");
        var sprite=a.Add(new SpriteRendererComponent { Texture=@"Assets\tiles.png", NormalTexture="Assets/tiles.png" });
        var b=new GameObject("B") { Enabled=false };
        b.Add(new SpriteRendererComponent { Texture=@"assets\TILES.png" });
        scene.AddObject(a);
        scene.AddObject(b);
        first=first with { Address="Assets/tiles.png" };
        page=doc.Diagnostics(scene,"textures",0,null,[first]);
        if(page.rows.Length!=1 || page.rows[0].address!=first.Address || !page.rows[0].title.Contains("2 个引用对象"))
            throw new InvalidDataException("Atlas aliases split the cache entry or counted one owner twice.");
        foreach(var path in new[]{first.Address,@"Assets\tiles.png"})
        {
            refs=doc.Diagnostics(scene,"references",0,path,[]);
            if(!refs.rows.Select(r=>r.id).SequenceEqual([0,1]) || sprite.Texture!=@"Assets\tiles.png")
                throw new InvalidDataException("Mixed atlas separators lost an owner or rewrote its texture.");
        }
        sprite.Texture = "tiles.png";
        b.Get<SpriteRendererComponent>()!.Texture = "tiles";
        first=first with { Aliases=["tiles","tiles.png"] };
        page=doc.Diagnostics(scene,"textures",0,null,[first]);
        if(page.rows.Length!=1 || !page.rows[0].title.Contains("2 个引用对象"))
            throw new InvalidDataException("Resolved byte aliases counted one owner twice.");
        foreach(var path in new[]{first.Address,"TILES.png","tiles"})
            if(!doc.Diagnostics(scene,"references",0,path,[]).rows.Select(r=>r.id).SequenceEqual([0,1]))
                throw new InvalidDataException("Lost an inactive short-name owner.");
        page=doc.Diagnostics(scene,"textures",0,null,[first with { Aliases=null }]);
        if(page.rows.Length!=3 || doc.Diagnostics(scene,"references",0,first.Address,[]).rows.Length!=1)
            throw new InvalidDataException("A stale alias remained after remapping.");
        doc.EndDiagnostics();
        Console.WriteLine("PASS  Atlas page order, live frame details, direct script edits, references and removals");
    }
}
