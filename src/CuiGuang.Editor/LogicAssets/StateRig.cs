using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class LogicForm
{
    sealed partial class StateView
    {
        readonly Image rigInk = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
        DrawingImage? nextRig;
        Matrix4x4 rigTransform, nextTransform;
        readonly record struct Grip(int Index,bool Pole,Point Screen,float Z);
        List<Grip> handles=[], nextHandles=[];
        (string Name,string? Parent)[] bones=[];
        string? focusBone;
        bool skeleton, paths, inPlace;
        Vector3 originalPosition;
        Vector3[] route=[], footRoute=[];
        (int Clip,string? Bone) cachedRoute=(-1,null);

        void AttachRig(StateActor actor)
        {
            originalPosition=actor.Actor.Position;
            bones=actor.Animator.BoneHierarchy().ToArray();
            focusBone=State.Tracks?.Pins.FirstOrDefault(p=>actor.Animator.BoneNames.Contains(p.Bone))?.Bone ??
                bones.FirstOrDefault(b=>actor.Animator.CanPin(b.Name)).Name ?? bones.FirstOrDefault().Name;
            cachedRoute=(-1,null);
            handles=[]; nextHandles=[];
            nextRig=null; rigInk.Source=null;
        }

        void PositionModel()
        {
            if (model==null) return;
            var actor=model.Actor;
            actor.Position=originalPosition;
            if (!paths && !inPlace) return;
            if (cachedRoute!=(displayed,focusBone))
            {
                cachedRoute=(displayed,focusBone);
                route=model.Animator.Trajectory(displayed,null);
                footRoute=focusBone==null ? [] : model.Animator.Trajectory(displayed,focusBone);
            }
            if (inPlace && route.Length>0)
                actor.Position+=(route[0]-model.Animator.RootPosition())*actor.Scale;
        }

        // The bitmap is delivered asynchronously. Keep one matching overlay and
        // pick transform per submitted pose instead of drawing the next pose on it.
        void SnapshotRig(RenderFrame frame)
        {
            nextRig=null;
            nextHandles=[];
            if (model == null || !skeleton && !paths) return;
            double w=screen.ActualWidth, h=screen.ActualHeight;
            nextTransform=model.Actor.World*frame.View*frame.Projection;
            var drawing=new DrawingGroup();
            drawing.ClipGeometry = new RectangleGeometry(new Rect(0,0,w,h));
            using (var dc=drawing.Open())
            {
                dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,w,h));
                Point? Project(Vector3 p, out float depth)
                {
                    var v=Vector4.Transform(new Vector4(p,1),nextTransform);
                    depth=v.Z/v.W;
                    if (!(v.W>.001f && depth is >=0 and <=1 && float.IsFinite(v.X) && float.IsFinite(v.Y))) return null;
                    return new Point((v.X/v.W+1)*w*.5,(1-v.Y/v.W)*h*.5);
                }
                void Path(Vector3[] samples,string color)
                {
                    Point? last=null;
                    var stroke=new Pen(B(color),1.8);
                    for(int i=0;i<samples.Length;++i)
                    {
                        var p=Project(samples[i],out _);
                        if(p is Point b)
                        {
                            if(last is Point a) dc.DrawLine(stroke,a,b);
                            if(i%8==0) dc.DrawEllipse(stroke.Brush,null,b,2.3,2.3);
                        }
                        last=p;
                    }
                }
                if(paths)
                {
                    Path(route,Gold);
                    Path(footRoute,"#63E5AB");
                }
                if (skeleton)
                {
                    var animator=model.Animator;
                    var joints=new Dictionary<string,Point>();
                    var pen=new Pen(B("#8BCFFF"),1.65);
                    var selectedPen=new Pen(B(Gold),2.6);
                    var rim=new Pen(B("#BB091823"),1.1);
                    foreach(var (name,parent) in bones)
                    {
                        if(!animator.TryGetBoneLocalMatrix(name,out var transform) ||
                            Project(transform.Translation,out _) is not Point p) continue;
                        joints[name]=p;
                        bool hot=name==focusBone;
                        if (parent!=null && joints.TryGetValue(parent,out var a)) dc.DrawLine(hot?selectedPen:pen,a,p);
                        dc.DrawEllipse(hot?selectedPen.Brush:pen.Brush,rim,p,hot?4:2.4,hot?4:2.4);
                    }
                    if(animator.Tracks is {} tracks)
                    {
                        for (int i=0; i<tracks.Pins.Count; i++)
                        {
                            var pin=tracks.Pins[i];
                            if(!joints.TryGetValue(pin.Bone,out var joint)) continue;
                            foreach(bool pole in new[]{true,false})
                            {
                                var point=(pole?pin.Pole:pin.Target).Position();
                                if(Project(point,out float depth) is not Point at) continue;
                                var stroke=new Pen(B(pole?Violet:"#54EABF"),2);
                                dc.DrawLine(new Pen(stroke.Brush,1){ DashStyle=DashStyles.Dot },joint,at);
                                dc.DrawEllipse(B("#99151D29"),stroke,at,7,7);
                                dc.DrawEllipse(stroke.Brush,null,at,2,2);
                                nextHandles.Add(new(i,pole,at,depth));
                            }
                        }
                    }
                }
            }
            drawing.Freeze();
            nextRig=new DrawingImage(drawing);
        }

        void BindRig()
        {
            Grip? drag=null;
            BonePin? before=null;
            Matrix4x4 inverse=default;
            System.Windows.Vector delta=default;
            monitor.PreviewMouseLeftButtonDown+=(_,e)=>
            {
                if(!skeleton || model==null || State.Tracks is not {} tracks) return;
                var cursor=e.GetPosition(screen);
                for(int i=handles.Count-1;i>=0;--i)
                {
                    var grip=handles[i];
                    if((grip.Screen-cursor).Length>10 || grip.Index>=tracks.Pins.Count ||
                        !Matrix4x4.Invert(rigTransform,out inverse)) continue;
                    before=tracks.Pins[grip.Index];
                    drag=grip;
                    delta=grip.Screen-cursor;
                    running=false;
                    Playback();
                    monitor.CaptureMouse();
                    e.Handled=true;
                    break;
                }
            };
            monitor.PreviewMouseMove+=(_,e)=>
            {
                if (drag is not {} g || model?.Animator.Tracks is not {} tracks || before==null || g.Index>=tracks.Pins.Count) return;
                e.Handled=true;
                var p=e.GetPosition(screen)+delta;
                var h=Vector4.Transform(new Vector4((float)(2*p.X/screen.ActualWidth-1),
                    (float)(1-2*p.Y/screen.ActualHeight),g.Z,1),inverse);
                var v=new Vector3(h.X,h.Y,h.Z)/h.W;
                if (!float.IsFinite(v.LengthSquared())) return;
                tracks.Pins[g.Index]=g.Pole ? before with {Pole=new(v)} : before with {Target=new(v)};
                model.Animator.Update(model.Actor,0);
                UpdateFrame();
            };
            monitor.PreviewMouseLeftButtonUp+=(_,e)=>
            {
                if(drag is not {} g) return;
                e.Handled=true;
                drag=null;
                monitor.ReleaseMouseCapture();
                if (model?.Animator.Tracks is not {} preview || State.Tracks is not {} tracks ||
                    g.Index>=tracks.Pins.Count || g.Index>=preview.Pins.Count || tracks.Pins[g.Index]!=before) return;
                var after=preview.Pins[g.Index];
                if (after!=before) form.Change(()=>tracks.Pins[g.Index]=after);
            };
            monitor.LostMouseCapture+=(_,_)=>{
                if(drag==null) return;
                drag=null;
                SyncModel();
            };
        }

        void RigDetails()
        {
            Group("骨骼显示与轨迹");
            Button Toggle(string name,bool on,Action<bool> set)
            {
                var btn=Btn(name,name,()=>{ set(!on); ShowDetails(); UpdateFrame(); });
                Highlight(btn,on);
                return btn;
            }
            details.Children.Add(Row(Toggle("骨骼",skeleton,b=>skeleton=b),Toggle("轨迹",paths,b=>paths=b),
                Toggle("原地预览",inPlace,b=>inPlace=b)).Margin(8,3));
            Note("金色为根运动轨迹，绿色为所选骨骼原始轨迹。原地预览只改变本页模型位置。");
            if (model==null || bones.Length==0) { Note("请先载入含命名骨骼的模型。"); return; }
            var tree=new TreeView { Background=B("#191919"), BorderThickness=new Thickness(0), MaxHeight=194, MinHeight=44 };
            tree.Resources[SystemColors.HighlightBrushKey]=B("#244C6B");
            tree.Resources[SystemColors.InactiveSelectionHighlightBrushKey]=B("#244C6B");
            var items=new Dictionary<string,TreeViewItem>();
            foreach(var (name,parent) in bones)
            {
                var item=new TreeViewItem {Header=Text(name,name==focusBone?Gold:Fg,12), Tag=name,
                    Background=B("#191919"), Foreground=B(Fg), IsExpanded=true};
                items.Add(name,item);
                (parent==null?tree.Items:items[parent].Items).Add(item);
            }
            // Subscribe after the tree is fully populated. A child selection
            // bubbles through its ancestors and must not rebuild the inspector.
            if (focusBone!=null && items.TryGetValue(focusBone,out var current))
            {
                current.IsSelected=true;
                current.Loaded+=(_,_)=>current.BringIntoView();
            }
            tree.SelectedItemChanged+=(_,e)=>
            {
                if (e.NewValue is not TreeViewItem {Tag:string name} || name==focusBone || !details.Children.Contains(tree)) return;
                focusBone=name;
                skeleton=true;
                ShowDetails();
                UpdateFrame();
            };
            details.Children.Add(tree.Margin(10,2));
            if(focusBone==null) return;
            string tip=focusBone;
            DynamicsDetails(tip);
            var pins=State.Tracks?.Pins;
            int k=pins?.FindIndex(p=>p.Bone==tip) ?? -1;
            if (k<0)
            {
                bool ok=model.Animator.CanPin(tip);
                var add=Btn("添加 IK 目标","为选中骨骼添加双骨 IK",()=>
                {
                    if (!model.Animator.TryGetBoneLocalMatrix(tip,out var pose)) return;
                    Vector3 target=pose.Translation;
                    string? parent=bones.First(b=>b.Name==tip).Parent;
                    Vector3 pivot=parent!=null && model.Animator.TryGetBoneLocalMatrix(parent,out var m)?m.Translation:target;
                    var pole=pivot+new Vector3(.15f,0,.3f)/model.Actor.Scale.X;
                    skeleton=true;
                    form.Change(()=>Tracks.Pins.Add(new(tip,new(target),new(pole))));
                });
                add.IsEnabled=ok;
                Field("末端骨骼",add);
                if (!ok) Note("目标骨骼需要两级父骨骼。");
                return;
            }
            var pin=pins![k];
            Group("双骨 IK  ·  "+tip,Tool("trash","移除 IK",()=>form.Change(()=>pins.RemoveAt(k))));
            Field("权重",form.Number(pin.Weight,v=>pins[k]=pins[k] with {Weight=v},double.NaN));
            void Coordinates(string name,bool pole)
            {
                RigPoint Read()=>pole?pins[k].Pole:pins[k].Target;
                void Write(RigPoint value)=>pins[k]=pole?pins[k] with {Pole=value}:pins[k] with {Target=value};
                Field(name,Row(form.Number(Read().X,v=>Write(Read() with {X=v}),58),
                    form.Number(Read().Y,v=>Write(Read() with {Y=v}),58),form.Number(Read().Z,v=>Write(Read() with {Z=v}),58)));
            }
            Coordinates("目标 XYZ",false);
            Coordinates("弯向 XYZ",true);
            Note("模型空间坐标。拖动绿色圆环移动末端，紫色圆环控制弯曲方向。转动视角后可调另一轴。");
        }
    }
}
