using System.Numerics;
using System.Windows;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;
using Vector = System.Windows.Vector;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelView
{
    public Matrix4x4? DropTransform;
    public bool PhysicsGuides;
    public int ActiveVolume;
    public Vector3[] GoalPoints = [];
    public Matrix4x4[]? PartnerPose;
    public (string Name, float Phase)? Cue;
    public int CueBone;
    public CuiGuang.PlayKit.Effects.FxParticle[] CueParticles = [];

    void ApplyDropTransform()
    {
        if (DropTransform is not {} drop) return;
        for (int i = 0; i < vertices.Length; ++i) vertices[i] = Vector3.Transform(vertices[i], drop);
        for (int i = 0; i < matrices.Length; ++i) matrices[i] *= drop;
    }

    void DrawMotionGuides(DrawingContext dc)
    {
        if (doc == null) return;
        if (PhysicsGuides) DrawPhysics(dc);
        foreach (var target in GoalPoints)
        {
            var p = Project(target);
            var pen = new Pen(B("#8BFDCC"), 2);
            dc.DrawEllipse(null, pen, p, 8, 8);
            dc.DrawLine(pen, p - new Vector(13,0), p + new Vector(13,0));
            dc.DrawLine(pen, p - new Vector(0,13), p + new Vector(0,13));
        }
        if (PartnerPose is {} partner && partner.Length == doc.Bones.Count)
        {
            var lines = new Pen(B("#BC76EACA"), 4);
            for (int i = 0; i < partner.Length; i++)
            {
                var b = doc.Bones[i];
                var p = Project(Vector3.Transform(b.Head, partner[i]));
                var q = Project(Vector3.Transform(b.Tail, partner[i]));
                dc.DrawLine(lines, p, q);
                dc.DrawEllipse(B("#173133"), new Pen(B("#9AF1D0"), 1.6), p, 4, 4);
            }
        }
        if (CueParticles.Length > 0 && (uint)CueBone < matrices.Length)
        {
            var origin = Vector3.Transform(doc.Bones[CueBone].Tail, matrices[CueBone]);
            foreach (var particle in CueParticles)
            {
                var point = origin + particle.Position();
                if (!float.IsFinite(point.LengthSquared() + particle.Radius + particle.Opacity)) continue;
                var color = particle.Color;
                double radius = Math.Clamp(particle.Radius*Zoom, .5, 120);
                var brush = new SolidColorBrush(Color.FromArgb((byte)(Math.Clamp(particle.Opacity,0,1)*230),
                    (byte)(color>>16),(byte)(color>>8),(byte)color));
                dc.DrawEllipse(brush,null,Project(point),radius,radius);
            }
        }
        if (Cue is {} cue && (uint)CueBone < matrices.Length)
        {
            var p = Joint(CueBone).B;
            double amount = Math.Clamp(cue.Phase, 0, 1);
            dc.PushOpacity(1 - amount*amount);
            var color = B("#FFCF74");
            var pen = new Pen(color, 2);
            double radius = 10 + amount * 36;
            dc.DrawEllipse(null, pen, p, radius, radius);
            for (int k = 0; k < 12; ++k)
            {
                var v = new Vector(Math.Cos(k*Math.PI/6), Math.Sin(k*Math.PI/6));
                dc.DrawLine(pen, p + v*(radius+3), p + v*(radius+9));
            }
            var label = new FormattedText(cue.Name, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"), 13, color, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            label.MaxTextWidth = Math.Max(64, ActualWidth - 44);
            label.MaxLineCount = 1;
            label.Trimming = TextTrimming.CharacterEllipsis;
            var start = new Point(Math.Clamp(p.X + 20, 10, Math.Max(10, ActualWidth - label.Width - 30)), Math.Max(10, p.Y - 47));
            dc.DrawRoundedRectangle(B("#E518202A"), null, new(start - new Vector(7,4), new Size(label.Width + 14, label.Height + 8)), 5, 5);
            dc.DrawText(label, start);
            dc.Pop();
        }
    }

    void DrawPhysics(DrawingContext dc)
    {
        var settings = doc!.Physics;
        var ground = new Pen(B("#98559CBE"), 1.5);
        float range = Span * .45f;
        var basePoint = new Vector3(Center.X, settings.Floor, Center.Z);
        for (int i = -5; i <= 5; ++i)
        {
            var x = Vector3.UnitX * range;
            var z = Vector3.UnitZ * range;
            dc.DrawLine(ground, Project(basePoint - x + z*i/5), Project(basePoint + x + z*i/5));
            dc.DrawLine(ground, Project(basePoint - z + x*i/5), Project(basePoint + z + x*i/5));
        }
        var m = DropTransform ?? Matrix4x4.Identity;
        Point At(Vector3 p) => Project(Vector3.Transform(p, m));
        // Project sampled rings rather than a fixed screen ellipse so depth and orientation stay legible.
        void Ring(Pen pen, Vector3 center, Vector3 a, Vector3 b)
        {
            var last = At(center + a);
            for (int i = 1; i <= 32; ++i)
            {
                float r = i * MathF.Tau / 32;
                var next = At(center + MathF.Cos(r)*a + MathF.Sin(r)*b);
                dc.DrawLine(pen, last, next);
                last = next;
            }
        }
        for (int index = 0; index < settings.Colliders.Count; index++)
        {
            var shape = settings.Colliders[index];
            var pen = new Pen(B(index == ActiveVolume ? "#82F4B6" : "#8791CDE4"), index == ActiveVolume ? 1.75 : 1);
            var h = shape.Size * .5f;
            var c = shape.Center;
            if (shape.Shape == CollisionShape.Box)
            {
                var corners = new Point[8];
                for (int i = 0; i < 8; i++)
                    corners[i] = At(c + new Vector3((i&1)==0 ? -h.X : h.X, (i&2)==0 ? -h.Y : h.Y, (i&4)==0 ? -h.Z : h.Z));
                for (int i = 0; i < 8; i++)
                    for (int bit = 1; bit < 8; bit *= 2)
                        if ((i&bit) == 0) dc.DrawLine(pen, corners[i], corners[i|bit]);
            }
            else
            {
                var x = h.X * Vector3.UnitX;
                var z = h.X * Vector3.UnitZ;
                var y = h.X * Vector3.UnitY;
                var axis = (h.Y - h.X) * Vector3.UnitY;
                if (axis != Vector3.Zero)
                {
                    Ring(pen, c-axis, x, z);
                    foreach (var v in new[]{ x, -x, z, -z }) dc.DrawLine(pen, At(c-axis+v), At(c+axis+v));
                }
                Ring(pen,c+axis,x,z);
                foreach (var dir in new[]{ x,z })
                {
                    for (int s = -1; s <= 1; s += 2)
                    {
                        var last = At(c + s*axis + dir);
                        for (int k = 1; k <= 16; k++)
                        {
                            float a = MathF.PI * k / 16;
                            var next = At(c + s*axis + MathF.Cos(a)*dir + s*MathF.Sin(a)*y);
                            dc.DrawLine(pen,last,next);
                            last = next;
                        }
                    }
                }
            }
        }
        foreach (var j in settings.Joints)
        {
            if ((uint)j.Bone >= doc.Bones.Count) continue;
            var (a,b) = Joint(j.Bone);
            var v = b-a;
            double r = Math.Clamp(j.Radius*Zoom, 1.5, 1500);
            var pen = new Pen(B(j.Mode switch
            {
                ModelJointMode.Strand => "#BBD29CFF", ModelJointMode.Cloth => "#BAF29772", _ => "#9DA7E0FA"
            }), 1.5);
            var normal = new Vector(v.Y, -v.X) * (r/Math.Max(.001,v.Length));
            dc.DrawEllipse(null,pen,a,r,r);
            dc.DrawEllipse(null,pen,b,r,r);
            dc.DrawLine(pen,a+normal,b+normal);
            dc.DrawLine(pen,a-normal,b-normal);
        }
    }
}
