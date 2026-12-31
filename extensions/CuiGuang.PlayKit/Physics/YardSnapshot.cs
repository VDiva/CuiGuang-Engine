using System.IO;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using CuiGuang.Core;
using static CuiGuang.PlayKit.Physics.WorkshopWorld;

namespace CuiGuang.PlayKit.Physics;

internal sealed partial class YardModel
{
    // Bake object-local geometry. Pivots and rotations remain editable in the main editor.
    public Scene Snapshot(Vector3 eye, Vector3 forward)
    {
        Update();
        var scene = World.Create(false);
        scene.Objects.RemoveAll(o=>o.Source is not (World.Light or World.Camera));
        scene.Name = "物理工坊快照";
        var camera = scene.Objects.Single(o=>o.Source==World.Camera);
        camera.Position = eye;
        camera.Rotation = new Vector3(MathF.Atan2(forward.Y,MathF.Sqrt(forward.X*forward.X+forward.Z*forward.Z)),
            MathF.Atan2(forward.X,-forward.Z),0) / GameObject.Rad;
        scene.Objects.Single(o=>o.Source==World.Light).Rotation=new(53,-42,0);
        var objects = new Dictionary<Part,GameObject>();
        GameObject Create(string label,Vector3 position)
        {
            var o = new GameObject($"{label} {scene.Objects.Count-1:000}") { Position=position, Source="model" };
            scene.Objects.Add(o);
            return o;
        }
        foreach(var p in world.Parts)
        {
            if (p.Shape==Form.Cloth) continue;
            string label=p.Kind switch
            {
                Role.Vehicle => p.Shape==Form.Wheel ? "车轮" : "车身",
                Role.Ground=>"地基",Role.Crate=>"木箱",Role.Shard=>"木箱碎片",Role.Door=>"闸门",
                Role.Plate=>"压力板", Role.Lift=>"升降台", Role.Lid=>"宝箱盖",
                Role.Chain=>p.Shape==Form.Box ? "横梁" : p.Size.X>.5f ? "吊锤" : "链节",
                Role.Brick=>p.Shape switch { Form.Crystal=>"晶体",Form.Capsule=>"胶囊",_=>"球体" },
                _=>"场地构件"
            };
            var o=Create(label,p.Position);
            objects[p]=o;
            var axes=Matrix4x4.CreateFromQuaternion(p.Rotation);
            var x=new Vector3(axes.M11,axes.M12,axes.M13);
            var y=new Vector3(axes.M21,axes.M22,axes.M23);
            var z=new Vector3(axes.M31,axes.M32,axes.M33);
            float pitchCos=MathF.Sqrt(z.X*z.X+z.Z*z.Z);
            float yaw=pitchCos<1e-6f ? 0 : MathF.Atan2(z.X,z.Z);
            Vector3 right=new(MathF.Cos(yaw),0,-MathF.Sin(yaw));
            o.Rotation=new Vector3(MathF.Atan2(-z.Y,pitchCos),yaw,
                MathF.Atan2(-Vector3.Dot(y,right),Vector3.Dot(x,right))) / GameObject.Rad;
            foreach(var part in visuals[p].Group.Children.Cast<GeometryModel3D>())
                o.Meshes.Add(Bake(part,Vector3.Zero));

            // Core supports spheres and world-axis-aligned boxes. Avoid enclosing slopes and
            // swinging doors in a larger collider that would silently block adjoining space.
            static bool Aligned(Vector3 axis)
            {
                var a=Vector3.Abs(axis);
                return a.X+a.Y+a.Z < 1.0001f;
            }
            if (p.Shape==Form.Sphere || (p.Shape==Form.Box && Aligned(x) && Aligned(y) && Aligned(z)))
                o.Add(new ColliderComponent { Static=true, Size=p.Size,
                    Shape=p.Shape==Form.Sphere ? CollisionShape.Sphere : CollisionShape.Box });
        }
        foreach(var pair in objects.Where(kv=>kv.Key.Shape==Form.Wheel))
            if(!scene.Reparent(pair.Value,objects[world.Chassis]))
                throw new InvalidDataException("无法保留轮胎变换");

        var cloth=root.Children.OfType<GeometryModel3D>().Single(m=>ReferenceEquals(m.Geometry,sail));
        var pivot=world.Cloth[0,0].Position;
        var flag=Create("旗布",pivot);
        flag.Meshes.Add(Bake(cloth,pivot));
        flag.Meshes.Add(Bake(cloth,pivot,reverse:true));
        foreach(var segment in root.Children.OfType<GeometryModel3D>().Where(m=>links.Contains(m.Transform)))
        {
            var t=segment.Transform.Value;
            var pos=new Vector3((float)t.OffsetX,(float)t.OffsetY,(float)t.OffsetZ);
            Create("链索",pos).Meshes.Add(Bake(segment,pos));
        }
        // Thin floor markings share the ground pivot. Projected shadows belong to the preview only.
        var ground=objects.Single(pair=>pair.Key.Kind==Role.Ground).Value;
        var stripes = root.Children.OfType<GeometryModel3D>().Where(m=>m.IsFrozen).Select(line=>Bake(line,ground.Position));
        var verts=new List<Vertex>();
        var triangles=new List<int>();
        foreach(var stripe in stripes)
        {
            foreach(int i in stripe.Indices) triangles.Add(verts.Count+i);
            verts.AddRange(stripe.Vertices);
        }
        if(verts.Count>0)
            ground.Meshes.Add(new Mesh(verts.ToArray(),triangles.ToArray(),new CuiGuang.Core.Material("场地标线")));
        return scene;
    }

    static Mesh Bake(GeometryModel3D part,Vector3 pivot,bool reverse=false)
    {
        var geometry=(MeshGeometry3D)part.Geometry;
        var material=(DiffuseMaterial)(reverse ? part.BackMaterial : part.Material);
        var c=((SolidColorBrush)material.Brush).Color;
        Vector4 tint=new(c.R/255f,c.G/255f,c.B/255f,1);
        var positions=geometry.Positions.Select(v=>{
            var p=part.Transform.Transform(v);
            return new Vector3((float)p.X,(float)p.Y,(float)p.Z)-pivot;
        }).ToArray();
        var normals=new Vector3[positions.Length];
        int[] indices=geometry.TriangleIndices.ToArray();
        if(reverse) Array.Reverse(indices);
        for(int i=0;i<indices.Length;i+=3)
        {
            int a=indices[i],b=indices[i+1],d=indices[i+2];
            var normal=Vector3.Cross(positions[b]-positions[a],positions[d]-positions[a]);
            normals[a]+=normal; normals[b]+=normal; normals[d]+=normal;
        }
        var vertices=new Vertex[positions.Length];
        for(int i=0;i<vertices.Length;i++)
        {
            var n=normals[i].LengthSquared()>1e-18f ? Vector3.Normalize(normals[i]) : Vector3.UnitY;
            vertices[i]=new Vertex(positions[i],n,tint,Vector2.Zero);
        }
        return new Mesh(vertices,indices,new CuiGuang.Core.Material($"工坊色 #{c.R:X2}{c.G:X2}{c.B:X2}"));
    }
}
