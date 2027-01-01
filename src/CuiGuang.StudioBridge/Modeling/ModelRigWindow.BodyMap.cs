using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelRigWindow
{
    Action BodyMap(ModelRig rig,Dictionary<string,ComboBox> fields)
    {
        var area=new Canvas{Width=244,Height=222,Background=B("#161C24")};
        var points=new Dictionary<string,Point>();
        void Place(UIElement item,double x,double y)
        {
            Canvas.SetLeft(item,x);Canvas.SetTop(item,y);
            area.Children.Add(item);
        }
        void Bone(string name,double x,double y,string? parent=null)
        {
            points.Add(name,new(x,y));
            if(parent==null) return;
            var p=points[parent];
            Place(new Line {X1=p.X,Y1=p.Y,X2=x,Y2=y,Stroke=B("#516377"),StrokeThickness=5},0,0);
        }
        Place(new Ellipse {Width=28,Height=32,Fill=B("#283643")},108,6);
        Place(new System.Windows.Shapes.Polygon {Fill=B("#263340"),Points=
            [new(92,54),new(152,54),new(135,94),new(139,118),new(105,118),new(109,94)]},0,0);
        Bone("Head",122,22);
        Bone("Neck",122,43,"Head");
        Bone("UpperChest",122,59,"Neck");
        Bone("Chest",122,75,"UpperChest");
        Bone("Spine",122,92,"Chest");
        Bone("Hips",122,110,"Spine");
        foreach(int sign in new[]{1,-1})
        {
            string side=sign==1?"Left":"Right";
            Place(Text(sign==1?"左":"右",Soft,12),116+sign*94,31);
            Bone(side+"Shoulder",122+sign*19,54,"UpperChest");
            Bone(side+"UpperArm",122+sign*36,58,side+"Shoulder");
            Bone(side+"LowerArm",122+sign*68,84,side+"UpperArm");
            Bone(side+"Hand",122+sign*95,109,side+"LowerArm");
            Bone(side+"UpperLeg",122+sign*16,117,"Hips");
            Bone(side+"LowerLeg",122+sign*19,157,side+"UpperLeg");
            Bone(side+"Foot",122+sign*22,194,side+"LowerLeg");
            Bone(side+"Toes",122+sign*37,207,side+"Foot");
        }
        var nodes=new Dictionary<string,Ellipse>();
        foreach(var (key,point) in points)
        {
            var node=new Ellipse{Width=13,Height=13,Stroke=B("#141A21"),StrokeThickness=1.5,Cursor=Cursors.Hand};
            node.MouseLeftButtonDown+=(_,e)=>
            {
                e.Handled=true;
                var picker=fields[key];
                picker.BringIntoView();
                picker.Focus();
                picker.Dispatcher.BeginInvoke(()=>picker.IsDropDownOpen=true);
            };
            Place(node,point.X-6.5,point.Y-6.5);
            nodes.Add(key,node);
        }
        config.Children.Add(area);
        config.Children.Add(Hint("点击关节指定骨骼。蓝绿已指定，橙色缺少必填项，红色重复，灰色可选。"));
        return ()=>
        {
            var duplicate=rig.Slots.Values.GroupBy(id=>id).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
            foreach(var (key,node) in nodes)
            {
                bool assigned=rig.Slots.TryGetValue(key,out var id);
                var color=assigned?duplicate.Contains(id)?"#FC7674":"#57D8BE":
                    ModelRig.Required(key)?"#FFB357":"#677B90";
                node.Fill=B(color);
                var label=ModelRig.Labels[Array.IndexOf(ModelRig.Roles,key)];
                node.ToolTip=label+"    ·    "+(assigned?fields[key].SelectedItem:"未指定");
                fields[key].BorderBrush=B(color);
            }
        };
    }
}
