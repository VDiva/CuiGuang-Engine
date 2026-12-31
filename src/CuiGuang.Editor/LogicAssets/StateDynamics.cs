using System.IO;
using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class LogicForm
{
    sealed partial class StateView
    {
        RigDynamics Rig=>Tracks.Dynamics??=new();
        static string MotionName(RigMotion mode)=>mode switch
        {
            RigMotion.Disabled=>"关闭",RigMotion.Extract=>"仅提取位移与旋转",
            RigMotion.Apply=>"驱动场景对象",_=>"沿用组件"
        };

        void DynamicsDetails(string tip)
        {
            var rig=State.Tracks?.Dynamics;
            Group("角色约束  ·  "+tip);
            Field("根运动",form.Pick(MotionName(rig?.Motion??RigMotion.Inherit),Enum.GetValues<RigMotion>(),
                MotionName,m=>Rig.Motion=m));
            bool chosen=rig?.MotionBone==tip;
            Field("根骨骼",Btn(chosen ? "清除指定" : "使用所选骨骼",rig?.MotionBone??"使用模型默认根骨骼",
                ()=>form.Change(()=>Rig.MotionBone=chosen ? "" : tip)));
            var tools=Row();
            void Option(string label,string help,Action click,bool enabled=true)
            {
                var add=Btn(label,help,()=>form.Change(click));
                add.IsEnabled=enabled;
                tools.Children.Add(add);
            }
            int foot=rig?.Feet.FindIndex(f=>f.Bone==tip)??-1;
            int goal=rig?.Goals.FindIndex(g=>g.Bone==tip)??-1;
            int spring=rig?.Springs.FindIndex(s=>s.Bone==tip)??-1;
            Option("＋贴地","脚骨需有两级父骨骼",()=>Rig.Feet.Add(new(tip)),foot<0 && model!.Animator.CanPin(tip));
            Option("＋全身 IK","用场景对象驱动整条骨骼链",()=>Rig.Goals.Add(new(tip,"目标")),goal<0);
            Option("＋弹簧","所选骨骼为摆动段的末端",()=>Rig.Springs.Add(new(tip)),
                spring<0 && bones.First(b=>b.Name==tip).Parent!=null);
            details.Children.Add(tools.Margin(8,3));
            if(foot>=0)
            {
                var list=rig!.Feet;
                Group("脚掌贴地",Tool("trash","移除贴地",()=>form.Change(()=>list.RemoveAt(foot))));
                Field("鞋底高度",form.Number(list[foot].FootHeight,v=>list[foot]=list[foot] with {FootHeight=v}));
                Field("探测距离",form.Number(list[foot].Probe,v=>list[foot]=list[foot] with {Probe=v}));
                Field("层掩码",form.Integer(list[foot].Layers,v=>list[foot]=list[foot] with {Layers=v}));
                Field("权重",form.Number(list[foot].Weight,v=>list[foot]=list[foot] with {Weight=v}));
            }
            if(goal>=0)
            {
                var list=rig!.Goals;
                Group("全身目标",Tool("trash","移除目标",()=>form.Change(()=>list.RemoveAt(goal))));
                Field("对象名称",form.Input(list[goal].Target,v=>list[goal]=list[goal] with {Target=v}));
                Field("父链深度",form.Integer(list[goal].ChainLength,v=>list[goal]=list[goal] with {ChainLength=v}));
                Field("迭代次数",form.Integer(rig.Iterations,v=>rig.Iterations=v));
                Field("权重",form.Number(list[goal].Weight,v=>list[goal]=list[goal] with {Weight=v}));
            }
            if(spring>=0)
            {
                var list=rig!.Springs;
                Group("弹簧骨骼",Tool("trash","移除弹簧",()=>form.Change(()=>list.RemoveAt(spring))));
                Field("刚度",form.Number(list[spring].Stiffness,v=>list[spring]=list[spring] with {Stiffness=v}));
                Field("阻尼",form.Number(list[spring].Damping,v=>list[spring]=list[spring] with {Damping=v}));
                Field("向下重力",form.Number(list[spring].Gravity,v=>list[spring]=list[spring] with {Gravity=v}));
                Field("最大摆角",form.Number(list[spring].MaxAngle,v=>list[spring]=list[spring] with {MaxAngle=v}));
                Field("碰撞半径",form.Number(list[spring].Radius,v=>list[spring]=list[spring] with {Radius=v}));
                Field("布料横排",form.Input(list[spring].ClothGroup,v=>list[spring]=list[spring] with {ClothGroup=v}));
                Note("头发按父到子顺序添加。裙摆或披风同一横排填同名分组，按添加顺序约束相邻骨骼间距。");
            }
            LibraryDetails(tip,rig);
            if(rig!=null) Note("贴地、场景目标、根运动与共享动作在运行游戏时生效。观察脚底位置时请给地面添加碰撞体。");
        }

        void LibraryDetails(string tip,RigDynamics? rig)
        {
            int state=MotionClip;
            int index=rig?.Library.FindIndex(r=>r.State==state)??-1;
            Group("共享动作  ·  状态 "+state);
            if(index<0) Field("重定向",Btn("绑定项目 GLB…","从项目的 Assets 目录选择带动画的 GLB",()=>
            {
                if (string.IsNullOrEmpty(form.DebugProjectRoot)) { form.hint.Text="请先打开要使用动作库的项目。"; return; }
                try
                {
                    string assets=Path.Combine(form.DebugProjectRoot,"Assets");
                    var picker=new Microsoft.Win32.OpenFileDialog {Filter="动画 GLB|*.glb",InitialDirectory=assets};
                    if(picker.ShowDialog()!=true) return;
                    var file=ProjectDatabase.Inside(assets,picker.FileName);
                    if(new FileInfo(file).Length>128*1024*1024) throw new InvalidDataException("动作库文件不能超过 128 MiB。");
                    var animator=new AnimatorComponent {Data=File.ReadAllBytes(file)};
                    if(animator.Clips.Length==0) throw new InvalidDataException("请选择含动画的 GLB。");
                    var address=Path.GetRelativePath(form.DebugProjectRoot,file).Replace('\\','/');
                    var meta=ProjectDatabase.Inside(assets,file+".meta");
                    if(File.Exists(meta))
                    {
                        using var json=System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(meta));
                        if(json.RootElement.TryGetProperty("Guid",out var value) &&
                            Guid.TryParse(value.GetString(),out var id) && id!=Guid.Empty) address=id.ToString("N");
                    }
                    form.Change(()=>Rig.Library.Add(new(state,address,0)));
                }
                catch(Exception e) { form.hint.Text=e.GetBaseException().Message; }
            }));
            else
            {
                var list=rig!.Library;
                Field("资源地址",Docked(null,Tool("trash","解绑动作",()=>form.Change(()=>list.RemoveAt(index))),
                    form.Input(list[index].Asset,v=>list[index]=list[index] with {Asset=v})));
                Field("来源序号",form.Integer(list[index].Clip,v=>list[index]=list[index] with {Clip=v}));
                Field("位移缩放",form.Number(list[index].TranslationScale,v=>list[index]=list[index] with {TranslationScale=v}));
                Field("混合权重",form.Number(list[index].Weight,v=>list[index]=list[index] with {Weight=v}));
            }
            if(rig?.Library.Count>0 || rig?.BoneMap.ContainsKey(tip)==true)
            {
                string from=rig!.BoneMap.GetValueOrDefault(tip)??"";
                Field("来源骨骼",form.Input(from,v=>
                {
                    if(v.Length==0) rig.BoneMap.Remove(tip);
                    else rig.BoneMap[tip]=v;
                }));
                Note("留空按同名骨骼匹配。映射适用于本控制器的全部共享动作，位移只从根骨骼提取。");
            }
        }
    }
}
