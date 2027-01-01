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
    enum Gesture { None,Paint,Orbit,Pan,Move,Brush,Bone,Pose,Box,Goal }
    Gesture drag;
    Point last;
    Snapshot? before;
    bool moved;
    double dragAngle;
    const float Rad=MathF.PI/180;

    void ChooseSelection(bool points=false,bool parts=false,bool edges=false)
    {
        pointMode=points;
        view.PartMode=parts;
        edgeMode=edges;
        view.ClearSelection();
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
    int[] SelectedVertices()=>drag==Gesture.Move ? dragVertices??=MeshVertices() : MeshVertices();
    void Translate(Vector3 delta)
    {
        ChangePositions(p=>p+delta,SelectedVertices());
    }
    void Transform(Vector3 v,bool rotate)
    {
        if(!rotate && (v.X<=0 || v.Y<=0 || v.Z<=0)) throw new InvalidDataException("缩放值必须大于零。");
        int[] ids=SelectedVertices();
        if(ids.Length==0) throw new InvalidOperationException("请先添加模型。");
        Vector3 pivot=ObjectPivot(ids);
        var q=Quaternion.CreateFromYawPitchRoll(v.Y*Rad,v.X*Rad,v.Z*Rad);
        ChangePositions(p=>pivot+(rotate?Vector3.Transform(p-pivot,q):(p-pivot)*v),ids);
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
            var faces=FaceSelection();
            if(view.PartMode && faces.Length>=model.FaceCount)throw new InvalidOperationException("请至少保留一个网格部件。");
            model.DeleteFaces(faces);
            view.ClearSelection();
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
        if(stage==Stage.Physics && simulation!=null) throw new InvalidOperationException("请先烘焙模拟为新动作或退出预览。");
        if(stage!=Stage.Pose)SetStage(Stage.Pose);
        Edit(()=>model.SetPose(frame,model.SamplePose(frame)),$"已记录第 {frame} 帧的整套姿态。");
    }
    void RemoveKey()
    {
        if(stage==Stage.Physics && simulation!=null) throw new InvalidOperationException("请先烘焙模拟为新动作或退出预览。");
        if(!model.Keys.ContainsKey(frame)) throw new InvalidOperationException("当前帧没有关键帧。");
        Edit(()=>model.RemoveKey(frame),"已删除关键帧。");
    }
    void TogglePlay()
    {
        if(Playing){ Stop();return; }
        if(stage==Stage.Physics && PlaySimulation()) return;
        if(model.Keys.Count==0) throw new InvalidOperationException("请先为骨骼插入关键帧。");
        if(stage is not (Stage.Pose or Stage.Physics))SetStage(Stage.Pose);
        firstFrame=frame;
        var events=CurrentAction.Events.Where(e=>e.Frame==frame).Select(e=>e.Name).ToArray();
        if(events.Length>0)Tell("事件  ·  "+string.Join("、",events));
        PreviewCueAudio(CurrentAction.Events.Where(e => e.Frame==frame));
        previousPlaybackFrame=frame;
        playTime.Restart();timer.Start();
        play.Content=Caption("pause","暂停");
    }
    void Stop()
    {
        cueAudio?.StopAll();
        if(!Playing) return;
        timer.Stop();playTime.Stop();
        play.Content=Caption("play","播放");
    }
    void Jump(bool next)=>Scrub(next?model.Keys.Keys.FirstOrDefault(k=>k>frame,0):model.Keys.Keys.LastOrDefault(k=>k<frame,endFrame));
    void Scrub(int n)
    {
        Stop();
        if(stage is not (Stage.Pose or Stage.Physics) && model.Bones.Count>0) SetStage(Stage.Pose);
        Seek(n);
    }
    void Seek(int n) { frame=Math.Clamp(n,0,endFrame); if(stage is Stage.Pose or Stage.Physics)Render();else UpdateTimeline(); }
    void UpdateTimeline()
    {
        tick.Text=$"   {frame} / {endFrame} f";
        if(frameInput!=null && !frameInput.IsKeyboardFocused) frameInput.Text=frame.ToString();
        if(angles!=null && view.Bone>=0 && view.Bone<model.Bones.Count)
        {
            var pose=model.SamplePose(frame);
            var q=pose.Rotations[view.Bone];
            refreshTransform?.Invoke(pose);
            angles.Text=$"局部转角   {2*MathF.Acos(Math.Clamp(Math.Abs(q.W),0,1))/Rad:F1}°";
        }
        RefreshTimeline();
    }

    void Begin(Point point,MouseButton button,bool capture=true)
    {
        if(modalTransform){Finish(button!=MouseButton.Left);return;}
        if(drag!=Gesture.None)return;
        view.Focus();
        last=point;moved=false;dragAngle=0;
        if(button==MouseButton.Left && view.ClickAxis(point))return;
        if(button==MouseButton.Right)drag=Gesture.Orbit;
        else if(button==MouseButton.Middle)drag=Gesture.Pan;
        else if(button==MouseButton.Left)
        {
            // Hidden joints must not consume a click, stop playback or
            // accidentally create a keyframe at the current playhead.
            if((stage is Stage.Rig or Stage.Pose) && !view.RigVisible) return;
            Stop();
            if(stage==Stage.Pose && HitBodyGoal(point)) drag=Gesture.Goal;
            else if(stage==Stage.Rig && drawingBone)
            {
                var head=view.Bone>=0?model.Bones[view.Bone].Tail:view.Unproject(point);
                view.Draft=(head,head);drag=Gesture.Bone;
            }
            else if(stage is Stage.Rig or Stage.Pose)
            {
                int bone=view.PickBone(point);
                if(bone<0)return;
                ChooseBone(bone);
                if(stage==Stage.Pose){drag=Gesture.Pose;poseOrigin=point;}
            }
            else if(stage==Stage.Mesh && meshPage==5 && traceMode)
            {
                if(view.Pick(point) is {} hit)
                {
                    view.GuidePoints.Add((hit.Position,model.FaceNormal(hit.Face)));view.Overlay();RefreshPanel();
                }
                return;
            }
            else if(stage==Stage.Mesh && boxMode)
            {
                boxOrigin=point;addBox=Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);drag=Gesture.Box;
            }
            else if(stage==Stage.Mesh)
            {
                var hit=view.Pick(point);
                bool extend=Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                MeshClick(hit,point,extend);
                RefreshPanel();
                if(hit!=null && !extend && HasSelection)drag=Gesture.Move;
            }
            else if(stage==Stage.Material && painting)
            {
                view.ResetBrush();pendingDabs.Clear();drag=Gesture.Paint;
            }
            else if(stage==Stage.Physics)
            {
                int bone = view.PickBone(point);
                if (bone >= 0) ChooseBone(bone);
                return;
            }
            else if(SelectsFaces)
            {
                var pick=view.Pick(point);
                if(stage==Stage.Wardrobe)
                {
                    WardrobePick(pick?.Face??-1,Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
                    RefreshPanel();
                    return;
                }
                view.Vertex=pointMode?pick?.Vertex??-1:-1;
                if(stage==Stage.Material) view.Faces.Clear();
                view.SelectFace(pointMode?-1:pick?.Face??-1);
                if(stage==Stage.Material && view.Face>=0) activeSlot=model.FaceMaterials[view.Face];
                RefreshPanel();
            }
            else
            {
                if(stage==Stage.Weight && view.Bone<0) throw new InvalidOperationException("请先选择一根骨骼。");
                drag=Gesture.Brush;
            }
        }
        if(drag==Gesture.None)return;
        if(drag is not (Gesture.Orbit or Gesture.Pan or Gesture.Box or Gesture.Goal)) before=Capture();
        if(capture) view.CaptureMouse();
        if(drag==Gesture.Brush){strokeOrigin=null;Stroke(point);}
        if(drag==Gesture.Paint)PaintHit(point);
    }

    void Stroke(Point point,Vector3 motion=default)
    {
        if(view.Pick(point) is not {} hit)return;
        var direction=Keyboard.Modifiers.HasFlag(ModifierKeys.Control)?-1:1;
        var r=(float)radius;
        if(stage==Stage.Weight) model.PaintWeight(view.Bone,hit.Position,r,(float)power*direction*.44f,lockedBones);
        else
        {
            string mode=Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?"smooth":brush;
            if(dynamicBrush && mode is not ("mask" or "grab"))
            {
                if(expressions!=null)throw new InvalidOperationException("有表情基准时请关闭动态细分。");
                model.RefineBrush(hit.Position,r,mirrorX);
            }
            if(mode is "mask" or "grab" or "clay" or "flatten")
            {
                var center=mode=="grab"?(strokeOrigin??=hit.Position):hit.Position;
                model.ShapeStroke(center,motion,r,(float)power*direction,mode,mirrorX);
                if(mode=="grab")strokeOrigin=center+motion*(float)power;
            }
            else model.Sculpt(hit.Position,r,(float)power*(mode=="smooth"?1:direction*r*.17f),mode,mirrorX);
        }
        moved=true;
        Render();
    }
    void Move(Point point)
    {
        view.CursorPoint=point;
        if(drag==Gesture.None) { if(view.Radius>0)view.Overlay();return; }
        if(modalTransform && typedNumber.Length>0)return;
        var diff=point-last;
        if(diff.Length<1)return;
        last=point;
        switch(drag)
        {
            case Gesture.Box: view.Marquee=new Rect(boxOrigin,point);view.Overlay();break;
            case Gesture.Orbit:
                moved=true;view.Yaw-=(float)diff.X*.01f;view.Pitch+=(float)diff.Y*.01f;view.Camera();break;
            case Gesture.Pan: view.Center-=view.Delta(diff);view.Camera();break;
            case Gesture.Move:
                var delta=view.Delta(diff);
                if(axis!=0)
                {
                    var unit=axis==1?Vector3.UnitX:axis==2?Vector3.UnitY:Vector3.UnitZ;
                    var u=view.Project(unit)-view.Project(default);
                    delta=unit*(float)(u.LengthSquared<.01?-diff.Y/view.Zoom:Vector.Multiply(u,diff)/u.LengthSquared);
                }
                if(meshTool==TransformMode.Move)Translate(SnapDelta(delta,point));
                else
                {
                    var direction=axis==1?Vector3.UnitX:axis==2?Vector3.UnitY:Vector3.UnitZ;
                    float motion=(float)(diff.X-diff.Y);
                    if(meshTool==TransformMode.Rotate)Transform(direction*motion*.6f,true);
                    else Transform(Vector3.One+(axis==0?Vector3.One:direction)*(MathF.Exp(Math.Clamp(motion*.007f,-3,3))-1),false);
                }
                moved=true;Render();break;
            case Gesture.Paint: PaintHit(point);view.Overlay();break;
            case Gesture.Brush: Stroke(point,view.Delta(diff));break;
            case Gesture.Bone:
                var head=view.Draft!.Value.Head;
                view.Draft=(head,head+view.Delta(point-view.Project(head)));
                moved=true;view.Overlay();break;
            case Gesture.Pose:
                dragAngle+=diff.X;
                DragPose(before!.Model,point);
                moved=true;Render();break;
            case Gesture.Goal:
                DragBodyGoal(point);
                moved=true;Render();break;
        }
    }
    void Finish(bool cancel)
    {
        var saved=before;
        var draft=view.Draft;
        var gesture=drag;
        if(gesture==Gesture.Paint)view.ResetBrush();
        drag=Gesture.None;before=null;view.Draft=null;
        modalTransform=false;typedNumber="";dragVertices=null;falloff=null;snapTotal=appliedSnap=default;
        var box=view.Marquee;view.Marquee=null;
        view.ReleaseMouseCapture();view.Overlay();
        if(gesture==Gesture.Goal){FinishBodyGoal(cancel);return;}
        if(gesture==Gesture.Box && !cancel && box is {} rect)SelectBox(rect);
        if(!cancel && gesture==Gesture.Orbit && !moved && !checking)ContextActions();
        if(saved==null)return;
        if(cancel) {Restore(saved);Tell("已取消操作。");return;}
        if(!moved)return;
        try
        {
            if(gesture==Gesture.Bone && draft is {} bone)
                view.Bone=model.AddBone(view.Bone,bone.Head,bone.Tail);
            if(gesture==Gesture.Brush && model.Mask.SetEquals(saved.Model.Mask) && model.Vertices.SequenceEqual(saved.Model.Vertices) && model.Weights.SequenceEqual(saved.Model.Weights))
            { Tell("没有顶点发生变化。可先细分，或放大笔刷半径。",true); return; }
            if(gesture==Gesture.Paint){CommitPaint();return;}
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
        static string? DroppedMaterial(IDataObject data) =>
            data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files &&
                System.IO.Path.GetExtension(files[0]).ToLowerInvariant() is ".cgmat" or ".cgmi" ? files[0] : null;
        view.AllowDrop=true;
        view.DragOver+=(_,e)=>
        {
            e.Effects=stage==Stage.Material && !busy && (e.Data.GetDataPresent("CuiGuang.SurfacePreset") || DroppedMaterial(e.Data) != null) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled=true;
        };
        view.Drop+=(_,e)=>Guard(()=>
        {
            if (stage != Stage.Material || view.Pick(e.GetPosition(view)) is not { } hit) return;
            void Assign(ModelMaterial material) => Edit(() =>
            {
                activeSlot = model.AddMaterial(material);
                view.Faces.Clear();
                view.SelectFace(hit.Face);
                model.AssignMaterial(activeSlot, hit.Face, view.PartMode);
            }, "已把材质分配给命中面或部件。");
            if (DroppedMaterial(e.Data) is { } file)
                MaterialDialog(() => { if (PickMaterial(file) is { } material) Assign(material); });
            else if (e.Data.GetData("CuiGuang.SurfacePreset") is string name &&
                RobotModel.Finishes.FirstOrDefault(m => m.Name == name) is { } preset)
                Assign(preset.AsEngine());
            else if(e.Data.GetData("CuiGuang.SurfacePreset") is string id &&
                ModelSurfaceLibrary.All.FirstOrDefault(p=>p.Id.ToString()==id) is {} surface)
                Assign(ModelSurfaceLibrary.Apply(surface));
        });
        view.MouseDown+=(_,e)=>Pointer(()=>Begin(e.GetPosition(view),e.ChangedButton));
        view.MouseUp+=(_,_)=>Pointer(()=>{if(!modalTransform)Finish(false);});
        view.MouseMove+=(_,e)=>Pointer(()=>Move(e.GetPosition(view)));
        view.LostMouseCapture+=(_,_)=> {if(drag!=Gesture.None)Finish(true);};
        view.MouseLeave+=(_,_)=>{view.CursorPoint=null;view.Overlay();};
        view.MouseWheel+=(_,e)=> {view.Span=Math.Clamp(view.Span*(e.Delta>0?.85f:1.18f),.03f,100000);view.Camera();};
        PreviewKeyDown+=(_,e)=>
        {
            if(busy || adjustingMaterial || actionPreview!=null)return;
            if(drag!=Gesture.None)
            {
                if(e.Key==Key.Escape)Finish(true);
                else if(modalTransform && e.Key==Key.Enter)Finish(typedNumber.Length>0&&!moved);
                else if(modalTransform && e.Key is Key.X or Key.Y or Key.Z){SetAxis(e.Key==Key.X?1:e.Key==Key.Y?2:3);if(typedNumber.Length>0)Pointer(ApplyTyped);}
                else if(modalTransform)Pointer(()=>TypeTransform(e.Key));
                e.Handled=true;return;
            }
            if(Keyboard.FocusedElement is TextBox && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control))return;
            if(Keyboard.FocusedElement is not TextBox && WorkspaceShortcut(e))return;
            bool ctrl=Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            if(stage==Stage.Pose && Keyboard.FocusedElement is not TextBox && TimelineShortcut(e,ctrl))return;
            Action? action=(ctrl,e.Key) switch
            {
                (true,Key.O)=>Open, (true,Key.S)=>()=>_=Save(choose:Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)),
                (true,Key.Z)=>()=>History(false), (true,Key.Y)=>()=>History(true),
                (false,Key.F)=>FocusSelection, (false,Key.I)=>InsertKey,(false,Key.Space)=>TogglePlay,
                (false,Key.D1) when stage==Stage.Mesh=>()=>ChooseSelection(points:true),
                (false,Key.D2) when stage==Stage.Mesh=>()=>ChooseSelection(edges:true),
                (false,Key.D3) when stage==Stage.Mesh=>()=>ChooseSelection(),
                (false,Key.Tab) when stage==Stage.Mesh=>()=>ChooseSelection(parts:!view.PartMode),
                (false,Key.D) when stage==Stage.Mesh && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)=>Duplicate,
                (false,Key.G) when stage==Stage.Mesh=>()=>StartTransform(TransformMode.Move),
                (false,Key.R) when stage==Stage.Mesh=>()=>StartTransform(TransformMode.Rotate),
                (false,Key.S) when stage==Stage.Mesh=>()=>StartTransform(TransformMode.Scale),
                (false,Key.B) when stage==Stage.Mesh=>()=>{boxMode=!boxMode;RefreshPanel();},
                (false,Key.H) when stage==Stage.Mesh=>()=>HideSelection(false),
                (false,Key.System) when stage==Stage.Mesh && e.SystemKey==Key.H=>()=>HideSelection(true),
                (true,Key.R) when stage==Stage.Mesh=>()=>ApplyOperation("cut",.5f),
                (true,Key.B) when stage==Stage.Mesh=>()=>ApplyOperation("bevel",bevelWidth),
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
