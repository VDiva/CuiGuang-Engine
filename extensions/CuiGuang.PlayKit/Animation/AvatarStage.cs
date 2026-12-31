using System.Numerics;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace CuiGuang.PlayKit.Animation;

/// <summary>Rigid plates aligned to the 3D joint chain. Reuses frozen geometry and the model pool.</summary>
internal sealed class AvatarStage
{
    readonly Model3DGroup pieces = new();
    readonly PerspectiveCamera camera = new() { UpDirection = new Vector3D(0,1,0), NearPlaneDistance = .05, FarPlaneDistance = 45 };
    readonly Dictionary<int, Material> palette = [];
    readonly Dictionary<float, MeshGeometry3D> forms = [];
    readonly MeshGeometry3D box = Hull(1, true);
    int count;
    // Baking also samples this stage on the bridge's non-UI thread.
    Viewport3D? view;
    public Viewport3D View => view ??= CreateView();
    public double Orbit = 54;
    public bool Bones;
    internal Action<MeshGeometry3D, Matrix4x4, int>? SamplePart { get; init; }

    Viewport3D CreateView()
    {
        var viewport = new Viewport3D { ClipToBounds = true, IsHitTestVisible = false, Camera = camera };
        var lighting = new Model3DGroup();
        lighting.Children.Add(new AmbientLight(Color.FromRgb(86, 92, 111)));
        lighting.Children.Add(new DirectionalLight(Color.FromRgb(204, 210, 217), new Vector3D(-.68, -1, -.7)));
        lighting.Children.Add(new DirectionalLight(Color.FromRgb(75, 152, 157), new Vector3D(.45, -.2, 1)));
        lighting.Freeze();
        viewport.Children.Add(new ModelVisual3D { Content = lighting });
        viewport.Children.Add(new ModelVisual3D { Content = pieces });
        return viewport;
    }

    // Unit height along Y. Faceted rings give each hard surface a light-catching bevel.
    static MeshGeometry3D Hull(float top, bool square = false)
    {
        int n = square ? 4 : 10;
        var geometry = new MeshGeometry3D();
        (double Y, double R)[] rings = square
            ? [(0, Math.Sqrt(2)), (1, Math.Sqrt(2))]
            : [(0, .72), (.11, 1), (.9, top), (1, top * .73)];
        Point3D At(int i, int j)
        {
            double angle = (i + .5) * Math.Tau / n;
            return new Point3D(Math.Cos(angle) * rings[j].R, rings[j].Y, Math.Sin(angle) * rings[j].R);
        }
        void Tri(Point3D a, Point3D b, Point3D c)
        {
            var norm = Vector3D.CrossProduct(b - a, c - a); norm.Normalize();
            foreach (var p in new[] { a, b, c })
            {
                geometry.TriangleIndices.Add(geometry.Positions.Count);
                geometry.Positions.Add(p); geometry.Normals.Add(norm);
            }
        }
        for (int i = 0; i < n; i++)
        {
            Tri(new Point3D(0, 0, 0), At(i,0), At(i + 1,0));
            for (int j = 0; j < rings.Length - 1; j++)
            {
                Tri(At(i,j), At(i,j+1), At(i+1,j));
                Tri(At(i+1,j), At(i,j+1), At(i+1,j+1));
            }
            Tri(new Point3D(0, 1, 0), At(i + 1, rings.Length - 1), At(i, rings.Length - 1));
        }
        geometry.Freeze();
        return geometry;
    }
    Material Shade(int rgb)
    {
        if (palette.TryGetValue(rgb, out var material)) return material;
        var color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        var group = new MaterialGroup();
        group.Children.Add(new DiffuseMaterial(new SolidColorBrush(color)));
        if (rgb == 0x74ffdf || rgb == 0xffce7a)
            group.Children.Add(new EmissiveMaterial(new SolidColorBrush(color)));
        group.Freeze(); palette[rgb] = group;
        return group;
    }
    void Draw(MeshGeometry3D mesh, Vector3 origin, Vector3 x, Vector3 y, Vector3 z, int color)
    {
        if (SamplePart != null)
        {
            // Calibration slabs and contact shadows belong to the preview, not the character.
            if (mesh != box && color != 0x101d28)
                SamplePart(mesh, new Matrix4x4(x.X,x.Y,x.Z,0, y.X,y.Y,y.Z,0, z.X,z.Y,z.Z,0, origin.X,origin.Y,origin.Z,1), color);
            return;
        }
        if (count == pieces.Children.Count)
            pieces.Children.Add(new GeometryModel3D { Transform = new MatrixTransform3D() });
        var model = (GeometryModel3D)pieces.Children[count++];
        if (model.Geometry != mesh) model.Geometry = mesh;
        var mat = Shade(color);
        if (model.Material != mat) model.Material = mat;
        ((MatrixTransform3D)model.Transform).Matrix = new Matrix3D(
            x.X,x.Y,x.Z,0, y.X,y.Y,y.Z,0, z.X,z.Y,z.Z,0, origin.X,origin.Y,origin.Z,1);
    }
    void Slab(float x, float y, float z, float sx, float sy, float sz, int color) =>
        Draw(box, new(x, y - sy, z), new(sx * .5f, 0, 0), new(0, sy, 0), new(0, 0, sz * .5f), color);
    void Tube(Vector3 a, Vector3 b, float r, int rgb, float taper = 1, float depth = 1)
    {
        if (!forms.TryGetValue(taper, out var mesh)) forms[taper] = mesh = Hull(taper);
        var direction = b - a;
        if (direction.LengthSquared() < 1e-9f) return;
        var up = Vector3.Normalize(direction);
        var side = Vector3.Normalize(Vector3.Cross(up, Math.Abs(up.Z) < .94f ? Vector3.UnitZ : Vector3.UnitY));
        var forward = Vector3.Cross(side, up);
        Draw(mesh, a, side * r, direction, forward * (r * depth), rgb);
    }
    void Ball(Vector3 center, float radius, int rgb) =>
        Tube(center - Vector3.UnitY * radius * .75f, center + Vector3.UnitY * radius * .75f, radius, rgb);

