using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelInspectorWorker
{
    static void CheckNativeImports(ProjectDatabase db, ModelPosePreview preview)
    {
        static void Require(bool ok,string message)
        {
            if (!ok) throw new InvalidOperationException(".cgmodel · " + message);
        }

        var mesh = new ModelDocument();
        mesh.AddPrimitive("cube", Vector3.Zero);
        mesh.AddBone(-1,Vector3.Zero,Vector3.UnitY);
        mesh.SetKey(0,[Quaternion.Identity]);
        mesh.SetKey(30,[Quaternion.CreateFromAxisAngle(Vector3.UnitY,.5f)]);
        var expressions = new ModelExpressions(mesh);
        mesh.Vertices[0] += .1f * Vector3.UnitY;
        expressions.Store(mesh,"微笑",1);
        expressions.Show(mesh,-1);
        var document = new ModelProject(1,mesh,[new("mirror",0)],expressions.Capture(),null,0,0,0,
            Vector3.Zero,2,0,0,false,false,true,[]);
        string file = Path.Combine(db.AssetRoot,"角色.cgmodel");
        void Write(ModelProject p,string path) => p.Write(path,File.GetLastWriteTimeUtc(path));
        Write(document,file);
        string sourceHash = ProjectFbx.Digest(file);
        var source = db.RefreshFile(file)!;
        string cache = ModelImports.Native(db.Root,file);
        string stamp = Stamp(cache);
        Require(PreparedModel.NeedsWorker(source) && cache == ModelImports.Native(db.Root,file) &&
            stamp == Stamp(cache) && ProjectFbx.Digest(file) == sourceHash, "后台转换缓存复用失败。");
        var details = ModelInspection.Read(db.Root,file);
        Require(details.triangles == mesh.FaceCount*2 && details.shapes is [{ name:"微笑" }] &&
            details.clips.Length >= 2 && details.bones.Length == 1 &&
            details.cost is { batches: >0, skinVertices: >0, meshBytes: >0 } c && c.faces == details.triangles,
            "修改器、表情、骨骼、片段或预算未反映到导入结果。");
        var settings = new ModelImports.Settings(1.5f,0,1,compact:true,lod:2);
        ModelImports.Save(db.Root,file,settings);
        var first = preview.Render(db.Root,file,301,-1,0).ToArray();
        Require(preview.Stats is { draws:>0, faces:>0 },"缺少预览统计。");
        preview.Render(db.Root,file,301,0,.5f);
        Require(preview.Render(db.Root,file,301,-1,0).SequenceEqual(first),"动作与静态预览互相干扰。");
        var trimmed = Save(db.Root,file,Stamp(file),0,0,.3f,"原生工程裁剪",true);
        Require(ModelInspection.Read(db.Root,trimmed).clips is [{duration:>.28f and <.32f}],
            "动作裁剪未读取原生工程。");

        var scene = new StudioDocument();
        scene.Open(db.ProjectFile);
        var camera = new FlyCamera();
        var previewOnly = scene.PreviewPlacement(file,part:new ModelPart("clip",1,Stamp(file)));
        Require(previewOnly.Root?.Get<AnimatorComponent>()?.Clip == 1 && ModelImports.Published(db,source) == null,
            "悬停不应发布场景副本。");
        scene.Place(previewOnly,camera);
        int a = scene.Selected;
        var prepared = PreparedModel.Read(db.Root,source,null,CancellationToken.None).GetAwaiter().GetResult();
        scene.PlacePrepared("import",JsonSerializer.SerializeToElement(new {path=file}),camera,prepared);
        int b = scene.Selected;
        db.Refresh();
        var runtime = ModelImports.Published(db,source)!;
        var original = scene.Scene.Objects[a];
        Require(a != b && scene.Object.AssetId == runtime.Id && original.AssetId == runtime.Id &&
            scene.SceneModelSource(original) == file, "实例未共享缓存或丢失源文件链接。");
        original.Position = new(2,3,4);
        original.Rotation = new(10,15,20);
        original.Scale = new(2,1,2);
        original.Get<ColliderComponent>()!.Size = new(6,7,8);
        original.MaterialSlots[0].Roughness = .27f;
        original.Add(new ScriptComponent{ClassName="KeepInstanceScript"});
        var revised = document with { Modifiers=[] };
        Write(revised,file);
        Require(scene.RefreshLinkedAssets([file],true).Length == 2,"没有刷新两个实例。");
        var updated = scene.Scene.Objects[a];
        Require(updated.Meshes.Sum(m=>m.Indices.Length/3)==mesh.FaceCount && updated.Position==new Vector3(2,3,4) &&
            updated.Rotation==new Vector3(10,15,20) && updated.Scale==new Vector3(2,1,2) &&
            updated.Get<ColliderComponent>()!.Size==new Vector3(6,7,8) && updated.MaterialSlots[0].Roughness==.27f &&
            updated.Get<ScriptComponent>()?.ClassName=="KeepInstanceScript" && updated.Get<AnimatorComponent>()?.Clip==1,
            "重导未保留脚本、材质、碰撞、动作或变换。");
        var before = ProjectFbx.Digest(runtime.Path);
        Write(revised with { Shapes=null }, file);
        bool rejected = false;
        try { scene.RefreshLinkedAssets([file],true); }
        catch (InvalidDataException) { rejected=true; }
        Require(rejected && ProjectFbx.Digest(runtime.Path)==before && scene.Scene.Objects[a]==updated,
            "不兼容的动作修改覆盖了已有模型。");
        Write(revised,file);
        scene.Change("createAsset",JsonSerializer.SerializeToElement(new {type="modelVariant",path=file,id=a,rebind=true}),camera);
        var variant = scene.SceneModelSource(scene.Scene.Objects[a])!;
        db.Refresh();
        Require(variant != file && ModelImports.Read(db.Root,variant)==settings && ProjectFbx.Digest(file)==ProjectFbx.Digest(variant)
            && scene.Scene.Objects[b].AssetId==runtime.Id && scene.Scene.Objects[a].AssetId!=runtime.Id,
            "独立变体没有继承工程设置，或修改了其他实例。");
        scene.History(false);
        Require(scene.Scene.Objects[a].AssetId == runtime.Id && File.Exists(variant),"撤销变体链接丢失工程。");
        scene.History(true);
        Write(document,variant);
        Require(scene.RefreshLinkedAssets([variant],true).SequenceEqual([a]) &&
            scene.Scene.Objects[b].Meshes.Sum(m=>m.Indices.Length/3)==mesh.FaceCount, "变体修改影响了共享模型。");
        string level = Path.Combine(db.AssetRoot,"工程实例.cgs");
        SceneFile.Save(scene.Scene,level);
        var restored = SceneFile.Load(level,db.Root);
        Require(restored.Objects[a].Meshes.Sum(m=>m.Indices.Length/3)==mesh.FaceCount*2 &&
            restored.Objects[b].AssetId==runtime.Id && restored.Objects[a].Position==new Vector3(2,3,4),
            "保存或重新加载场景后模型变体丢失。");

        string Organize(string action,string folder,string name="") =>
            JsonSerializer.SerializeToElement(scene.OrganizeAsset(JsonSerializer.SerializeToElement(
                new { action,root=db.Root,path=file,folder,name,guid=source.Id }))).GetProperty("path").GetString()!;
        var copied = Organize("copy",db.AssetRoot);
        db.Refresh();
        Require(db.At(copied)?.Id != source.Id && ModelImports.Read(db.Root,copied)==settings &&
            ModelImports.Published(db,db.At(copied)!)==null, "资源树复制没有保留设置或错误共享运行时链接。");
        var directory = db.CreateFolder(db.AssetRoot,"移动后的模型");
        var moved = Organize("move",directory.Path);
        Require(scene.SceneModelSource(scene.Scene.Objects[b])==moved && ModelImports.Read(db.Root,moved)==settings,
            "移动源工程后编辑路径或设置丢失。");
        Write(document,moved);
        Require(scene.RefreshLinkedAssets([moved],true).SequenceEqual([b]),"移动后重导影响变体或没有更新源实例。");

        // Use the same two differently named, differently sized skeletons as
        // the Rig window tests. The open scene predates both runtime files.
        string hero = Path.Combine(db.AssetRoot,"原生目标.cgmodel");
        string input = Path.Combine(db.AssetRoot,"原生动作.cgmodel");
        var provider = document with { Mesh = ModelRigWindow.Character(true), Shapes = null, Modifiers = [] };
        Write(provider,input);
        Write(provider with { Mesh = ModelRigWindow.Character(false) },hero);
        db.Refresh();
        var from = new RigAsset(db.Root,input);
        var to = new RigAsset(db.Root,hero);
        var link = MotionLink.Reference(to,from,0,true,"",false,
            to.Rig.LegLength / from.Rig.LegLength,null,true);
        Require(link.Direct != null && link.TargetFile?.Id != link.Target.Id &&
            link.SourceFile?.Id != link.Source.Id && ModelInspection.Read(db.Root,hero).motionSource.Contains("原生动作.cgmodel"),
            "原生工程没有绑定对应的动作来源与运行时文件。");
        scene.Change("import",JsonSerializer.SerializeToElement(new {path=hero}),camera);
        Require(scene.Object.Get<AnimatorComponent>() is { MotionLibrary: { } library } &&
            library.Asset == link.Direct!.Asset && scene.Object.AssetId == link.TargetFile!.Id,
            "目标工程首次放置没有引用原生动作。");
        string cookedSource = link.SourceFile!.Resolve(db.Root);
        string oldDigest = ProjectFbx.Digest(cookedSource);
        provider.Mesh.Fps = provider.Mesh.Fps == 24 ? 30 : 24;
        Write(provider,input);
        Require(link.Refresh(db.Root,new HashSet<string>(StringComparer.OrdinalIgnoreCase){input}) &&
            ProjectFbx.Digest(cookedSource) != oldDigest, "原生动作变速后没有更新共享的运行时文件。");
        Console.WriteLine("PASS native cgmodel Rig source, target, direct reference and refresh");
    }
}
