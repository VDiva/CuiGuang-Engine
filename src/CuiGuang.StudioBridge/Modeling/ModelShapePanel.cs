using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    int form, arrayAxis = 2;
    readonly Dictionary<string,string> inputs = [];

    // Keep unfinished numeric fields across selection changes. Blank or invalid
    // values are rejected on apply, never silently turned into zero.
    TextBox NumberField(string key, float initial)
    {
        var field = Field(inputs.GetValueOrDefault(key,initial.ToString("0.#####",CultureInfo.InvariantCulture)));
        field.TextChanged += (_,_) => inputs[key] = field.Text;
        return field;
    }

    static float ValueOf(TextBox field)
    {
        if (!float.TryParse(field.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out float value) ||
            !float.IsFinite(value) || Math.Abs(value)>1e6f) throw new InvalidDataException("请输入有效数值，绝对值不超过一百万。");
        return value;
    }

    Func<float> Numeric(StackPanel panel, string label, float initial, string key)
    {
        var field = NumberField(key, initial);
        var title = Text(label,Soft).Margin(4,0);
        title.Width = 57;
        panel.Children.Add(Docked(title,null,field));
        return () => ValueOf(field);
    }

    Func<int> Integer(StackPanel panel, string label, int initial, string key)
    {
        var read = Numeric(panel,label,initial,key);
        return () =>
        {
            float value = read();
            if (MathF.Truncate(value) != value) throw new InvalidDataException(label+"需要整数。");
            return (int)value;
        };
    }

    Func<Vector3> Triplet(StackPanel panel,string label,Vector3 initial,string key)
    {
        panel.Children.Add(Text(label+"   ·   XYZ",Soft,12).Margin(4,6,0,1));
        var row = new UniformGrid { Columns=3 };
        var fields = new TextBox[3];
        for (int i=0;i<3;i++)
        {
            var box = fields[i] = NumberField(key+i,initial[i]);
            box.ToolTip = "XYZ"[i].ToString();
            box.Foreground = B(new[]{"#FF9C91","#9FDF96","#98C8FF"}[i]);
            row.Children.Add(box);
        }
        panel.Children.Add(row);
        return () => new(ValueOf(fields[0]),ValueOf(fields[1]),ValueOf(fields[2]));
    }

    void InsetPanel()
    {
        var amount = Numeric(inspector,"内插比",.2f,"inset");
        var depth = Numeric(inspector,"深度",-.08f,"depth");
        var inset = Command("内插凹凸","frame",() => Edit(() => model.Inset(view.Face,amount(),depth()),
            "已内插选中面，保留内面选择。"),tip:"内插比 0 至 1，负深度向内凹，正深度向外凸");
        inset.IsEnabled = view.Face>=0;
        inspector.Children.Add(inset);
    }

    void SmoothSelection()
    {
        int face = view.Face;
        Edit(() =>
        {
            model.SmoothSubdivide(face);
            smooth = true;
            view.Vertex = -1;
            view.PartMode=face>=0 || stage==Stage.Shape;
            view.SelectFace(face);
        }, face>=0 ? "已对选中面所在部件做平滑细分。" : "已对整模做平滑细分。");
    }

    void ShapePanel()
    {
        Section(actions,"创建部件");
        var options = new ComboBox { ItemsSource = new[]{"圆角盒","圆角圆柱","圆环","曲线管 / 波纹管","渐变曲线管"},
            SelectedIndex = form, Margin = new(2,1,2,6) };
        options.SelectionChanged += (_,_) => { form=options.SelectedIndex; RefreshPanel(); };
        actions.Children.Add(options);
        float x = model.Vertices.Count == 0 ? 0 : model.Vertices.Max(p=>p.X)+1.3f;
        var center = form>=3 ? null : Triplet(actions,"中心",new(x,0,0),"center");
        Func<int> create;
        switch (form)
        {
            case 0:
                var size = Triplet(actions,"尺寸",new(2,1.4f,1.2f),"dimensions");
                var corner = Numeric(actions,"圆角",.25f,"corner");
                var detail = Integer(actions,"分段",5,"detail");
                create = () => model.AddRoundedBox(center!(),size(),corner(),detail(),activeSlot);
                break;
            case 1:
                var radius = Numeric(actions,"半径",.7f,"cylinderRadius");
                var height = Numeric(actions,"高度",1.5f,"height");
                var bevel = Numeric(actions,"圆角",.1f,"bevel");
                var slices = Integer(actions,"边数",32,"slices");
                var rings = Integer(actions,"分段",4,"rings");
                create = () => model.AddRoundCylinder(center!(),radius(),height(),bevel(),slices(),rings(),activeSlot);
                break;
            case 2:
                var ring = Numeric(actions,"环半径",.8f,"ring");
                var tube = Numeric(actions,"管半径",.16f,"tube");
                var around = Integer(actions,"环分段",40,"around");
                var profile = Integer(actions,"管分段",12,"profile");
                create = () => model.AddTorus(center!(),ring(),tube(),around(),profile(),activeSlot);
                break;
            case 4:
                var start = Triplet(actions,"起点",new(x-.65f,-.6f,0),"tailStart");
                var control = Triplet(actions,"控制点",new(x+.85f,-.9f,0),"tailControl");
                var end = Triplet(actions,"终点",new(x+.4f,.93f,0),"tailEnd");
                var root = Numeric(actions,"起点半径",.15f,"rootRadius");
                var middle = Numeric(actions,"中段半径",.42f,"midRadius");
                var tip = Numeric(actions,"末端半径",0,"tipRadius");
                var aspect = Numeric(actions,"厚宽比",.8f,"tailAspect");
                var tailSides = Integer(actions,"边数",24,"tailSides");
                var tailSteps = Integer(actions,"分段",32,"tailSteps");
                create = () => model.AddProfileTube(start(),control(),end(),root(),middle(),tip(),
                    aspect(),tailSides(),tailSteps(),activeSlot);
                actions.Children.Add(Note("首尾半径设为 0 可收尖。厚宽比为 1 时截面为圆形，减小可压扁尾巴或耳朵。"));
                break;
            default:
                var a = Triplet(actions,"起点",new(x-.7f,.6f,0),"from");
                var b = Triplet(actions,"控制点",new(x+.5f,.6f,0),"bend");
                var c = Triplet(actions,"终点",new(x+.6f,-.8f,0),"to");
                var thickness = Numeric(actions,"半径",.22f,"thickness");
                var sides = Integer(actions,"边数",16,"sides");
                var segments = Integer(actions,"分段",24,"steps");
                var ribs = Integer(actions,"波纹数",8,"ribs");
                create = () => model.AddTube(ModelDocument.QuadraticPath(a(),b(),c(),segments()),thickness(),sides(),ribs(),activeSlot);
                actions.Children.Add(Note("波纹数设为 0 可创建光滑弯管。"));
                break;
        }
        actions.Children.Add(Text("材质 · "+CurrentMaterial.Name,Soft,12).Margin(4,6));
        actions.Children.Add(Command("创建部件","plus",()=>CreatePart(create,"已创建部件。切换到网格建模可移动、旋转和缩放。"),true));
        Duo(actions,Wrap("变换",()=>SetStage(Stage.Mesh)),Wrap("材质",()=>SetStage(Stage.Material)));

        bool selected = view.Face>=0;
        Section(inspector,selected ? $"部件工具    /    面 {view.Face}" : "部件工具");
        if(!selected) inspector.Children.Add(Note("在视口点选部件。没有选区时，平滑细分作用于整模。"));
        var r = Numeric(inspector,"圆角",.2f,"round");
        var n = Integer(inspector,"分段",4,"roundSteps");
        var round = Wrap("长方体倒圆角",()=>CreatePart(()=>model.RoundBoxPart(view.Face,r(),n()),
            "已重建圆角和 UV，保留各面材质。"),true);
        round.ToolTip = "选中未细分的长方体。将按原尺寸、方向与各面材质重建网格和 UV。";
        round.IsEnabled=selected;
        inspector.Children.Add(round);
        inspector.Children.Add(Wrap(selected ? "平滑细分选中部件" : "平滑细分整模",SmoothSelection));
        Section(inspector,"复制与阵列");
        var copies = Integer(inspector,"副本数",1,"copies");
        var offset = Triplet(inspector,"每次偏移",new(0,.4f,0),"offset");
        void ButtonForPart(string label,Func<int> apply)
        {
            var button=Wrap(label,()=>CreatePart(apply,"已创建副本，选中首个新部件。"));
            button.IsEnabled=selected;
            inspector.Children.Add(button);
        }
        ButtonForPart("线性复制",()=>model.CopyPart(view.Face,offset(),copies()));
        var pivot=Triplet(inspector,"轴心",default,"pivot");
        var axes = new ComboBox { ItemsSource = new[]{"X 轴","Y 轴","Z 轴"}, SelectedIndex = arrayAxis, Margin=new(2) };
        axes.SelectionChanged+=(_,_)=>arrayAxis=axes.SelectedIndex;
        inspector.Children.Add(Docked(Text("方向", Soft).Margin(4,0,30,0),null,axes));
        var angle = Numeric(inspector,"步进角 °",30,"angle");
        ButtonForPart("环形阵列",()=>model.CopyPart(view.Face,default,copies(),rotationAxis:arrayAxis,stepDegrees:angle(),pivot:pivot()));
        ButtonForPart("镜像复制",()=>model.CopyPart(view.Face,default,mirrorAxis:arrayAxis,pivot:pivot()));
        inspector.Children.Add(Note("副本数不含原件。镜像以轴心为基准，沿所选轴翻转一次。"));
    }

    void CreatePart(Func<int> create,string label)
    {
        Edit(() =>
        {
            int first = create();
            pointMode=false;
            view.PartMode=true;
            view.Vertex=-1;
            view.SelectFace(first);
            smooth=true;
        },label);
        view.Fit();
    }
}