    public void Frame(TrainingRig rig, GlbPlayback? imported = null)
    {
        count = 0;
        double angle = Orbit * Math.PI / 180;
        double focus = rig.Fallen == null ? 1.03 : .77;
        double range = rig.Fallen == null ? 4 : 4.82;
        double x = range * Math.Sin(angle), z = range * Math.Cos(angle);
        camera.Position = new Point3D(x, focus + 1.07, z);
        camera.LookDirection = new Vector3D(-x, -1.07, -z);
        double aspect = view is { ActualHeight: > 0 } ? view.ActualWidth / view.ActualHeight : 1.3;
        camera.FieldOfView = Math.Clamp(2 * Math.Atan(Math.Max(1.39, aspect * 1.34) / 4.1) * 180 / Math.PI, 20, 115);

        if (imported is { Retarget: false })
        {
            var pose = imported.Original;
            Vector3 At(int i) => (pose.World[i].Position - imported.Center) * (2 / imported.Size) + Vector3.UnitY;
            for (int i = 0; i < pose.Rig.Count; i++)
            {
                int parent = pose.Rig[i].Parent;
                if (parent >= 0) Tube(At(parent), At(i), .019f, 0x52c9bc, .22f);
                Ball(At(i), i == 0 ? .033f : .018f, i == 0 ? 0xffce7a : 0xe5f4fa);
            }
            while (pieces.Children.Count > count) pieces.Children.RemoveAt(pieces.Children.Count - 1);
            return;
        }

        // Moving calibration marks visualize extracted travel while the camera follows the actor.
        foreach (int side in new[] { -1, 1 })
        {
            float h = side < 0 ? rig.StepHeight : 0;
            Slab(side * .73f, h, 0, 1.458f, h + .12f, 3.5f, side < 0 ? 0x203342 : 0x192b3a);
            Slab(side * 1.42f, h + .002f, 0, .011f, .006f, 3.49f, 0x438c91);
            Slab(side * .021f, h + .002f, 0, .012f, .004f, 3.49f, 0x528092);
            for (int k = 0; k < 7; k++)
            {
                float offset = (k * .5f - rig.Travel.Z % .5f) + .5f;
                Slab(side * .715f, h + .001f, offset % 3.5f - 1.75f, 1.42f, .002f, .009f, 0x305160);
            }
            Slab(side * .73f, h + .001f, 0, .008f, .002f, 3.49f, 0x305160);
        }
        const int steel = 0x2e445a, black = 0x142135, gold = 0xe8ae64, white = 0xdee6e0, glow = 0x74ffdf;
        bool armor = rig.Gear.Get(rig.Body, "Chest")?.Item == "翡翠甲";
        int coat = armor ? 0x238780 : 0xc05e3d;
        int trim = armor ? 0x64cdb4 : 0xf2b660;
        Vector3 P(string name) => rig.Point(name);
        if (Bones)
        {
            var skeleton = rig.Body.Rig;
            for (int i = 0; i < skeleton.Count; i++)
            {
                var p = P(skeleton[i].Name);
                if (i > 0) Tube(P(skeleton[skeleton[i].Parent].Name), p, .029f, 0x69cbc8, .18f);
                Ball(p, .033f, i == 0 ? 0xffce7a : white);
            }
        }
        else
        {
            var hip = P("Pelvis"); var chest = P("Chest"); var neck = P("Neck"); var head = P("Head");
            var spine = P("Spine");
            var up = Vector3.Normalize(neck - chest);
            var lateral = Vector3.Normalize(P("RShoulder") - P("LShoulder"));
            var gaze = rig.Fallen != null ? Vector3.Normalize(Vector3.Cross(lateral, up))
                : Vector3.Transform(Vector3.UnitZ, rig.Body.World[rig.Body.Rig["Head"]].Rotation);
            Tube(hip - up * .077f, spine, .177f, black, .79f, .72f);
            Tube(spine - up * .055f, chest + up * .083f, .145f, coat, 1.48f, .76f);
            Tube(spine - up * .073f, spine - up * .01f, .175f, gold, 1, .72f);
            Tube(chest, neck + up * .065f, .09f, steel);
            Tube(neck - up * .057f, neck + up * .023f, .119f, trim, .95f);
            Tube(head - up * .123f, head + up * .133f, .117f, white, 1.08f, 1.05f);
            var visor = head + gaze * .067f;
            Tube(visor - up * .028f, visor + up * .048f, .109f, black, 1, .87f);
            var line = visor + gaze * .095f;
            Tube(line - lateral * .046f, line + lateral * .046f, .012f, glow);
            Tube(head + up * .083f, head + up * .143f, .139f, coat, .79f);
            foreach (string side in TrainingRig.Sides)
            {
                var a = P(side + "Shoulder"); var b = P(side + "Elbow"); var c = P(side + "Hand");
                var h = P(side + "Hip"); var k = P(side + "Knee"); var f = P(side + "Foot"); var toe = P(side + "Toe");
                Tube(a, b, .079f, steel, .75f);
                Tube(a + up * .049f, Vector3.Lerp(a, b, .34f), armor ? .112f : .087f, armor ? white : coat, .93f);
                Ball(b, .07f, black);
                Tube(b, c, .08f, coat, .66f);
                Tube(Vector3.Lerp(b, c, .73f), Vector3.Lerp(b, c, .9f), .063f, gold);
                Ball(c, .067f, steel);
                Tube(h, k, .097f, steel, .76f);
                Tube(h, Vector3.Lerp(h, k, .37f), .104f, coat, .94f);
                Ball(k, .083f, black);
                Tube(k, f, .083f, white, .72f);
                Tube(Vector3.Lerp(k, f, .61f), Vector3.Lerp(k, f, .74f), .077f, trim);
                Tube(f + Vector3.UnitY * .055f, f - Vector3.UnitY * .084f, .073f, black);
                Tube(f - Vector3.UnitY * .044f, toe, .067f, black, .81f);
                if (rig.Fallen == null)
                {
                    float floor = (side == "L" ? rig.StepHeight : 0) + .003f;
                    Tube(new(f.X, floor, f.Z + .04f), new(f.X, floor + .002f, f.Z + .04f), .105f, 0x101d28, 1, 1.74f);
                }
            }
        }
        if (rig.Fallen == null && rig.Gear.Get(rig.Body, "Hand") is { } sword)
        {
            var hand = sword.World.Position;
            var blade = Vector3.Transform(Vector3.UnitZ, sword.World.Rotation);
            var guard = Vector3.Transform(Vector3.UnitY, sword.World.Rotation);
            var basePoint = hand + blade * .123f;
            Tube(hand - blade * .127f, basePoint, .024f, gold);
            Tube(basePoint - guard * .093f, basePoint + guard * .093f, .027f, gold);
            Tube(basePoint, basePoint + blade * .624f, .042f, 0x54b9b1, .05f);
            Tube(basePoint + guard * .031f, basePoint + blade * .624f, .009f, glow, .18f);
        }
        while (pieces.Children.Count > count) pieces.Children.RemoveAt(pieces.Children.Count - 1);
    }
}
