using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace CuiGuang.PlayKit.Effects;

internal sealed class FxCurve(FxLife life,FxChannel channel,Action beforeEdit,Action update) : FrameworkElement
{
    public readonly record struct Key(float Time,float Value,float In,float Out,float Low,float Left=1f/3,float Right=1f/3)
    {
        public Key Shift(float time,float delta,float max)=>new(time,Math.Clamp(Value+delta,0,max),
            Math.Clamp(In+delta,0,max),Math.Clamp(Out+delta,0,max),Math.Clamp(Low+delta,0,max),Left,Right);
        public Key Scale(float scale,float max)=>new(Time,Math.Min(Value*scale,max),
            Math.Min(In*scale,max),Math.Min(Out*scale,max),Math.Min(Low*scale,max),Left,Right);
    }
    static readonly float[] DefaultTimes=[0,.25f,.5f,.75f,1];
    public float[] Values=>life.Keys(channel).Values;
    public float[] Times=>life.Keys(channel).Times??DefaultTimes;
    public int Selected {get;private set;}=1;
    public int Count=>selection.Count;
    public Action? Readout;
    public bool Advanced {get;init;}
    public bool Overlay {get;set;}=true;
    public bool Tangents {get;set;}=true;
    public bool Linked {get;set;}
    public bool Randomized=>life.Shapes.GetValueOrDefault(channel)?.Lower!=null;
    bool Custom=>life.Shapes.ContainsKey(channel);
    readonly float maximum=FxLife.Limit(channel);
    readonly HashSet<int> selection=[1];
    readonly Brush background=new SolidColorBrush(Color.FromRgb(23,25,29));
    readonly Pen grid=new(new SolidColorBrush(Color.FromRgb(52,58,68)),1);
    static readonly Brush[] ColorsByChannel=[Brushes.DeepSkyBlue,Brushes.MediumAquamarine,Brushes.SandyBrown,Brushes.Orchid];
    readonly Pen stroke=new(ColorsByChannel[(int)channel],1.8);
    enum Gesture { Idle, Key, In, Out, Lower, Box, Pan }
    Gesture drag;
    Point anchor,current;
    bool edited;
    double zoom=1;
    Vector pan;
    double W=>Math.Max(1,ActualWidth-14);
    double H=>Math.Max(1,ActualHeight-14);
    Point Project(float time,float value)=>new(7+pan.X+W*zoom*time,7+pan.Y+H*zoom*(1-value/maximum));
    Point Center(int i)=>Project(Times[i],Values[i]);
    float TimeAt(Point p)=>(float)((p.X-7-pan.X)/(W*zoom));
    float ValueAt(Point p)=>maximum*(float)(1-(p.Y-7-pan.Y)/(H*zoom));
    Point Handle(int i,bool outgoing)
    {
        var data=life.Handles(channel);
        int next=outgoing?i+1:i-1;
        float weight=(outgoing?data.OutWeight:data.InWeight)?[i]??1f/3;
        return Project(Times[i]+(Times[next]-Times[i])*weight,outgoing?data.Outgoing[i]:data.Incoming[i]);
    }
    void Changed(){InvalidateVisual();Readout?.Invoke();}
    public void ResetView(){zoom=1;pan=default;Changed();}
    void ClampPan()=>pan=new Vector(Math.Clamp(pan.X,W*(1-zoom),0),Math.Clamp(pan.Y,H*(1-zoom),0));
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if(!Advanced)return;
        var p=e.GetPosition(this);var old=zoom;
        zoom=Math.Clamp(zoom*Math.Pow(1.18,e.Delta/120d),1,16);
        pan+=(p-new Point(7,7)-pan)*(1-zoom/old);
        ClampPan();Changed();e.Handled=true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        dc.DrawRoundedRectangle(background,null,new Rect(RenderSize),3,3);
        ClampPan();
        int steps=Advanced?10*(int)Math.Ceiling(zoom):4;
        for(int i=0;i<=steps;i++)
        {
            float f=(float)i/steps;
            dc.DrawLine(grid,Project(f,0),Project(f,maximum));
            dc.DrawLine(grid,Project(0,f*maximum),Project(1,f*maximum));
        }
        void Line(FxChannel ch,Pen pen,bool lower=false)
        {
            var (values,times)=life.Keys(ch);times??=DefaultTimes;
            var shape=life.Handles(ch);
            float factor=maximum/FxLife.Limit(ch);
            Point At(int i,float time,float value)
            {
                if(lower)value=Math.Max(0,value-(values[i]-shape.Lower![i]));
                return Project(time,value*factor);
            }
            var line=new StreamGeometry();
            using(var path=line.Open())
            {
                path.BeginFigure(At(0,0,values[0]),false,false);
                for(int i=1;i<values.Length;i++)
                {
                    float span=times[i]-times[i-1];
                    path.BezierTo(At(i-1,times[i-1]+span*(shape.OutWeight?[i-1]??1f/3),shape.Outgoing[i-1]),
                        At(i,times[i]-span*(shape.InWeight?[i]??1f/3),shape.Incoming[i]),At(i,times[i],values[i]),true,false);
                }
            }
            line.Freeze();dc.DrawGeometry(null,pen,line);
        }
        if(Advanced && Overlay)
        {
            dc.PushOpacity(.5);
            foreach(var ch in Enum.GetValues<FxChannel>())if(ch!=channel)
                Line(ch,new Pen(ColorsByChannel[(int)ch],1.2));
            dc.Pop();
        }
        Line(channel,stroke);
        if(Randomized)
        {
            var low=life.Shapes[channel].Lower!;
            var lower=new Pen(stroke.Brush,1.5){DashStyle=DashStyles.Dash};
            Line(channel,lower,true);
            if(Advanced)for(int i=0;i<low.Length;i++)
            {
                var key=Project(Times[i],low[i]);
                dc.DrawLine(grid,key,Center(i));dc.DrawRectangle(background,stroke,new Rect(key.X-3,key.Y-3,6,6));
            }
        }
        if(Advanced && Tangents)
        {
            void Arm(bool outgoing)
            {
                var p=Handle(Selected,outgoing);
                dc.DrawLine(new Pen(Brushes.Gold,1),Center(Selected),p);
                dc.DrawEllipse(Brushes.Gold,null,p,4,4);
            }
            if(Selected>0)Arm(false);
            if(Selected<Values.Length-1)Arm(true);
        }
        for(int i=0;i<Values.Length;i++)
        {
            double r=Advanced?5:3.5;
            dc.DrawEllipse(selection.Contains(i)?Brushes.White:background,stroke,Center(i),r,r);
        }
        if(drag==Gesture.Box)dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(55,94,161,250)),stroke,new Rect(anchor,current));
        dc.Pop();
    }

    Key[] Data()
    {
        var h=life.Handles(channel);
        return Values.Select((v,i)=>new Key(Times[i],v,h.Incoming[i],h.Outgoing[i],h.Lower?[i]??v,
            h.InWeight?[i]??1f/3,h.OutWeight?[i]??1f/3)).ToArray();
    }
    bool Commit(Key[] keys,bool custom,bool random)
    {
        if(keys.Length is <2 or >32 || keys[0].Time!=0 || keys[^1].Time!=1)return false;
        for(int i=1;i<keys.Length;i++)if(keys[i].Time-keys[i-1].Time<.00001f)return false;
        if(!IsMouseCaptured || !edited)beforeEdit();edited=true;
        var times=keys.Select(k=>k.Time).ToArray();
        life.SetKeys(channel,keys.Select(k=>k.Value).ToArray(),times.SequenceEqual(DefaultTimes)?null:times,
            !custom && !random?null:new FxEnvelope
            {
                Incoming=keys.Select(k=>k.In).ToArray(),Outgoing=keys.Select(k=>k.Out).ToArray(),
                InWeight=keys.Any(k=>k.Left!=1f/3)?keys.Select(k=>k.Left).ToArray():null,
                OutWeight=keys.Any(k=>k.Right!=1f/3)?keys.Select(k=>k.Right).ToArray():null,
                Lower=random?keys.Select(k=>k.Low).ToArray():null
            });
        selection.RemoveWhere(i=>i>=keys.Length);
        Selected=Math.Min(Selected,keys.Length-1);
        if(selection.Count==0)selection.Add(Selected);
        if(!selection.Contains(Selected))Selected=selection.Min();
        update();Changed();return true;
    }
    public void Set(float[] values,float[] times)
    {
        Select(0);Commit(values.Select((v,i)=>new Key(times[i],v,v,v,v)).ToArray(),false,false);
    }
    public void SetLower(bool enabled)
    {
        if(enabled==Randomized)return;
        var keys=Data();
        if(enabled)for(int i=0;i<keys.Length;i++)keys[i]=keys[i] with {Low=keys[i].Value*.55f};
        Commit(keys,true,enabled);
    }
    public void AutoTangents()
    {
        var keys=Data();
        var (a,b)=FxLife.Slopes(life.Easing);
        for(int i=1;i<keys.Length;i++)
        {
            float span=(keys[i].Value-keys[i-1].Value)/3;
            keys[i-1]=keys[i-1] with {Out=keys[i-1].Value+a*span,Right=1f/3};
            keys[i]=keys[i] with {In=keys[i].Value-b*span,Left=1f/3};
        }
        Commit(keys,false,Randomized);
    }
    public void Select(int index,bool append=false)
    {
        if(!append)selection.Clear();
        if(append && selection.Contains(index) && selection.Count>1)selection.Remove(index);
        else selection.Add(index);
        Selected=selection.Contains(index)?index:selection.Min();Changed();
    }
    public void All(){selection.UnionWith(Enumerable.Range(0,Values.Length));Changed();}
    public void Adjust(float time,float value)
    {
        var keys=Data();
        float deltaT=time-Times[Selected],deltaV=value-Values[Selected];
        foreach(int i in selection)
        {
            if(i==0 || i==keys.Length-1)deltaT=0;
            else
            {
                if(!selection.Contains(i-1))deltaT=Math.Max(deltaT,Times[i-1]+.00002f-Times[i]);
                if(!selection.Contains(i+1))deltaT=Math.Min(deltaT,Times[i+1]-.00002f-Times[i]);
            }
        }
        if(deltaT==0 && deltaV==0)return;
        foreach(int i in selection)
        {
            float t=i==Selected && deltaT==time-Times[i]?time:keys[i].Time+deltaT;
            keys[i]=keys[i].Shift(t,deltaV,maximum);
            if(i==Selected)
            {
                float v=Math.Clamp(value,0,maximum);
                keys[i]=keys[i] with { Value=v,Low=Math.Min(v,keys[i].Low) };
            }
        }
        Commit(keys,Custom,Randomized);
    }
    public void HandleValue(float value,bool outgoing,float? weight=null)
    {
        var keys=Data();float v=Math.Clamp(value,0,maximum);var k=keys[Selected];
        float w=Math.Clamp(weight??(outgoing?k.Right:k.Left),.01f,.99f);
        k=outgoing?k with {Out=v,Right=w}:k with {In=v,Left=w};
        if(Linked && Selected>0 && Selected<keys.Length-1)
        {
            float left=(k.Time-keys[Selected-1].Time)*k.Left,right=(keys[Selected+1].Time-k.Time)*k.Right;
            float match=Math.Clamp(k.Value-(v-k.Value)*(outgoing?left/right:right/left),0,maximum);
            k=outgoing?k with {In=match}:k with {Out=match};
        }
        keys[Selected]=k;
        Commit(keys,true,Randomized);
    }
    public void Flatten()
    {
        var keys=Data();
        foreach(int index in selection)keys[index]=keys[index] with {In=keys[index].Value,Out=keys[index].Value};
        Commit(keys,true,Randomized);
    }
    public void Minimum(float value)
    {
        var keys=Data();
        keys[Selected]=keys[Selected] with {Low=Math.Clamp(value,0,keys[Selected].Value)};
        Commit(keys,true,true);
    }
    public void Delete()
    {
        var keys=Data().Where((_,i)=>i==0 || i==Values.Length-1 || !selection.Contains(i)).ToArray();
        if(keys.Length==Values.Length)return;
        Select(0);Commit(keys,Custom,Randomized);
    }
    public void Mirror(bool horizontal)
    {
        var keys=Data();
        if(horizontal)
        {
            int[] ids=selection.Order().ToArray();
            var old=keys.ToArray();
            for(int n=0;n<ids.Length;n++)
            {
                int a=ids[n],b=ids[^(n+1)];
                float time=a==0 || a==keys.Length-1?old[a].Time:old[ids[0]].Time+(old[ids[^1]].Time-old[b].Time);
                keys[a]=old[b] with {Time=time,In=old[b].Out,Out=old[b].In,Left=old[b].Right,Right=old[b].Left};
            }
        }
        else foreach(int i in selection)
        {
            var k=keys[i];float high=maximum-k.Low;
            keys[i]=new(k.Time,high,maximum-Math.Max(0,k.In-k.Value+k.Low),
                maximum-Math.Max(0,k.Out-k.Value+k.Low),maximum-k.Value,k.Left,k.Right);
        }
        Commit(keys,Custom,Randomized);
    }
    public bool Scale(float time,float value)
    {
        var keys=Data();float first=Times[selection.Min()];
        foreach(int i in selection)
        {
            float t=i==0 || i==keys.Length-1?Times[i]:first+(Times[i]-first)*time;
            keys[i]=keys[i].Scale(value,maximum) with {Time=t};
        }
        return Commit(keys,Custom,Randomized);
    }
    public sealed record Block(Key[] Keys,bool Custom,bool Random);
    public Block CopyAll()=>new(Data().Select(k=>k.Scale(1/maximum,1)).ToArray(),true,Randomized);
    public Block Copy()=>new(Data().Where((_,i)=>selection.Contains(i)).Select(k=>k.Scale(1/maximum,1)).ToArray(),Custom,Randomized);
    public void Replace(Block block)
    {
        var keys=block.Keys.Select(k=>k.Scale(maximum,maximum)).ToArray();
        if(!Commit(keys,block.Custom,block.Random))Paste(block,Times[Selected]);
    }
    public bool Paste(Block block,float time)
    {
        var keys=Data().ToList();
        var points=block.Keys;
        float start=Math.Clamp(time,0,Math.Max(0,1-(points[^1].Time-points[0].Time)));
        var pasted=new List<Key>();
        foreach(var p in points)
        {
            float t=start+(p.Time-points[0].Time);
            if(t>.99999f)t=1;
            if(t<.00001f)t=0;
            keys.RemoveAll(k=>Math.Abs(t-k.Time)<.00001f);
            var point=p.Scale(maximum,maximum) with {Time=t};
            keys.Add(point);pasted.Add(point);
        }
        keys.Sort((a,b)=>a.Time.CompareTo(b.Time));
        if(!Commit(keys.ToArray(),Custom||block.Custom,Randomized||block.Random))return false;
        selection.Clear();foreach(var p in pasted)selection.Add(keys.IndexOf(p));Selected=selection.Min();Changed();
        return true;
    }
    int Nearest(Point p)=>Enumerable.Range(0,Values.Length).MinBy(i=>(Center(i)-p).LengthSquared);
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();anchor=current=e.GetPosition(this);edited=false;
        int nearest=Nearest(anchor);
        bool add=Advanced && Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if(Advanced && Tangents && Selected>0 && (Handle(Selected,false)-anchor).Length<=7)drag=Gesture.In;
        else if(Advanced && Tangents && Selected<Values.Length-1 && (Handle(Selected,true)-anchor).Length<=7)drag=Gesture.Out;
        else if(e.ClickCount==2 && Values.Length<32)
        {
            float t=TimeAt(anchor);int i=Array.FindIndex(Times,v=>v>t);
            if(i>0 && t>Times[i-1]+.001f && t<Times[i]-.001f)
            {
                var keys=Data().ToList();
                float v=Math.Clamp(ValueAt(anchor),0,maximum);
                keys.Insert(i,new(t,v,v,v,Randomized?.55f*v:v));
                Commit(keys.ToArray(),Custom,Randomized);Select(i);
            }
            e.Handled=true;return;
        }
        else
        {
            if(Advanced && Randomized)
                for(int i=0;i<Values.Length;i++)
                    if((Project(Times[i],life.Shapes[channel].Lower![i])-anchor).Length<=6 && (Center(i)-anchor).Length>5)
                    { Select(i);drag=Gesture.Lower;break; }
            if(drag==Gesture.Idle)
            {
                if(Advanced && (Center(nearest)-anchor).Length>9)drag=Gesture.Box;
                else
                {
                    if(!selection.Contains(nearest) || add)Select(nearest,add);
                    else Selected=nearest;
                    drag=Gesture.Key;
                }
            }
        }
        CaptureMouse();Changed();e.Handled=true;
    }
    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        var p=e.GetPosition(this);int i=Nearest(p);
        if((p-Center(i)).Length<=9){Select(i);Delete();}
        else if(Advanced){drag=Gesture.Pan;anchor=p;CaptureMouse();}
        e.Handled=true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if(!IsMouseCaptured)return;
        current=e.GetPosition(this);float value=ValueAt(current);
        switch(drag)
        {
            case Gesture.Box:Changed();break;
            case Gesture.Pan:pan+=current-anchor;anchor=current;ClampPan();Changed();break;
            case Gesture.Key:Adjust(TimeAt(current),value);break;
            case Gesture.Lower:Minimum(value);break;
            case Gesture.In:case Gesture.Out:
                int next=Selected+(drag==Gesture.Out?1:-1);
                HandleValue(value,drag==Gesture.Out,(TimeAt(current)-Times[Selected])/(Times[next]-Times[Selected]));
                break;
        }
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if(drag==Gesture.Box)
        {
            var rect=new Rect(anchor,current);
            int[] ids=Enumerable.Range(0,Values.Length).Where(i=>rect.Contains(Center(i))).ToArray();
            if(ids.Length>0){selection.Clear();selection.UnionWith(ids);Selected=ids[0];}
        }
        ReleaseMouseCapture();
    }
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)=>ReleaseMouseCapture();
    protected override void OnLostMouseCapture(MouseEventArgs e){drag=Gesture.Idle;Changed();}
}
