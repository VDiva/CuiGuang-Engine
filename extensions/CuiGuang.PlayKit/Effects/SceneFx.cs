using System.Numerics;
using System.Windows;
using System.Windows.Media;

namespace CuiGuang.PlayKit.Effects;

/// <summary>Transparent world-space overlay. Draw uses the same camera matrix and clock as the game view.</summary>
internal sealed class SceneFx : FrameworkElement
{
    readonly FxPainter painter=new();
    readonly List<(float Time,Vector3 Origin)> history=[];
    readonly List<FxParticle> particles=[];
    FxGraph graph=Default();
    Matrix4x4 matrix;
    float clock,phase;
    double focal;

    public SceneFx()
    {
        IsHitTestVisible=false; ClipToBounds=true; Focusable=false;
    }

    static FxGraph Default()
    {
        var g=new FxGraph { Duration=12 };
        var r=g.Add("萤屑",FxStyle.Spark);
        r.Emit.Burst=4; r.Emit.Duration=g.Duration; r.Emit.Rate=14; r.Emit.Radius=.34f;
        r.Emit.Lifetime=.82f; r.Emit.Speed=.65f; r.Emit.Spread=47; r.Emit.Y=.1f;
        r.Move.Curl=.09f; r.Move.Gravity=.25f; r.Draw.Scale=.052f;
        r.Life.Start="#FFF3A4"; r.Life.End="#4BEBDA";
        r.Life.Opacity=[.35f,.88f,.6f,.28f,0];
        return g;
    }

    public void Load(string? file)
    {
        SetGraph(file==null?null:FxGraph.Load(file));
    }

    public void SetGraph(FxGraph? effect)
    {
        graph=effect??Default();
        history.Clear(); particles.Clear();InvalidateVisual();
    }

    public void Draw(Matrix4x4 viewProjection,Vector3 origin,float seconds)
    {
        matrix=viewProjection;
        if(!float.IsFinite(seconds) || !float.IsFinite(origin.LengthSquared()))
        {
            particles.Clear();history.Clear();InvalidateVisual();return;
        }
        clock=Math.Max(0,seconds);
        if(history.Count>0)
        {
            var last=history[^1];
            if(clock<last.Time || Vector3.DistanceSquared(last.Origin,origin)>16) history.Clear();
            else if(last.Time==clock) history.RemoveAt(history.Count-1);
        }
        history.Add((clock,origin));
        // Keep one extra frame for interpolation at the largest allowed particle age.
        while(history.Count>2 && (history[1].Time<clock-10 || history.Count>1600)) history.RemoveAt(0);
        phase=clock%graph.Duration;
        particles.Clear();particles.AddRange(FxSampler.At(graph,phase));
        InvalidateVisual();
    }

    Vector3 Birth(FxParticle particle)
    {
        float when=clock-particle.Age;
        if(when<=history[0].Time) return history[0].Origin;
        int lo=0,hi=history.Count-1;
        while(hi-lo>1)
        {
            int mid=(lo+hi)/2;
            if(history[mid].Time>when) hi=mid;else lo=mid;
        }
        var a=history[lo];var b=history[hi];
        return Vector3.Lerp(a.Origin,b.Origin,Math.Clamp((when-a.Time)/(b.Time-a.Time),0,1));
    }

    internal static Point? Project(Matrix4x4 matrix,Vector3 point,double width,double height)
    {
        Vector4 v=Vector4.Transform(new Vector4(point,1),matrix);
        if(!(v.W>.0001f && v.Z>=0 && v.Z<=v.W && Math.Abs(v.X)<=2*v.W && Math.Abs(v.Y)<=2*v.W)
            || !float.IsFinite(v.W))return null;
        return new Point((1+v.X/v.W)*width*.5,(1-v.Y/v.W)*height*.5);
    }

    double Unit(Vector3 pos)
    {
        float w=pos.X*matrix.M14+pos.Y*matrix.M24+pos.Z*matrix.M34+matrix.M44;
        return Math.Min(focal/Math.Max(w,.0001f),ActualHeight);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if(ActualWidth<1 || ActualHeight<1 || particles.Count==0 || history.Count==0)return;
        // The length of the second clip-space column gives the vertical projection scale for either camera mode.
        focal=new Vector3(matrix.M12,matrix.M22,matrix.M32).Length()*ActualHeight*.5;
        if(!double.IsFinite(focal))return;
        painter.Render(dc,particles,phase,Birth,p=>Project(matrix,p,ActualWidth,ActualHeight),Unit,RenderSize);
    }
}
