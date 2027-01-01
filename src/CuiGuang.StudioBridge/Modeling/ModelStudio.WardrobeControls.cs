using System.Numerics;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CuiGuang.Editor;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    // Dragging is a transient preview. Only the final value goes into history.
    void OutfitSlider(string label,float value,float min,float max,Func<float,ModelWardrobe> change)
    {
        var target=model;
        var start=version;
        Slider? control=null;
        ModelWardrobe? pending=null;
        void FinishPreview()
        {
            if(pending==null || control?.IsMouseCaptureWithin==true)return;
            var next=pending;
            pending=null;
            if(wardrobeDraft==next)
            {
                wardrobeDraft=null;
                if(model==target && start==version)Guard(()=>ApplyOutfit(next,"已调整"+label));
            }
        }
        Range(inspector,label,value,min,max,x=>
        {
            if(model!=target || start!=version)return;
            wardrobeDraft=pending=change((float)x);
            Render();
            Dispatcher.BeginInvoke(DispatcherPriority.Input,FinishPreview);
        });
        control=(Slider)inspector.Children[^1];
        control.LostMouseCapture+=(_,_)=>Dispatcher.BeginInvoke(DispatcherPriority.Input,FinishPreview);
        control.PreviewMouseLeftButtonUp+=(_,_)=>Dispatcher.BeginInvoke(DispatcherPriority.Input,FinishPreview);
    }

    void PresetControls(ModelWardrobe closet)
    {
        Section(inspector,"外观预设");
        wardrobePreset=Math.Clamp(wardrobePreset,0,Math.Max(0,closet.Presets.Length-1));
        if(closet.Presets.Length>0)
        {
            var preset=closet.Presets[wardrobePreset];
            WardrobeChoice(inspector,[..closet.Presets.Select(p=>p.Name)],wardrobePreset,i=>{wardrobePreset=i;RefreshPanel();});
            Duo(inspector,Wrap("应用预设",()=>
            {
                wardrobeBody=false;
                wardrobeChoice=null;
                ApplyOutfit(closet with {Look=preset.Look},"已应用 "+preset.Name);
            }),Wrap("删除预设",()=>ApplyOutfit(closet with
                {Presets=[..closet.Presets.Where(p=>p.Name!=preset.Name)]},"已删除预设 "+preset.Name)));
        }
        var name=Field("穿搭 "+(closet.Presets.Length+1));
        name.MaxLength=64;
        inspector.Children.Add(name);
        Duo(inspector,Wrap("新建预设",()=>
        {
            if(closet.Presets.Any(p=>p.Name==name.Text.Trim()))throw new InvalidOperationException("已有同名预设。");
            var updated=closet.SavePreset(name.Text);
            wardrobePreset=updated.Presets.Length-1;
            ApplyOutfit(updated,"已保存预设 "+name.Text);
        }),Wrap("替换选中预设",()=>
        {
            if(closet.Presets.Length==0)throw new InvalidOperationException("请先新建预设。");
            var updated=closet.SavePreset(closet.Presets[wardrobePreset].Name);
            wardrobePreset=updated.Presets.Length-1;
            ApplyOutfit(updated,"已更新预设");
        }));
    }

    void GarmentControls(ModelWardrobe closet,WardrobePiece item,WardrobeWear? current)
    {
        Section(inspector,item.Slot+"  /  "+item.Name);
        inspector.Children.Add(Note($"{item.Binding}  ·  {item.Positions.Length:N0} 点  ·  {item.FaceMaterials.Length:N0} 面"));
        if(current is not {Visible:true})
        {
            inspector.Children.Add(Note("穿戴后可微调、染色、遮挡身体和检测穿模。"));
            return;
        }
        void Change(WardrobeWear next,string label)=>ApplyOutfit(closet.Set(next),label);
        void Rebind(int anchor)
        {
            _=BlockUi("正在调整绑定…",async()=>
            {
                var updated=await Task.Run(()=>WardrobeBinding.Rebind(model,item,anchor));
                ApplyOutfit(closet with {Items=[..closet.Items.Select(i=>i.Id==item.Id?updated:i)]},"已重新绑定 · "+updated.Binding);
            });
        }
        inspector.Children.Add(Wrap("身体遮挡与穿模检测",()=>SelectOutfit(3)));
        Duo(inspector,Wrap("传递权重",()=>Rebind(-1)),Wrap("改绑所选挂点",()=>
        {
            if((uint)wardrobeBone>=model.Bones.Count)throw new InvalidOperationException("请先选择左侧挂点骨骼。");
            Rebind(wardrobeBone);
        }));
        Duo(inspector,Wrap("染色…",()=>
        {
            var initial=current.Tint??item.Materials[0].BaseColor;
            WardrobeWear Tint(string value)=>current with {Tint=ModelMaterial.ParseColor(value) with {W=initial.W}};
            try
            {
                var color=ColorPicker.Pick(this,"#"+ModelMaterial.Hex(initial)[3..],false,value=>
                {
                    wardrobeDraft=closet.Set(Tint(value));
                    Render();
                });
                if(color!=null)Change(Tint(color),"已更换衣物颜色");
            }
            finally {wardrobeDraft=null;Render();}
        }),Wrap("恢复原色",()=>Change(current with {Tint=null},"已恢复部件原色")));
        OutfitSlider("整体缩放",current.Scale,.1f,3,x=>closet.Set(current with {Scale=x,Push=null}));
        OutfitSlider("法线间隙 · 身高比例",current.Gap,-.025f,.05f,x=>closet.Set(current with {Gap=x,Push=null}));
        VectorEditor("偏移",current.Move,v=>Change(current with {Move=v,Push=null},"已调整衣物偏移"));
        VectorEditor("旋转角度",current.Angles,v=>Change(current with {Angles=v,Push=null},"已调整衣物旋转"));
        inspector.Children.Add(Wrap("重置位置、大小和修正",()=>Change(current with
            {Move=default,Angles=default,Scale=1,Gap=0,Push=null},"已重置穿戴调整")));
    }

    void ShapeControls(ModelWardrobe closet)
    {
        var s=closet.Look.Shape;
        ModelWardrobe Change(WardrobeShape shape)=>closet with {Look=closet.Look with {Shape=shape}};
        void Morph(string name,float initial,Func<float,WardrobeShape> assign)=>
            OutfitSlider(name,initial,-1,1,x=>Change(assign(x)));
        if(wardrobeTab==1)
        {
            Section(inspector,"身体比例");
            Morph("身高",s.Height,x=>s with {Height=x});
            Morph("腿长",s.Legs,x=>s with {Legs=x});
            Morph("肩宽",s.Shoulders,x=>s with {Shoulders=x});
            Morph("胸围",s.Chest,x=>s with {Chest=x});
            Morph("腰围",s.Waist,x=>s with {Waist=x});
            Morph("胯宽",s.Hips,x=>s with {Hips=x});
            Morph("头部大小",s.Head,x=>s with {Head=x});
            inspector.Children.Add(Wrap("重置体型",()=>ApplyOutfit(Change(s with
                {Height=0,Legs=0,Shoulders=0,Chest=0,Waist=0,Hips=0,Head=0}),"已重置体型")));
            inspector.Children.Add(Note("按站姿比例适配身体、骨架和穿戴部件。改动后建议到检测页复查动作中的穿模。"));
        }
        else
        {
            Section(inspector,"面部区域");
            Duo(inspector,Wrap("正面 +Z",()=>ApplyOutfit(Change(s with {Back=false}),"已设置正面"),!s.Back),
                Wrap("正面 −Z",()=>ApplyOutfit(Change(s with {Back=true}),"已设置正面"),s.Back));
            OutfitSlider("下巴高度 · 身高比例",s.FaceBase,0,.96f,x=>Change(s with {FaceBase=x}));
            Morph("脸宽",s.Width,x=>s with {Width=x});
            Morph("下颌宽度",s.Jaw,x=>s with {Jaw=x});
            Morph("眼距",s.Eyes,x=>s with {Eyes=x});
            Morph("眼部大小",s.EyeSize,x=>s with {EyeSize=x});
            Morph("鼻梁高度",s.Nose,x=>s with {Nose=x});
            Morph("嘴宽",s.Mouth,x=>s with {Mouth=x});
            Morph("下巴长度",s.Chin,x=>s with {Chin=x});
            inspector.Children.Add(Wrap("重置面部",()=>ApplyOutfit(Change(s with
                {Width=0,Jaw=0,Eyes=0,EyeSize=0,Nose=0,Mouth=0,Chin=0,FaceBase=.8f,Back=false}),"已重置面部")));
            inspector.Children.Add(Note("先调正面与下巴高度。仅头部模型可设 0。五官使用局部顶点变形，粗网格请先细分。"));
        }
        inspector.Children.Add(Wrap("返回穿搭与预设",()=>SelectOutfit(0)));
    }

    void FitControls(ModelWardrobe closet,WardrobeWear? equipped)
    {
        if(equipped==null)
        {
            inspector.Children.Add(Note("此插槽未穿戴衣物。请先选择一个有衣物的插槽。"));
            return;
        }
        var item=closet.Item(equipped.Id);
        Section(inspector,"检查  /  "+item.Name);
        if(model.Bones.Count>0 && model.Keys.Count>0)
        {
            Duo(inspector,Wrap("静止姿势",()=>{wardrobePose=false;wardrobeInspection=null;Refresh();},!wardrobePose),
                Wrap("当前动作",()=>{wardrobePose=true;wardrobeInspection=null;Refresh();},wardrobePose));
            if(wardrobePose)
            {
                Range(inspector,CurrentAction.Name+" · 帧",frame,0,CurrentAction.EndFrame,v=>
                {
                    frame=(int)Math.Round(v);
                    wardrobeInspection=null;
                    Render();
                });
            }
        }
        inspector.Children.Add(Wrap("检测穿模并标红",()=>_=BlockUi("正在检查衣物和完整身体…",async()=>
        {
            int? pose=WardrobeFrame;
            var report=await Task.Run(()=>WardrobeReport.Measure(model,equipped,pose));
            wardrobeInspection=new(model,version,equipped.Id,pose,report);
            wardrobeBody=false;
            Refresh();
            Tell($"穿入 {report.Penetrating:N0} 点  ·  相交 {report.Crossed.Length:N0} 面");
        }),true));
        if(wardrobeInspection is {} test && test.Model==model && test.Item==item.Id && test.Version==version && test.Pose==WardrobeFrame)
        {
            var r=test.Report;
            inspector.Children.Add(Note($"穿入 {r.Penetrating:N0} 个顶点，交叉 {r.Crossed.Length:N0} 面，最大估算深度 {r.Depth:0.####}。"));
            Duo(inspector,Wrap("清除标记",()=>{wardrobeInspection=null;Refresh();}),
                Wrap("向外修正",()=>
                {
                    if(test.Pose!=null)throw new InvalidOperationException("请在静止姿势下检测并修正。");
                    if(r.Penetrating==0)throw new InvalidOperationException("没有可推出的顶点。交叉面可通过间隙或遮挡调整。");
                    ApplyOutfit(closet.Set(equipped with {Push=r.Push}),"已沿身体法线推出穿入点，请复查");
                }));
        }
        if(equipped.Push!=null)
            inspector.Children.Add(Wrap("撤去向外修正",()=>ApplyOutfit(closet.Set(equipped with {Push=null}),"已移除修正")));
        inspector.Children.Add(Note("检测完整身体与当前衣物。红色标出穿入或交叉的面。单帧估算要求身体法线朝外。"));
        Section(inspector,$"身体遮挡  /  {equipped.Hidden?.Length??0:N0} 面");
        void SetMask(int[] faces)
        {
            wardrobeBody=false;
            view.ClearSelection();
            ApplyOutfit(closet.Set(equipped with {Hidden=faces,Stamp=model.WardrobeStamp()}),$"已遮挡 {faces.Length:N0} 面");
        }
        void ModifyMask(bool add)
        {
            var faces=WardrobeFaces();
            if(equipped.Hidden is {Length:>0} && equipped.Stamp!=model.WardrobeStamp())
                throw new InvalidOperationException("身体拓扑已改变，请先清除遮挡。");
            int[] old=equipped.Hidden??[];
            SetMask(add?[..old.Union(faces)]:[..old.Except(faces)]);
        }
        Duo(inspector,Wrap("遮挡选区",()=>ModifyMask(true)),Wrap("恢复选区",()=>ModifyMask(false)));
        Range(inspector,"自动遮挡距离 · 身高比例",wardrobeReach,.003,.12,x=>wardrobeReach=(float)x);
        Duo(inspector,Wrap("自动重建",()=>_=BlockUi("正在估算衣物覆盖范围…",async()=>
        {
            var faces=await Task.Run(()=>WardrobeReport.Covered(model,equipped,wardrobeReach));
            SetMask(faces);
        })),Wrap("清除遮挡",()=>SetMask([])));
        inspector.Children.Add(Note("自动重建会替换原有遮挡。可在左侧切换「只看身体」，按 Shift 多选以手动增减。卸下衣物后身体自动恢复。"));
    }
}
