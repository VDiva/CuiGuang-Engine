using System.IO;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;

namespace CuiGuang.Editor;

partial class Studio
{
    // Invoke the same debounced scan as FileSystemWatcher on a disposable project.
    void CheckArtSync(string directory)
    {
        static void Require(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException(reason);
        }
        var db=CreateMaterialProject();
        var effectPath=Path.Combine(db.AssetRoot,"外部更新.cgfx");
        FxPresets.Create(0).Save(effectPath);
        db.Refresh();
        LoadProject(db);
        var mat=db.Items.Single(f=>f.Extension==".cgmat");
        var instance=db.Items.Single(f=>f.Extension==".cgmi");
        var effect=db.At(effectPath)!;
        var block=scene.Objects.Single(o=>o.MaterialId==mat.Id);
        var ball=World.Primitive("球体");scene.Objects.Add(ball);
        ApplyLinked(instance,ball);ApplyLinked(effect,block);
        OpenResourcePage(mat);
        var doc=activePage!;
        var first=doc.Page;
        var undoCount=past.Count;
        (MaterialAsset.Create() with {Roughness=.23f}).Save(mat.Path);
        SyncProject(false);
        Require(doc.Page!=first && doc==activePage && !doc.Page.Dirty(),"外部更新后保留原标签，替换未修改的编辑页");
        Require(block.Roughness==.23f && ball.Roughness==.23f && past.Count==undoCount+1,"同步材质和引用它的实例");
        SyncProject(false);
        Require(past.Count==undoCount+1,"重复通知不能产生重复撤销记录");
        Require(SaveDocument(doc),"保存材质");
        undoCount=past.Count;
        SyncProject(false);
        Require(past.Count==undoCount,"编辑器自身保存后不重复应用");
        var draft=doc.Page;
        ((GraphPanel)draft.Content).ReplaceGraph(GraphPanel.Patina());
        var before=block.Roughness;
        (MaterialAsset.Create() with {Roughness=.91f}).Save(mat.Path);
        SyncProject(false);
        Require(doc.Page==draft && draft.Dirty() && block.Roughness==before && past.Count==undoCount,"冲突时保留草稿和场景");
        new MaterialInstanceAsset{ParentId=mat.Id,Roughness=.47f}.Save(instance.Path);
        SyncProject(false);
        Require(ball.Roughness==.47f,"更新外部材质实例");
        OpenResourcePage(effect);
        var fx=activePage!;var fxPage=fx.Page;
        var initial=block.Get<ParticlesComponent>()!.Graph!;
        var graph=FxPresets.Create(2);graph.Seed=639;
        graph.Save(effect.Path);
        playing=true;
        try{SyncProject(false);}
        finally{playing=false;}
        Require(fx.Page==fxPage && block.Get<ParticlesComponent>()!.Graph==initial,"运行中不覆盖粒子");
        RetryArtChanges(null,EventArgs.Empty);
        Require(fx.Page!=fxPage && block.Get<ParticlesComponent>()!.Graph!.Seed==639,"停止后同步粒子及未修改文档");
        undoCount=past.Count;
        File.WriteAllText(effect.Path,"{");
        SyncProject(false);
        Require(past.Count==undoCount && block.Get<ParticlesComponent>()!.Graph!.Seed==639,"外部写入中断时保留场景");
        ClosePages(documents,false);
        var previous=loadedScene;
        try
        {
            loadedScene=null;
            FxPresets.Create(3).Save(effect.Path);SyncProject(false);
            Require(loadedScene==null && past.Count==undoCount,"尚未打开场景时不加载或修改场景");
        }
        finally {loadedScene=previous;}
        File.WriteAllText(Path.Combine(directory,"art-sync.txt"),"PASS");
    }
}
