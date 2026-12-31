using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using static CuiGuang.Editor.Kit;
using Vector = System.Windows.Vector;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    enum Gesture { None,Orbit,Pan,Move,Brush,Bone,Pose }
    Gesture drag;
    Point last;
    Snapshot? before;
    bool moved;
    double dragAngle;
    const float Rad=MathF.PI/180;

    void ChooseSelection(bool points=false,bool parts=false)
    {
        pointMode=points;
        view.PartMode=parts;
        view.Vertex=-1;view.SelectFace(-1);
        RefreshPanel();
    }
    void SetAxis(int value) { axis=axis==value?0:value; RefreshPanel(); }
    void ChooseBone(int bone) { view.Bone=bone; Refresh(); }
    void AddShape(string kind)
    {
        Edit(()=>
        {
            var center=model.Vertices.Count==0?Vector3.Zero:new(model.Vertices.Max(v=>v.X)+1.2f,0,0);
            int face=model.AddPrimitive(kind,center);
            if(activeSlot!=0) model.AssignMaterial(activeSlot,face,true);
            view.Vertex=-1;
            view.SelectFace(view.PartMode ? face : -1);
        },"已添加网格。");
        view.Fit();
    }
    int[] SelectedVertices()
    {
        if(view.Face<0) return Enumerable.Range(0,model.Vertices.Count).ToArray();
        var faces=view.PartMode ? model.PartFaces(view.Face) : model.FaceGroup(view.Face);
        var ids=new HashSet<int>();
        foreach(int f in faces)
            for(int i=f*3;i<f*3+3;i++) ids.Add(model.Indices[i]);
        return [..ids];
    }
    void Translate(Vector3 delta)
    {
        if(view.Vertex>=0) model.MoveVertex(view.Vertex,delta);
        else foreach(int id in SelectedVertices())model.MoveVertex(id,delta);
    }
    void Transform(Vector3 v,bool rotate)
    {
        if(view.Vertex>=0) throw new InvalidOperationException("顶点只支持位移，请先切换到面模式。");
        if(!rotate && (v.X<=0 || v.Y<=0 || v.Z<=0)) throw new InvalidDataException("缩放值必须大于零。");
        int[] ids=SelectedVertices();
        if(ids.Length==0) throw new InvalidOperationException("请先添加模型。");
        Vector3 pivot=ids.Aggregate(Vector3.Zero,(sum,i)=>sum+model.Vertices[i])/ids.Length;
        var q=Quaternion.CreateFromYawPitchRoll(v.Y*Rad,v.X*Rad,v.Z*Rad);
        foreach(int i in ids)
        {
            var d=model.Vertices[i]-pivot;
            model.Vertices[i]=pivot+(rotate?Vector3.Transform(d,q):d*v);
        }
    }
    void Extrude()
    {
        if(view.PartMode || view.Face<0) throw new InvalidOperationException("请切换到面模式并单击选择一个面。");
        Edit(()=>model.Extrude(view.Face,(float)extrusion),"已沿法线挤出选中面。");
    }
    void DeleteFace()
    {
        if(view.Face<0) throw new InvalidOperationException("请先选中要删除的面或部件。");
        Edit(()=>
        {
            if(view.PartMode) model.DeletePart(view.Face);
            else model.DeleteFace(view.Face);
            view.SelectFace(-1);
        },view.PartMode?"已删除选中部件。":"已删除选中面。");
    }
    void Subdivide()=>Edit(()=>{model.Subdivide();view.SelectFace(-1);},"已细分所有三角面。");
    void QuickRig()
    {
        if(model.Vertices.Count==0 || model.Bones.Count>0) throw new InvalidOperationException("快速双骨需要一个尚未绑定的网格。");
        var lo=model.Vertices.Aggregate(Vector3.Min);
        var hi=model.Vertices.Aggregate(Vector3.Max);
        var c=(lo+hi)*.5f;
        var offset=Vector3.UnitY*Math.Max((hi.Y-lo.Y)*.45f,.2f);
        Edit(()=>
        {
            model.AddBone(-1,c-offset,c);
            view.Bone=model.AddBone(0,c,c+offset);
            model.AutoWeights();
        },"已按高度创建双骨并分配权重，可切换到动画模式试摆。");
    }
    void RotateBone(Vector3 degrees,Quaternion[]? start=null)
    {
        if(view.Bone<0)throw new InvalidOperationException("请先选中骨骼。");
        var pose=start??model.Sample(frame);
        var q=Quaternion.CreateFromYawPitchRoll(degrees.Y*Rad,degrees.X*Rad,degrees.Z*Rad);
        pose[view.Bone]=Quaternion.Normalize(pose[view.Bone]*q);
        model.SetKey(frame,pose);
    }
    void InsertKey()
    {
        if(stage!=Stage.Pose)SetStage(Stage.Pose);
        Edit(()=>model.SetKey(frame,model.Sample(frame)),$"已记录第 {frame} 帧的整套姿态。");
    }
    void RemoveKey()
    {
        if(!model.Keys.ContainsKey(frame)) throw new InvalidOperationException("当前帧没有关键帧。");
        Edit(()=>model.Keys.Remove(frame),"已删除关键帧。");
    }
    void TogglePlay()
    {
        if(Playing){ Stop();return; }
        if(model.Keys.Count==0) throw new InvalidOperationException("请先为骨骼插入关键帧。");
        if(stage!=Stage.Pose)SetStage(Stage.Pose);
        firstFrame=frame;
        playTime.Restart();timer.Start();
        play.Content=Caption("pause","暂停");
    }
    void Stop()
    {
        if(!Playing) return;
        timer.Stop();playTime.Stop();
        play.Content=Caption("play","播放");
    }
    void Jump(bool next)=>Scrub(next?model.Keys.Keys.FirstOrDefault(k=>k>frame,0):model.Keys.Keys.LastOrDefault(k=>k<frame,endFrame));
    void Scrub(int n)
    {
        Stop();
        if(stage!=Stage.Pose && model.Bones.Count>0) SetStage(Stage.Pose);
        Seek(n);
    }
    void Seek(int n) { frame=Math.Clamp(n,0,endFrame); if(stage==Stage.Pose)Render();else UpdateTimeline(); }
    void UpdateTimeline()
    {
        tick.Text=$"   {frame} / {endFrame} f";
        if(frameInput!=null && !frameInput.IsKeyboardFocused) frameInput.Text=frame.ToString();
        if(angles!=null && view.Bone>=0 && view.Bone<model.Bones.Count)
        {
            var q=model.Sample(frame)[view.Bone];
            angles.Text=$"局部转角   {2*MathF.Acos(Math.Clamp(Math.Abs(q.W),0,1))/Rad:F1}°";
        }
        double w=timeline.ActualWidth-32;
        if(w<10)return;
        timeline.Children.Clear();
        double X(int key)=>16+w*key/endFrame;
        void Place(UIElement el,double x,double y)
        { Canvas.SetLeft(el,x);Canvas.SetTop(el,y);timeline.Children.Add(el); }
        var interval=Math.Max(1,(int)Math.Ceiling(endFrame/Math.Max(2,w/58)));
        for(int i=0;i<=endFrame;i+=interval)
        {
            Place(new Rectangle {Width=1,Height=46,Fill=B("#353C47")},X(i),0);
            Place(Text(i.ToString(),Muted,10),X(i)+4,3);
        }
        Place(new Rectangle{Width=w,Height=1,Fill=B("#505B67")},16,32);
        foreach(int key in model.Keys.Keys)
        {
            var dot=new Rectangle {Width=10,Height=10,Fill=B(key==frame?"#FFF6D6":SelectedGold),
                RenderTransformOrigin=new(.5,.5),RenderTransform=new RotateTransform(45)};
            Place(dot,X(key)-5,27);
        }
        Place(new Rectangle{Width=2,Height=49,Fill=B(Blue)},X(frame)-1,0);
    }

    void Begin(Point point,MouseButton button,bool capture=true)
    {
        if(drag!=Gesture.None)return;
        view.Focus();
        last=point;moved=false;dragAngle=0;
        if(button==MouseButton.Right)drag=Gesture.Orbit;
        else if(button==MouseButton.Middle)drag=Gesture.Pan;
        else if(button==MouseButton.Left)
        {
            Stop();
            if(stage==Stage.Rig && drawingBone)
            {
                var head=view.Bone>=0?model.Bones[view.Bone].Tail:view.Unproject(point);
                view.Draft=(head,head);drag=Gesture.Bone;
            }
            else if(stage is Stage.Rig or Stage.Pose)
            {
                int bone=view.PickBone(point);
                if(bone<0)return;
                ChooseBone(bone);
                if(stage==Stage.Pose)drag=Gesture.Pose;
            }
            else if(SelectsFaces)
            {
                var pick=view.Pick(point);
                view.Vertex=pointMode?pick?.Vertex??-1:-1;
                view.SelectFace(pointMode?-1:pick?.Face??-1);
                if(stage==Stage.Material && view.Face>=0) activeSlot=model.FaceMaterials[view.Face];
                RefreshPanel();
                if(pick!=null && stage==Stage.Mesh)drag=Gesture.Move;
            }
            else
            {
                if(stage==Stage.Weight && view.Bone<0) throw new InvalidOperationException("请先选择一根骨骼。");
                drag=Gesture.Brush;
            }
        }
        if(drag==Gesture.None)return;
        if(drag is not (Gesture.Orbit or Gesture.Pan)) before=Capture();
        if(capture) view.CaptureMouse();
        if(drag==Gesture.Brush) Stroke(point);
    }

    void Stroke(Point point)
    {
        if(view.Pick(point) is not {} hit)return;
        var direction=Keyboard.Modifiers.HasFlag(ModifierKeys.Control)?-1:1;
        var r=(float)radius;
        if(stage==Stage.Weight) model.PaintWeight(view.Bone,hit.Position,r,(float)power*direction*.44f);
        else
        {
            string mode=Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?"smooth":brush;
            model.Sculpt(hit.Position,r,(float)power*(mode=="smooth"?1:direction*r*.17f),mode,mirrorX);
        }
        moved=true;
        Render();
    }
    void Move(Point point)
    {
        view.CursorPoint=point;
        if(drag==Gesture.None) { if(view.Radius>0)view.Overlay();return; }
        var diff=point-last;
        if(diff.Length<1)return;
        last=point;
        switch(drag)
        {
            case Gesture.Orbit:
                view.Yaw-=(float)diff.X*.01f;view.Pitch+=(float)diff.Y*.01f;view.Camera();break;
            case Gesture.Pan: view.Center-=view.Delta(diff);view.Camera();break;
            case Gesture.Move:
                var delta=view.Delta(diff);
                if(axis!=0)
                {
                    var unit=axis==1?Vector3.UnitX:axis==2?Vector3.UnitY:Vector3.UnitZ;
                    var u=view.Project(unit)-view.Project(default);
                    delta=unit*(float)(u.LengthSquared<.01?-diff.Y/view.Zoom:Vector.Multiply(u,diff)/u.LengthSquared);
                }
                Translate(delta);
                moved=true;Render();break;
            case Gesture.Brush: Stroke(point);break;
            case Gesture.Bone:
                var head=view.Draft!.Value.Head;
                view.Draft=(head,head+view.Delta(point-view.Project(head)));
                moved=true;view.Overlay();break;
            case Gesture.Pose:
                dragAngle+=diff.X;
                RotateBone(new(0,0,-(float)dragAngle*.75f),before!.Model.Sample(frame));
                moved=true;Render();break;
        }
    }
    void Finish(bool cancel)
    {
        var saved=before;
        var draft=view.Draft;
        var gesture=drag;
        drag=Gesture.None;before=null;view.Draft=null;
        view.ReleaseMouseCapture();view.Overlay();
        if(saved==null)return;
        if(cancel) {Restore(saved);Tell("已取消操作。");return;}
        if(!moved)return;
        try
        {
            if(gesture==Gesture.Bone && draft is {} bone)
                view.Bone=model.AddBone(view.Bone,bone.Head,bone.Tail);
            if(gesture==Gesture.Brush && model.Vertices.SequenceEqual(saved.Model.Vertices) && model.Weights.SequenceEqual(saved.Model.Weights))
            { Tell("没有顶点发生变化。可先细分，或放大笔刷半径。",true); return; }
            Commit(saved);
        }
        catch {Restore(saved);throw;}
        Refresh();
    }
    void HookInput()
    {
        void Pointer(Action act)
        {
            try {act();}
            catch(Exception e) {Finish(true);Tell(e.GetBaseException().Message,true);}
        }
        view.MouseDown+=(_,e)=>Pointer(()=>Begin(e.GetPosition(view),e.ChangedButton));
        view.MouseUp+=(_,_)=>Pointer(()=>Finish(false));
        view.MouseMove+=(_,e)=>Pointer(()=>Move(e.GetPosition(view)));
        view.LostMouseCapture+=(_,_)=> {if(drag!=Gesture.None)Finish(true);};
        view.MouseLeave+=(_,_)=>{view.CursorPoint=null;view.Overlay();};
        view.MouseWheel+=(_,e)=> {view.Span=Math.Clamp(view.Span*(e.Delta>0?.85f:1.18f),.03f,100000);view.Camera();};
        PreviewKeyDown+=(_,e)=>
        {
            if(busy || adjustingMaterial)return;
            if(drag!=Gesture.None)
            {
                if(e.Key==Key.Escape)Finish(true);
                e.Handled=true;return;
            }
            if(Keyboard.FocusedElement is TextBox && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control))return;
            bool ctrl=Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            Action? action=(ctrl,e.Key) switch
            {
                (true,Key.O)=>Open, (true,Key.S)=>()=>_=Save(choose:Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)),
                (true,Key.Z)=>()=>History(false), (true,Key.Y)=>()=>History(true),
                (false,Key.F)=>view.Fit, (false,Key.I)=>InsertKey,(false,Key.Space)=>TogglePlay,
                (false,Key.M)=>()=>SetStage(Stage.Material),
                (false,Key.Delete) when stage==Stage.Pose =>RemoveKey,
                (false,Key.Delete) when stage==Stage.Mesh =>DeleteFace,
                (false,Key.E) when stage==Stage.Mesh=>Extrude,
                (false,Key.Tab)=>()=>SetStage(stage==Stage.Mesh?Stage.Sculpt:Stage.Mesh),
                (false,Key.X) when stage==Stage.Mesh=>()=>SetAxis(1),
                (false,Key.Y) when stage==Stage.Mesh=>()=>SetAxis(2),
                (false,Key.Z) when stage==Stage.Mesh=>()=>SetAxis(3),
                (false,Key.OemOpenBrackets) or (false,Key.OemCloseBrackets)=>()=>
                { radius=Math.Clamp(radius*(e.Key==Key.OemOpenBrackets?.8:1.25),.01,Math.Max(3,view.Span*.7));Refresh(); },
                (false,Key.Left)=>()=>Scrub(frame-1), (false,Key.Right)=>()=>Scrub(frame+1),
                _=>null
            };
            if(action!=null){e.Handled=true;Guard(action);}
        };
    }
}
