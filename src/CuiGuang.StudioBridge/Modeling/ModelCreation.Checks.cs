using System.Numerics;
using System.Text.Json;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    static void VerifyCreation(bool ok,string test)
    {
        if(!ok)throw new InvalidDataException("模型创作检查失败 "+test);
        Console.WriteLine("PASS "+test);
    }
    static void CheckCreation(string folder)
    {
        var box=new ModelDocument();box.AddPrimitive("cube",default);
        var cc=ModelMeshExchange.Run(box,[new("catmull",1)]);
        VerifyCreation(cc.Vertices.Count==26 && cc.Quads.Count==24 && cc.Quads.All(q=>q.Valid(cc)) &&
            Vector3.Distance(cc.Vertices[0],new(-5f/9))<1e-5 && box.Vertices.Count==8,"Catmull-Clark cube, closed topology and source isolation");
        var deformed=ModelMeshExchange.Run(cc,[new("twist",35),new("bend",28),new("taper",-.2f),new("lattice",.35f,16)]);
        VerifyCreation(deformed.Vertices.Zip(cc.Vertices).Any(x=>x.First!=x.Second),"bend, taper, twist and lattice modifier chain");
        var split=box.Clone();new HalfEdges(split,true).Knife(4,6);
        VerifyCreation(split.Quads.Count==5 && split.Polygons.Count==2,"knife creates two independently selectable triangles");
        new HalfEdges(split).Dissolve((4,6));
        VerifyCreation(split.Quads.Count==6 && split.Polygons.Count==0,"dissolve reconstructs quad");
        var patch=box.Clone();patch.DeleteFaces([0,1]);new HalfEdges(patch,true).Close([],false);
        VerifyCreation(new HalfEdges(patch).Sides.All(s=>s.Twin>=0) && patch.FaceCount==12,"oriented cap fills open boundary");
        var tube=box.Clone();tube.DeleteFaces(Enumerable.Range(4,8).ToArray());new HalfEdges(tube,true).Close([],true);
        VerifyCreation(new HalfEdges(tube).Sides.All(s=>s.Twin>=0),"bridge orients and connects boundary loops");
        var concave=new ModelDocument{Vertices=[new(0,0,0),new(2,0,0),new(2,2,0),new(1,1,0),new(0,2,0)],
            UV=Enumerable.Repeat(Vector2.Zero,5).ToList(),Weights=Enumerable.Repeat(ModelWeight.Rigid(0),5).ToList()};
        var h=new HalfEdges(concave);h.Faces.Add(new([0,1,2,3,4],0));h.Write();concave.Validate();
        VerifyCreation(concave.FaceCount==3 && concave.FaceGroup(1).Length==3 && concave.HiddenDiagonals().Count==2,"concave polygon ear clipping and hidden diagonals");
        var low=new ModelDocument();low.TraceQuads(box,[(new(-.5f,0,1),Vector3.UnitZ),(new(0,0,1),Vector3.UnitZ),(new(.5f,0,1),Vector3.UnitZ)],.3f);
        low.Validate();
        VerifyCreation(low.Quads.Count==2 && low.Vertices.All(v=>Math.Abs(v.Z-1)<.00001),"guided quad retopology hits high surface");
        var curve=box.Clone();curve.RepeatPath([0,1],[Vector3.Zero,Vector3.UnitX]);curve.Validate();
        VerifyCreation(curve.FaceCount==16,"path copies preserve triangle slots");
        foreach(string type in GeoNode.Types.Skip(2).Where(t=>t!="碰撞体"))
        {
            var graph=GeoNode.Preset(type,5,bend:1);
            var doc=GeoNode.Generate(graph);
            VerifyCreation(doc.FaceCount>0 && doc.Indices.SequenceEqual(GeoNode.Generate(graph).Indices),"deterministic node generation · "+type);
        }
        var road=CreativeTools.Recipe(box,"生成道路 长16 宽4 弯2，四边面");
        var collision=GeoNode.Generate(road.Graph,true);
        VerifyCreation(collision.FaceCount==96 && road.FaceCount>collision.FaceCount && box.Graph.Length==0,"road branches share path and collision output stays separate");
        var bad=box.Clone();bad.Indices.AddRange([4,5,6,1,1,1]);bad.FaceMaterials.AddRange([0,0]);
        VerifyCreation(CreativeTools.Recipe(bad,"修复").FaceCount==12 && bad.FaceCount==14,"repair dry run leaves input untouched");
        var actor=Demo();actor.Clips[0].Name="Idle";
        foreach(string key in new[]{"Walk","Run","Jump","Attack"}){var action=actor.Clips[0].Clone();action.Name=key;actor.Clips.Add(action);}
        var controller=CreativeTools.Controller(actor);
        VerifyCreation(controller.JumpClip==3 && controller.MovingClip==1 && controller.Transitions.Count==8,"idle/walk/run and trigger controller synthesis");
        var bitmap=new byte[32*32*4];for(int i=0;i<bitmap.Length;i+=4)if(i/4%32 is >=6 and <=24)bitmap[i+3]=255;
        var silhouette=CreativeTools.Silhouette(ModelTexture.Encode(new("shape",32,32,bitmap))!);
        VerifyCreation(silhouette.Quads.Count>30 && new HalfEdges(silhouette).Sides.All(s=>s.Twin>=0),"silhouette generates closed volume");
        var mat=box.Materials[0];var paint=SurfacePaint.Start(mat).Add() with{Resolution=1024,Tiles=true};
        paint=paint.Change(0,paint.Layers[0] with{Dabs=[new(new(.5f,.5f),.1f,1,5,Vector3.UnitX,1),new(new(1.5f,.5f),.1f,1,0,Vector3.UnitY,1)]});
        var painted=paint.Render(mat);var second=paint.Render(mat,1002);
        var c=Core.ImageDecoder.Decode(painted.Albedo!.Data,out int width,out _)!;
        var c2=Core.ImageDecoder.Decode(second.Albedo!.Data,out _,out _)!;
        int mid=(512*width+512)*4;
        VerifyCreation(width==1024 && c[mid+2]==255 && c2[mid+1]==255 && painted.Normal!=null && painted.MetallicRoughness!=null,
            "1K PBR brush, independent UDIM tiles and detail normals");
        concave.Graph=road.Graph;concave.Materials[0]=painted;concave.Brushes.Add(new("text",0,"#FFFFFF",64,1,1,.1f,.8f,.4f,TextBrush("印")));
        concave.UvSets.Add(new("UV 2",[..concave.UV]));concave.AssignTile([0,1,2,3,4],1013);concave.SwitchUV(0);
        if(Environment.GetEnvironmentVariable("CUIGUANG_CHECK_8K")=="1")
        {
            var full=(paint with{Resolution=8192}).Render(mat,1002);
            var decoded=Core.ImageDecoder.Decode(full.Albedo!.Data,out int size,out int height,8192);
            VerifyCreation(size==8192 && height==8192 && decoded![(4096*8192+4096)*4+1]==255,"8K UDIM tile full resolution and center texel");
        }
        var file=Path.Combine(folder,"创作工程.cgmodel");
        var saved=new ModelProject(1,concave,[new("lattice",.5f,16)],null,null,0,6,0,default,3,0,0,true,true,true,[]);
        saved.Write(file,File.GetLastWriteTimeUtc(file));
        var restored=ModelProject.Read(file).Mesh;
        VerifyCreation(restored.Graph.Length==6 && restored.Polygons.Single().Loop.Length==5 && restored.UvSets[0].Coordinates[0]==new Vector2(2,1) &&
            restored.Materials[0].Paint is {Tiles:true,Resolution:1024} && restored.Brushes.Single().Stamp!=null,"native round trip for graph, n-gon, UV sets, stamps and PBR layers");
    }
    void CheckCreationPanels(Action<string> image)
    {
        ResetDocument();view.CheckBrushCompute();
        VerifyCreation(true,"Direct3D compute brush pixel readback");
        var original=model;long oldVersion=version;
        ExecuteModelMcp("model_recipe",JsonSerializer.SerializeToElement(new{command="生成桥梁 弯2"}),0);
        VerifyCreation(model==original && version==oldVersion,"model_recipe preview has no history side effects");
        ExecuteModelMcp("model_recipe",JsonSerializer.SerializeToElement(new{command="生成桥梁 弯2",apply=true,ifVersion=version}),0);
        Page(6);image("geometry-nodes");Page(5);image("surface-tools");Page(7);image("assistant-tools");
        History(false);VerifyCreation(model.FaceCount==12,"undo generated bridge in one action");
        SetStage(Stage.Material);painting=true;paintChannel=5;Refresh();image("pbr-brush");
        painting=false;paintChannel=0;
    }
}
