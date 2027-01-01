using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using SharpGLTF.Schema2;

namespace CuiGuang.Modeling;

internal static partial class FbxWriter
{
    sealed partial class Export
    {
        sealed class Cluster
        {
            public readonly List<int> Indices = [];
            public readonly List<double> Weights = [];
        }

        // Material primitives in an editor GLB may share original control
        // points. Retain that topology, without welding coincident vertices.
        static ReadOnlySpan<int> OriginalOrder(Mesh mesh, int expanded, int faces)
        {
            const string key = "cuiguangMeshOrder";
            if (mesh.Extras is not JsonObject extras || extras[key] is not JsonValue value ||
                !value.TryGetValue<int>(out int index)) return [];
            var view = mesh.LogicalParent.LogicalBufferViews[index];
            var data = MemoryMarshal.Cast<byte,int>(view.Content.AsSpan());
            if (view.Name != key || data.Length != 2 + expanded + faces || data[0] < 1 || data[0] > expanded || data[1] != faces)
                throw new InvalidDataException("FBX 网格顺序数据无效。");
            return data;
        }

        void WriteMesh(Node node)
        {
            var mesh = node.Mesh;
            long id = Id();
            string name = mesh.Name ?? node.Name ?? $"Mesh{mesh.LogicalIndex}";
            var geometry = objects.Add("Geometry", id, Name(name,"Geometry"), "Mesh");
            geometry.Add("GeometryVersion",124);
            Link(id, nodes[node]);
            var clusters = Enumerable.Range(0, node.Skin?.JointsCount ?? 0).Select(_ => new Cluster()).ToArray();
            int expanded = mesh.Primitives.Sum(p => p.GetVertexAccessor("POSITION").Count);
            int faces = mesh.Primitives.Sum(p => p.GetTriangleIndices().Count());
            if (expanded > 2_000_000 || faces is <= 0 or > 2_000_000)
                throw new InvalidDataException("FBX 需要有效的三角形网格，最多支持 200 万面。");
            var order = OriginalOrder(mesh, expanded, faces);
            int count = order.IsEmpty ? expanded : order[0];
            var positions = new double[count * 3];
            var normals = new double[count * 3];
            var uv = new double[count * 2];
            var colors = new double[count * 4];
            var written = new bool[count];
            var indices = new int[faces * 3];
            var slots = new int[faces];
            var materials = new Dictionary<int,int>();
            // Single-mesh workbench files store extra, as-yet unpainted slots.
            if (model.LogicalMeshes.Count == 1)
            {
                foreach (var material in model.LogicalMaterials)
                {
                    materials.Add(material.LogicalIndex, materials.Count);
                    Link(MaterialId(material), nodes[node]);
                }
            }
            bool hasUv = false, hasColor = false, hasNormals = true;
            int vertex = 0, polygon = 0;
            foreach (var primitive in mesh.Primitives)
            {
                if (primitive.MorphTargetsCount != 0)
                    throw new InvalidDataException("FBX 导出暂不支持形态键，请先另存为 GLB。");
                var mat = primitive.Material;
                int mid = mat?.LogicalIndex ?? -1;
                if (materials.TryAdd(mid,materials.Count)) Link(MaterialId(mat), nodes[node]);
                var points = primitive.GetVertexAccessor("POSITION").AsVector3Array();
                var ns = primitive.GetVertexAccessor("NORMAL")?.AsVector3Array();
                var tex = primitive.GetVertexAccessor("TEXCOORD_0")?.AsVector2Array();
                var tint = primitive.GetVertexAccessor("COLOR_0")?.AsColorArray(1);
                hasNormals &= ns != null;
                hasColor |= tint != null;
                hasUv |= tex != null;
                var ids = new int[points.Count];
                var sets = new List<(IReadOnlyList<Vector4> bones,IReadOnlyList<Vector4> weights)>();
                if (node.Skin != null)
                {
                    for (int set = 0; primitive.GetVertexAccessor($"JOINTS_{set}") is { } bones; set++)
                        sets.Add((bones.AsVector4Array(), primitive.GetVertexAccessor($"WEIGHTS_{set}").AsVector4Array()));
                }
                for (int i = 0; i < points.Count; i++, vertex++)
                {
                    int k = ids[i] = order.IsEmpty ? vertex : order[2+vertex];
                    if (written[k]) continue;
                    written[k] = true;
                    var xyz = points[i];
                    var normal = ns?[i] ?? Vector3.UnitY;
                    var st = tex?[i] ?? default;
                    var color = tint?[i] ?? Vector4.One;
                    for (int c = 0; c < 3; c++)
                    {
                        positions[k*3+c] = xyz[c];
                        normals[k*3+c] = normal[c];
                    }
                    uv[k*2] = st.X;
                    uv[k*2+1] = 1d - st.Y;
                    for (int c = 0; c < 4; c++) colors[k*4+c] = color[c];
                    foreach (var (bones,weights) in sets)
                    {
                        var joints = bones[i];
                        var influence = weights[i];
                        for (int j = 0; j < 4; j++)
                        {
                            if (influence[j] <= 0) continue;
                            var cluster = clusters[(int)joints[j]];
                            cluster.Indices.Add(k);
                            cluster.Weights.Add(influence[j]);
                        }
                    }
                }
                foreach (var (a,b,c) in primitive.GetTriangleIndices())
                {
                    int f = order.IsEmpty ? polygon : order[2+expanded+polygon];
                    slots[f] = materials[mid];
                    indices[3*f] = ids[a];
                    indices[3*f+1] = ids[b];
                    indices[3*f+2] = ids[c];
                    polygon++;
                }
            }
            geometry.Add("Vertices",positions);
            var polygons = (int[])indices.Clone();
            for (int i = 2; i < polygons.Length; i+=3) polygons[i] = ~polygons[i];
            geometry.Add("PolygonVertexIndex",polygons);
            var layer = new Element("Layer",0);
            layer.Add("Version",100);
            Element Channel(string type, string mapping, string reference, string name = "")
            {
                var data = geometry.Add("LayerElement"+type, 0);
                data.Add("Version", type == "Normal" ? 101 : 102);
                data.Add("Name",name);
                data.Add("MappingInformationType",mapping);
                data.Add("ReferenceInformationType",reference);
                var link = layer.Add("LayerElement");
                link.Add("Type","LayerElement"+type);
                link.Add("TypedIndex",0);
                return data;
            }
            if (hasNormals) Channel("Normal","ByVertice","Direct").Add("Normals",normals);
            if (hasUv)
            {
                var channel = Channel("UV","ByPolygonVertex","IndexToDirect","UVMap");
                channel.Add("UV",uv);
                channel.Add("UVIndex",indices);
            }
            if (hasColor) Channel("Color","ByVertice","Direct","Color").Add("Colors",colors);
            Channel("Material","ByPolygon","IndexToDirect").Add("Materials",slots);
            geometry.Children.Add(layer);
            if (node.Skin != null) WriteSkin(node, id, clusters);
        }

