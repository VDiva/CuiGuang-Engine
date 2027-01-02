using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    sealed class WorldGraphic : Graphic2DComponent
    {
        // The camera-dependent mesh is generated on the render thread.
        internal override Mesh? Geometry => null;
    }

    sealed class VisualGeometry
    {
        public readonly GameObject Proxy = new("Visual");
        public readonly WorldGraphic Graphic = new();
        public readonly MaterialSlot Slot = new() { DoubleSided = true };
        public Vector3[] Points = [];
        public float[] Fade = [];
        public Vertex[] Vertices = [];
        public int[] Indices = [];
        public (int Count,int Seed,float Width,float Depth,float BladeWidth,float BladeHeight) GrassKey;
        public Mesh? Grass;
        public TerrainPatch? Terrain;
        public VisualGeometry() => Proxy.MaterialSlots[0] = Slot;
    }

    readonly ConditionalWeakTable<GameObject,List<VisualGeometry>> _visualGeometry = new();
    static readonly Material RibbonMaterial = new("Ribbon");
    static readonly Material GrassMaterial = new("Grass",.84f,Kind:(int)SurfaceModel.Foliage);

    void QueueVisual(AirFlowComponent? air, GameObject owner, VisualComponent visual, int index, RenderFrame frame, uint passes)
    {
        var cache = _visualGeometry.GetValue(owner,static _ => []);
        while (cache.Count <= index) cache.Add(new());
        var style = cache[index];
        var slot = style.Slot;
        var world = owner.World;
        var eyeAxis = new Vector3(frame.View.M13,frame.View.M23,frame.View.M33);
        Mesh? mesh;
        string texture = "";
        bool grass = false, stream = false;
        uint flags = 1;
        switch (visual)
        {
            case TerrainRendererComponent terrain:
                QueueTerrain(owner,terrain,style.Terrain ??= new(),frame,passes);
                return;
            case BillboardComponent sign:
            {
                var facing = eyeAxis;
                Vector3 right;
                if (sign.LockY)
                {
                    facing.Y = 0;
                    if (facing.LengthSquared() < 1e-8f) facing = Vector3.UnitZ;
                    facing = Vector3.Normalize(facing);
                    right = Vector3.Cross(Vector3.UnitY,facing);
                }
                else right = new(frame.View.M11,frame.View.M21,frame.View.M31);
                var up = Vector3.Cross(facing,right);
                right *= sign.Width * Vector3.TransformNormal(Vector3.UnitX,world).Length();
                up *= sign.Height * Vector3.TransformNormal(Vector3.UnitY,world).Length();
                world = new(right.X,right.Y,right.Z,0, up.X,up.Y,up.Z,0, facing.X,facing.Y,facing.Z,0,
                    world.M41,world.M42,world.M43,1);
                mesh = SpriteRendererComponent.UnitQuad;
                texture = sign.Texture;
                slot.Tint = sign.Tint;
                slot.Emission = sign.Intensity;
                style.Graphic.SortingOrder = sign.SortingOrder;
                break;
            }
            case LineRendererComponent line:
                mesh = Ribbon(style,owner,frame,eyeAxis,line,null);
                world = Matrix4x4.Identity;
                texture = line.Texture;
                slot.Tint = line.Tint;
                slot.Emission = line.Intensity;
                style.Graphic.SortingOrder = line.SortingOrder;
                stream = true;
                break;
            case TrailRendererComponent trail:
                mesh = Ribbon(style,owner,frame,eyeAxis,null,trail);
                world = Matrix4x4.Identity;
                texture = trail.Texture;
                slot.Tint = trail.Tint;
                slot.Emission = trail.Intensity;
                style.Graphic.SortingOrder = trail.SortingOrder;
                stream = true;
                break;
            case FoliagePatchComponent patch:
                if (patch.Count <= 0 || !(patch.BladeWidth > 0 && patch.BladeHeight > 0) ||
                    patch.CullDistance > 0 && Vector3.DistanceSquared(frame.CameraPosition,world.Translation) >
                        patch.CullDistance*patch.CullDistance) return;
                grass = true;
                mesh = GrassBlades(air,style,patch,world,frame.Time,out stream);
                slot.Tint = patch.Tint;
                slot.Emission = 0;
                if (patch.CastShadows) flags = passes | LocalCaster;
                break;
            default: return;
        }
        if (mesh == null || !Matrix4x4.Invert(world,out var inverse)) return;
        slot.AlphaMode = grass ? MaterialAlphaMode.Mask : MaterialAlphaMode.Blend;
        slot.Tint *= owner.Tint;
        slot.Emission = Math.Clamp(slot.Emission,0,1000);
        slot.Albedo = Atlas(frame.AssetRoot,texture);
        style.Proxy.Meshes.Clear();
        style.Proxy.Meshes.Add(mesh);
        var gpu = PrepareMesh(style.Proxy,0,mesh,stream);
        TriangleCount += mesh.Indices.Length / 3;
        QueueMesh(style.Proxy,0,gpu,IsSelected(owner),world,Matrix4x4.Transpose(inverse),null,flags,slot,
            grass ? SurfaceModel.Foliage : SurfaceModel.Standard,grass ? null : style.Graphic);
    }

    static Mesh? Ribbon(VisualGeometry style, GameObject owner, RenderFrame frame, Vector3 eyeAxis,
        LineRendererComponent? line, TrailRendererComponent? trail)
    {
        int count = line?.Path.Length ?? trail!.History.Count;
        float radius = .5f * (line?.Width ?? trail!.Width);
        if (count == 0 || !(radius > 0)) return null;
        if (style.Points.Length <= count)
        {
            style.Points = new Vector3[count+1];
            style.Fade = new float[count+1];
        }
        int n = 0;
        float length = 0;
        void Add(Vector3 p, float fade)
        {
            if (n > 0)
            {
                float step = Vector3.Distance(style.Points[n-1],p);
                if (step < 1e-6f) { style.Fade[n-1] = fade; return; }
                length += step;
            }
            style.Points[n] = p;
            style.Fade[n++] = fade;
        }
        if (line != null)
        {
            foreach (var point in line.Path) Add(Vector3.Transform(point,owner.World),1);
            if (line.Loop && n > 2) Add(style.Points[0],1);
        }
        else
        {
            if (!(trail!.Lifetime > 0)) return null;
            foreach (var sample in trail.History)
                Add(sample.Position,Math.Clamp(1-(float)(trail.Time-sample.Time)/trail.Lifetime,0,1));
            Add(owner.WorldPosition,1);
        }
        if (n < 2 || !float.IsFinite(length)) return null;
        if (style.Indices.Length != (n-1)*6)
        {
            style.Vertices = new Vertex[n*2];
            style.Indices = new int[(n-1)*6];
            for (int i = 0; i < n-1; ++i)
            {
                var indices = style.Indices.AsSpan(i*6,6);
                int v = 2*i;
                indices[0] = v; indices[1] = v+1; indices[2] = v+2;
                indices[3] = v+1; indices[4] = v+3; indices[5] = v+2;
            }
        }
        float along = 0;
        Vector3 last = default;
        bool closed = n > 3 && style.Points[0] == style.Points[n-1];
        for (int i = 0; i < n; i++)
        {
            Vector3 p = style.Points[i];
            Vector3 prev = style.Points[i > 0 ? i-1 : closed ? n-2 : 0];
            Vector3 next = style.Points[i+1 < n ? i+1 : closed ? 1 : n-1];
            Vector3 eye = frame.Projection.M44 == 1 ? eyeAxis : frame.CameraPosition-p;
            if (eye.LengthSquared() < 1e-10f) eye = eyeAxis;
            eye = Vector3.Normalize(eye);
            Vector3 side = Vector3.Cross(eye,next-prev);
            if (side.LengthSquared() < 1e-10f) side = i > 0 ? last : new(frame.View.M11,frame.View.M21,frame.View.M31);
            if (Vector3.Dot(side,last) < 0) side = -side;
            last = Vector3.Normalize(side);
            if (i > 0) along += Vector3.Distance(p,prev);
            var color = new Vector4(1,1,1,style.Fade[i]);
            var offset = last * (radius * style.Fade[i]);
            style.Vertices[2*i] = new(p-offset,eye,color,new(along/length,0));
            style.Vertices[2*i+1] = new(p+offset,eye,color,new(along/length,1));
        }
        return new(style.Vertices,style.Indices,RibbonMaterial);
    }

    Mesh GrassBlades(AirFlowComponent? air, VisualGeometry style, FoliagePatchComponent patch, Matrix4x4 world, float time, out bool stream)
    {
        int count = Math.Min(16384,patch.Count);
        var key = (count,patch.Seed,patch.Width,patch.Depth,patch.BladeWidth,patch.BladeHeight);
        if (style.Grass == null || style.GrassKey != key)
        {
            var rng = new Random(patch.Seed);
            var vertices = new Vertex[count*5];
            var indices = new int[count*9];
            ReadOnlySpan<int> template = [0,1,2, 1,3,2, 2,3,4];
            for (int i = 0; i < count; i++)
            {
                var foot = new Vector3((rng.NextSingle()-.5f)*patch.Width,0,(rng.NextSingle()-.5f)*patch.Depth);
                float angle = MathF.Tau*rng.NextSingle();
                var direction = new Vector3(MathF.Sin(angle),0,MathF.Cos(angle));
                var side = Vector3.Cross(direction,Vector3.UnitY)*(.5f*patch.BladeWidth);
                var rise = Vector3.UnitY*(patch.BladeHeight*(.55f+.65f*rng.NextSingle()));
                var lean = direction * (.25f*rise.Y);
                var normal = Vector3.Normalize(Vector3.UnitY+.45f*direction);
                float shade = .7f+.3f*rng.NextSingle();
                Vector4 root = new(new Vector3(.48f*shade),1), mid = new(new Vector3(shade),1);
                int v = i*5;
                vertices[v] = new(foot-side,normal,root,new(0,1));
                vertices[v+1] = new(foot+side,normal,root,new(1,1));
                var waist = foot+.6f*rise+.25f*lean;
                vertices[v+2] = new(waist-.65f*side,normal,mid,new(.2f,.4f));
                vertices[v+3] = new(waist+.65f*side,normal,mid,new(.8f,.4f));
                vertices[v+4] = new(foot+rise+lean,normal,Vector4.One,new(.5f,0));
                for (int j=0; j<9; j++) indices[i*9+j] = v+template[j];
            }
            style.GrassKey = key;
            style.Grass = new(vertices,indices,GrassMaterial);
        }
        stream = false;
        // Keep distant patches on the immutable vertex path when a local
        // airflow volume is the only source. Include the half-blade root width.
        if (air!=null)
        {
            var x = Vector3.Abs(Vector3.TransformNormal(Vector3.UnitX,world));
            var z = Vector3.Abs(Vector3.TransformNormal(Vector3.UnitZ,world));
            var span = x*(MathF.Abs(patch.Width)+patch.BladeWidth)+z*(MathF.Abs(patch.Depth)+patch.BladeWidth);
            var gap = Vector3.Abs(2*(world.Translation-_airMin)-_airSize)-(_airSize+span);
            if (gap.X>0 || gap.Y>0 || gap.Z>0) air=null;
        }
        if ((_winds.Count == 0 && air==null) || !Matrix4x4.Invert(world,out var inverse)) return style.Grass;
        stream = true;
        var original = style.Grass.Vertices;
        if (style.Vertices.Length != original.Length) style.Vertices = new Vertex[original.Length];
        var output = style.Vertices;
        for (int i = 0; i < original.Length; i += 5)
        {
            var foot = Vector3.Transform(original[i].Position,world);
            if (air==null || !air.TryGetVelocity(foot,out var wind))
            {
                wind = default;
                foreach (var (center,axis,zone) in _winds)
                    wind += WindField.Evaluate(foot,time,center,axis,zone);
            }
            var offset = Vector3.TransformNormal(wind,inverse)*original[i+4].Position.Y;
            for (int j = 0; j < 5; ++j)
            {
                var v = original[i+j];
                output[i+j] = v with { Position = v.Position + offset * (j < 2 ? 0 : j < 4 ? .3f : 1) };
            }
        }
        return new(output,style.Grass.Indices,GrassMaterial);
    }
}
