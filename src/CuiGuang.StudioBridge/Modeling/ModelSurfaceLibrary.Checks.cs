using System.Numerics;
using System.Windows.Media.Imaging;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    void CheckSurfaceLibrary(string folder,Action<string> image,Action<Task> complete)
    {
        static void Require(bool ok,string test)
        {
            if(!ok)throw new InvalidDataException("材质库检查失败 "+test);
            Console.WriteLine("PASS "+test);
        }
        static void Save(BitmapSource bitmap,string file)
        {
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream=File.Create(file);
            png.Save(stream);
        }
        var all=ModelSurfaceLibrary.All;
        image("surface-library");
        Require(model.Materials.Count==all.Length && model.Parts().Length==all.Length &&
            all.Length==ModelSurfaceLibrary.Rows*ModelSurfaceLibrary.Columns &&
            all.Select(p=>p.Id).Distinct().Count()==all.Length &&
            model.Materials.Select(m=>m.Name).SequenceEqual(all.Select(p=>p.Name)) &&
            view.EngineBitmap!=null && view.RenderError==null,"material library gallery, one slot and part per sample");
        Save(view.GalleryAtlas(320),Path.Combine(folder,"gallery.png"));
        Save(view.GalleryAtlas(128),Path.Combine(folder,"SurfaceSamples.png"));
        string library=Directory.CreateDirectory(Path.Combine(folder,"材质库")).FullName;
        foreach(var m in model.Materials)
        {
            var path=Path.Combine(library,m.Name+".cgmat");
            m.ToAsset().Save(path);
            var copy=ModelMaterial.FromAsset(path,null);
            if(copy.Finish!=m.Finish || (copy.Normal==null)!=(m.Normal==null) ||
                (copy.MetallicRoughness==null)!=(m.MetallicRoughness==null))
                throw new InvalidDataException("材质资源回读失败 "+m.Name);
        }
        Require(model.Materials.Count(m=>m.Normal!=null && m.Occlusion!=null && m.Albedo!=null &&
            m.MetallicRoughness!=null)==15,"PBR maps and individual reusable cgmat assets");
        var project=Path.Combine(folder,"材质样本.cgmodel");
        ProjectSnapshot().Write(project,File.GetLastWriteTimeUtc(project));
        var glb=Path.Combine(folder,"材质样本.glb");
        WriteChecked(model,glb,File.GetLastWriteTimeUtc(glb));
        var loaded=ModelFiles.Load(glb);
        Require(loaded.Materials.Select(m=>m.Finish).SequenceEqual(model.Materials.Select(m=>m.Finish))
            && loaded.FaceMaterials.SequenceEqual(model.FaceMaterials) &&
            ModelProject.Read(project).Mesh.Materials.Select(m=>m.Name).SequenceEqual(all.Select(p=>p.Name)),
            "gallery GLB and cgmodel retain material assignments and finish settings");
        var old=CurrentMaterial;
        complete(SetPreset(all.Single(p=>p.Id==ModelSurfaceLibrary.Kind.Hammered)));
        var next=CurrentMaterial;
        Require(next.Normal!=old.Normal && next.Name==old.Name && next.Metallic>.5f,"apply preset to current slot");
        var changed=next.WithTiling(new(2,3)).WithFinish(next.Finish with {Wetness=.68f,Snow=.15f});
        ChangeMaterial(changed.WithNormalScale(1.6f));
        var slot=CurrentMaterial.ToAsset().Slots[0];
        Require(slot.Tiling==new Vector2(2,3) && slot.Finish?.Wetness==.68f && slot.NormalStrength==1.6f &&
            next.ToAsset().Slots[0].Tiling==Vector2.One,"independent surface controls and immutable history");
        finishOpen=true;
        RefreshPanel();
        rightScroll.ScrollToVerticalOffset(320);
        image("surface-controls");
        finishOpen=false;
        var box=new ModelDocument();
        box.AddPrimitive("cube",default);
        box.Materials[0]=CurrentMaterial;
        string test=Path.Combine(folder,"贴图平铺.glb");
        ModelFiles.Save(box,test);
        var material=SharpGLTF.Schema2.ModelRoot.Load(test).LogicalMaterials[0];
        Require(material.FindChannel("Normal")?.TextureTransform?.Scale==new Vector2(2,3) &&
            ModelFiles.Load(test).Materials[0].ToAsset().Slots[0].Tiling==new Vector2(2,3),
            "KHR_texture_transform and embedded surface tiling in GLB");
        History(false);History(false);
        libraryOpen=false;
        Require(CurrentMaterial==old && !Modified,"undo surface and preset changes");
        var paint=SurfacePaint.Start(old).Add();
        paint=paint.Change(0,paint.Layers[0] with { Dabs=[new(new(.5f,.5f),.04f,1,0,Vector3.UnitY,1)] });
        var layered=ModelSurfaceLibrary.Apply(all[3],paint.Render(old),true);
        var recast=layered.Paint!.Render(layered);
        Require(layered.Paint.Tint==old.BaseColor && recast.Albedo!.Data.SequenceEqual(layered.Albedo!.Data) &&
            layered.Paint.Layers==paint.Layers && recast.Normal==layered.Normal,"preserve dye and paint layers after preset and repaint");
    }
}