        static double[] Matrix(Matrix4x4 m) =>
        [
            m.M11, m.M12, m.M13, m.M14,
            m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34,
            m.M41, m.M42, m.M43, m.M44
        ];

        void WriteSkin(Node node, long geometry, Cluster[] clusters)
        {
            long id = Id();
            var skin = objects.Add("Deformer", id, Name(node.Skin.Name,"Deformer"), "Skin");
            skin.Add("Version",101);
            skin.Add("Link_DeformAcuracy",50d);
            skin.Add("SkinningType","Linear");
            Link(id, geometry);
            var bind = new Dictionary<Node,Matrix4x4>();
            void AddRest(Node n)
            {
                while (n != null && bind.TryAdd(n,n.WorldMatrix)) n = n.VisualParent;
            }
            AddRest(node);
            for (int i = 0; i < clusters.Length; i++)
            {
                var (joint, inverse) = node.Skin.GetJoint(i);
                AddRest(joint);
                if (!Matrix4x4.Invert(inverse, out var rest)) throw new InvalidDataException("FBX 绑定矩阵不可逆。");
                var link = rest * node.WorldMatrix;
                bind[joint] = link;
                long cluster = Id();
                var item = objects.Add("Deformer", cluster, Name(joint.Name,"SubDeformer"), "Cluster");
                item.Add("Version",100);
                item.Add("UserData","","");
                item.Add("Indexes",clusters[i].Indices.ToArray());
                item.Add("Weights",clusters[i].Weights.ToArray());
                item.Add("Transform",Matrix(inverse));
                item.Add("TransformLink",Matrix(link));
                Link(cluster,id);
                Link(nodes[joint],cluster);
            }
            var pose = objects.Add("Pose", Id(), Name("BindPose","Pose"), "BindPose");
            pose.Add("Type","BindPose");
            pose.Add("Version",100);
            pose.Add("NbPoseNodes",bind.Count);
            foreach (var (joint,matrix) in bind)
            {
                var item = pose.Add("PoseNode");
                item.Add("Node", nodes[joint]);
                item.Add("Matrix", Matrix(matrix));
            }
        }
    }
}
