using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.Win32;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    int wardrobeSlot,wardrobeTab,wardrobeMode,wardrobeBone=-1,wardrobePreset;
    bool wardrobeBody,wardrobePose;
    float wardrobeReach=.035f;
    string? wardrobeChoice,wardrobeWarning;
    ModelWardrobe? wardrobeDraft;
    sealed record Inspection(ModelDocument Model,long Version,string Item,int? Pose,WardrobeReport Report);
    Inspection? wardrobeInspection;
    (long Version,ModelDocument Mesh)? dressedCache;
    string CurrentSlot=>WardrobeBinding.Slots[wardrobeSlot];
    ModelWardrobe Outfit=>model.Wardrobe??ModelWardrobe.Empty;
    int? WardrobeFrame=>wardrobePose && model.Bones.Count>0 && model.Keys.Count>0?frame:null;

    void ResetWardrobe()
    {
        wardrobeDraft=null;wardrobeBody=wardrobePose=false;wardrobeChoice=null;
        wardrobeInspection=null;wardrobeWarning=null;dressedCache=null;
        wardrobeBone=-1;wardrobeSlot=wardrobePreset=wardrobeTab=0;
    }

    ModelDocument WardrobePreview()
    {
        wardrobeWarning=null;
        var source=model;
        bool animate=stage is Stage.Pose or Stage.Physics;
        bool cacheable=animate && view.ExpressionVertices==null;
        if(cacheable && dressedCache is {} cache && cache.Version==version)return cache.Mesh;
        if(animate && view.ExpressionVertices!=null)
            source=model.WardrobeSource(model.Wardrobe,view.ExpressionVertices);
        else if(!animate && (wardrobeDraft!=null || wardrobeBody))
        {
            var draft=wardrobeDraft??Outfit;
            source=model.WardrobeSource(wardrobeBody?draft with {Look=draft.Look with {Slots=[]}}:draft);
        }
        try
        {
            var displayed=source.ComposeWardrobe();
            if(animate)
            {
                view.ExpressionVertices=null;
                if(cacheable)dressedCache=(version,displayed);
                return displayed;
            }
            if(wardrobeInspection is {} test && test.Model==model && test.Version==version &&
                test.Pose==WardrobeFrame && source==model && !wardrobeBody && displayed.Materials.Count<ModelDocument.MaxMaterials)
            {
                int first=model.FaceCount;
                foreach(var s in Outfit.Look.Slots.Where(s=>s.Visible))
                {
                    if(s.Id==test.Item)
                    {
                        int slot=displayed.AddMaterial(new("穿模定位",new(1,.015f,.04f,1),DoubleSided:true));
                        foreach(int f in test.Report.Affected)displayed.FaceMaterials[first+f]=slot;
                        break;
                    }
                    first+=Outfit.Item(s.Id).FaceMaterials.Length;
                }
            }
            return displayed;
        }
        catch(Exception ex) when(ex is InvalidOperationException or InvalidDataException)
        {
            wardrobeWarning=ex.Message;
            return model;
        }
    }

    void WardrobePick(int face,bool extend)
    {
        if(face>=model.FaceCount)
        {
            int cursor=model.FaceCount;
            foreach(var s in Outfit.Look.Slots.Where(s=>s.Visible))
            {
                var item=Outfit.Item(s.Id);
                cursor+=item.FaceMaterials.Length;
                if(face>=cursor)continue;
                wardrobeSlot=Math.Max(0,Array.IndexOf(WardrobeBinding.Slots,item.Slot));
                wardrobeChoice=s.Id;
                wardrobeTab=0;wardrobeBone=-1;
                break;
            }
            view.ClearSelection();
            return;
        }
        if(!extend || face<0)view.Faces.Clear();
        else
        {
            if(view.Faces.Count==0 && view.Face>=0)view.Faces.UnionWith(WardrobeFaces());
            var group=view.PartMode?model.PartFaces(face):model.FaceGroup(face);
            if(view.Faces.Contains(face))view.Faces.ExceptWith(group);
            else view.Faces.UnionWith(group);
            face=view.Faces.FirstOrDefault(-1);
        }
        view.SelectFace(face);
    }

    int[] WardrobeFaces()
    {
        if(view.Faces.Count>0)return [..view.Faces.Where(f=>(uint)f<model.FaceCount)];
        if((uint)view.Face>=model.FaceCount)throw new InvalidOperationException("请先选择身体上的面或部件。");
        return view.PartMode?model.PartFaces(view.Face):model.FaceGroup(view.Face);
    }

    void ApplyOutfit(ModelWardrobe wardrobe,string title)
    {
        wardrobeInspection=null;
        wardrobeDraft=null;
        Edit(()=>model.Wardrobe=wardrobe,title);
    }

    void AddGarment(WardrobePiece item,int[]? hidden=null)
    {
        var updated=Outfit.Add(item);
        if(hidden!=null)updated=updated.Set(new(item.Id,Hidden:hidden,Stamp:model.WardrobeStamp()));
        wardrobeChoice=item.Id;wardrobeBody=false;wardrobeTab=0;
        view.ClearSelection();
        ApplyOutfit(updated,"已穿戴 "+item.Name+" · "+item.Binding);
    }

    void ImportGarment()
    {
        var dialog=new OpenFileDialog {Title="添加到「"+CurrentSlot+"」插槽",InitialDirectory=assets,
            Filter="衣物和配件|*.glb;*.gltf;*.fbx;*.obj;*.cgmodel"};
        if(dialog.ShowDialog(this)!=true)return;
        var file=dialog.FileName;
        _=BlockUi("正在读取并适配部件…",async()=>
        {
            var item=await Task.Run(()=>ReadGarment(file,CurrentSlot,(WardrobeMode)wardrobeMode,wardrobeBone));
            AddGarment(item);
        });
    }

    WardrobePiece ReadGarment(string file,string slot,WardrobeMode mode,int anchor)
    {
        var pathForRead=Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".fbx"=>ModelImports.Fbx(projectRoot,file),
            ".cgmodel"=>ModelImports.Native(projectRoot,file),
            _=>file
        };
        ModelDocument donor;
        try
        {
            donor=mode is WardrobeMode.Shared or WardrobeMode.SharedInPlace?
                ModelFiles.Load(pathForRead):ModelFiles.LoadStatic(pathForRead);
        }
        catch(ModelFeaturesException ex)
        {
            throw new InvalidOperationException(ex.Message+" 可改用「从身体传递权重」或刚性挂点。");
        }
        return WardrobeBinding.Bind(model,donor,Path.GetFileNameWithoutExtension(file),slot,mode,anchor);
    }

    void MakeGarment()
    {
        var faces=WardrobeFaces();
        AddGarment(WardrobeBinding.Shell(model,faces,CurrentSlot),faces);
    }

    void SelectOutfit(int tab)
    {
        wardrobeTab=tab;
        rightScroll.ScrollToTop();
        RefreshPanel();
    }

    void WardrobeChoice(StackPanel target,string[] labels,int index,Action<int> select)
    {
        var combo=new ComboBox
        {
            ItemsSource=labels,SelectedIndex=labels.Length==0?-1:Math.Clamp(index,0,labels.Length-1),
            Height=29,Margin=new(2),VerticalContentAlignment=VerticalAlignment.Center
        };
        combo.SelectionChanged+=(_,_)=>{if(combo.SelectedIndex>=0)Guard(()=>select(combo.SelectedIndex));};
        target.Children.Add(combo);
    }

    partial void WardrobePanel()
    {
        var closet=Outfit;
        var equipped=closet.Worn(CurrentSlot);
        var items=closet.Items.Where(i=>i.Slot==CurrentSlot).ToArray();
        var selected=items.FirstOrDefault(i=>i.Id==wardrobeChoice)??items.FirstOrDefault(i=>i.Id==equipped?.Id)??items.FirstOrDefault();
        var chosen=selected==null?null:closet.Look.Slots.FirstOrDefault(s=>s.Id==selected.Id);
        Section(actions,"角色  /  插槽");
        WardrobeChoice(actions,[..WardrobeBinding.Slots.Select(slot=>closet.Worn(slot) is {} s?
            slot+" · "+closet.Item(s.Id).Name:slot+" · 空")],wardrobeSlot,i=>
        {
            wardrobeSlot=i;wardrobeChoice=null;wardrobeBone=-1;
            SelectOutfit(0);
        });
        if(items.Length>0)
        {
            WardrobeChoice(actions,[..items.Select(i=>(i.Id==equipped?.Id?"✓ ":"")+i.Name)],
                Array.IndexOf(items,selected),i=>{wardrobeChoice=items[i].Id;SelectOutfit(0);});
            Duo(actions,Wrap(chosen?.Visible==true?"卸下":"穿戴",()=>
            {
                wardrobeBody=false;
                if(chosen?.Visible==true)ApplyOutfit(closet.Set(chosen with {Visible=false}),"已卸下 "+selected!.Name);
                else ApplyOutfit(closet.Equip(selected!.Id),"已穿戴 "+selected.Name);
            },chosen?.Visible==true),Wrap("移出衣橱",()=>ApplyOutfit(closet.Remove(selected!.Id),"已移出 "+selected.Name)));
        }
        else actions.Children.Add(Note("插槽暂无部件。可导入衣物，或选取身体表面制作贴体衣片。"));
        Section(actions,"添加部件");
        WardrobeChoice(actions,WardrobeBinding.Modes,wardrobeMode,i=>{wardrobeMode=i;RefreshPanel();});
        if(model.Bones.Count>0)
        {
            if((uint)wardrobeBone>=model.Bones.Count)wardrobeBone=WardrobeBinding.SuggestedBone(model,CurrentSlot);
            WardrobeChoice(actions,[..model.Bones.Select((b,i)=>$"挂点 {i} · {b.Name}")],wardrobeBone,i=>wardrobeBone=i);
        }
        else actions.Children.Add(Note("当前为静态网格。添加骨架后，请为已有部件重新传递权重。"));
        actions.Children.Add(Wrap("导入并穿戴…",ImportGarment,true));
        actions.Children.Add(Wrap("选区制作衣片",MakeGarment));
        Section(actions,"身体选区  /  Shift 多选");
        Duo(actions,Wrap("选面",()=>ChooseSelection(),!view.PartMode),Wrap("选部件",()=>ChooseSelection(parts:true),view.PartMode));
        actions.Children.Add(Wrap("选同材质的面",()=>
        {
            int id=model.FaceMaterials[WardrobeFaces()[0]];
            view.Faces.Clear();
            view.Faces.UnionWith(Enumerable.Range(0,model.FaceCount).Where(f=>model.FaceMaterials[f]==id));
            view.SelectFace(view.Faces.First());RefreshPanel();
        }));
        actions.Children.Add(Wrap(wardrobeBody?"返回穿戴预览":"只看身体",()=>{wardrobeBody=!wardrobeBody;Refresh();},wardrobeBody));
        Section(actions,"保存");
        Duo(actions,Wrap("存工程",()=>_=SaveProject()),Wrap("导出 GLB",()=>_=Save("glb",true)));
        actions.Children.Add(Note("工程保留衣橱和预设。导出模型仅保留当前穿搭，身体与衣物共用一套骨架。"));
        var tabs=new UniformGrid {Columns=4};
        string[] labels=["穿搭","体型","捏脸","检测"];
        for(int i=0;i<labels.Length;i++)
        {
            int tab=i;
            tabs.Children.Add(Wrap(labels[i],()=>SelectOutfit(tab),wardrobeTab==tab));
        }
        inspector.Children.Add(tabs);
        if(wardrobeWarning!=null)inspector.Children.Add(Note("预览已退回身体 · "+wardrobeWarning));
        if(wardrobeBody)inspector.Children.Add(Note("只看身体已开启。遮挡和衣物仍会按穿搭导出。"));
        if(wardrobeTab is 1 or 2)ShapeControls(closet);
        else if(wardrobeTab==3)FitControls(closet,equipped);
        else
        {
            PresetControls(closet);
            if(selected!=null)GarmentControls(closet,selected,chosen);
            else inspector.Children.Add(Note("左侧选择插槽后添加衣物。也可以直接调整体型和五官，点击已穿衣物快速切换插槽。"));
        }
    }
}
