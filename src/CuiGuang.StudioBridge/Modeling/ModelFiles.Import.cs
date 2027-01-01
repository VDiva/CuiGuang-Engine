using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.Json;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelFiles
{
    static readonly JsonSerializerOptions TimelineJson = new()
    {
        IncludeFields = true, IgnoreReadOnlyProperties = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
    // Inspect and preview every source clip even when the workbench cannot
    // represent the original skinning or animation channels for editing.
    internal static ModelRoot ReadSource(string path, ISet<string>? dependencies = null)
    {
        path = Path.GetFullPath(path);
        using var file = File.OpenRead(path);
        var folder = Path.GetDirectoryName(path)!;
        long remaining = (128L << 20) - file.Length;
        if (remaining < 0) throw new InvalidDataException("工作台支持最大 128 MiB 的模型。");
        var context = ReadContext.Create(uri =>
        {
            var name = Uri.UnescapeDataString(uri);
            if (Path.IsPathRooted(name) || name.Contains(':') || name.Split('/', '\\').Contains(".."))
                throw new InvalidDataException("模型只能引用所在目录及其子目录内的文件。");
            var target = Path.GetFullPath(name,folder);
            var local = Path.GetRelativePath(folder,target);
            if (Path.IsPathRooted(local) || local.Split(Path.DirectorySeparatorChar)[0] == "..")
                throw new InvalidDataException("模型引用了目录外的文件。");
            for (var part = target; part != null && part != folder; part = Path.GetDirectoryName(part))
                if (File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("模型不能引用链接文件或目录。");
            using var source = File.OpenRead(target);
            if ((remaining -= source.Length) < 0) throw new InvalidDataException("模型及其外部资源超过 128 MiB。");
            var data = new byte[checked((int)source.Length)];
            source.ReadExactly(data);
            dependencies?.Add(target);
            return new ArraySegment<byte>(data);
        });
        return context.ReadSchema2(file);
    }

    static ModelDocument ReadGltf(string path, bool staticMesh, string? expectedFbxHash = null)
    {
        var glb = ReadSource(path);
        var extras = glb.Extras as JsonObject;
        if (expectedFbxHash != null && (extras?["cuiguangFbxHash"] is not JsonValue value ||
            !value.TryGetValue<string>(out var hash) || hash != expectedFbxHash))
            throw new InvalidDataException("FBX 文件与工作台缓存不匹配。");
        var doc = new ModelDocument();
        int? fps = staticMesh ? null : extras?["cuiguangFps"]?.GetValue<int>();
        if (fps != null) doc.Fps = fps.Value;
        var scene = glb.DefaultScene ?? glb.LogicalScenes.FirstOrDefault() ?? throw new InvalidDataException("缺少模型场景。");
        var meshes = Node.Flatten(scene).Where(n => n.Mesh != null).ToArray();
        var uvSets = ReadMaterials(glb, doc, meshes.Any(n => n.Mesh.Primitives.Any(p => p.Material == null)));
        var skin = staticMesh ? null : meshes.FirstOrDefault()?.Skin;
        if (!staticMesh)
        {
            if (meshes.Any(n => n.Skin != skin))
                throw new ModelFeaturesException("请分别导入使用不同骨架的网格和静态网格。");
            if (skin == null && glb.LogicalAnimations.Count != 0)
                throw new ModelFeaturesException("工作台当前只支持骨骼动画，请先将节点动画烘焙到骨架。");
        }
        var rigNodes = skin?.Joints.ToList() ?? [];
        Matrix4x4 bind = skin != null ? ReadRig(skin, doc, rigNodes) : Matrix4x4.Identity;
        if (!staticMesh) doc.Physics = CuiGuang.Core.ModelPhysics.Read(glb, doc.Bones.Count);
        if (skin != null && extras?["cuiguangPoses"] is JsonArray poses)
        {
            if (poses.Count > 256) throw new ModelFeaturesException("姿势数量超过工作台限制。");
            doc.Poses = poses.Deserialize<List<ModelStoredPose>>(TimelineJson) ?? [];
        }
        foreach (var node in meshes)
        {
            if (node.GetGpuInstancing() != null) throw new InvalidDataException("请先将实例转换为独立网格。");
            var transform = skin == null ? node.WorldMatrix : bind;
            bool reverse = transform.GetDeterminant() < 0;
            var order = ReadOrder(node.Mesh);
            int firstVertex = doc.Vertices.Count, firstFace = doc.FaceCount;
            int limit = order.IsEmpty ? ModelDocument.MaxVertices : ModelDocument.MaxVertices + 3 * ModelDocument.MaxFaces;
            var shared = new Dictionary<(Accessor, Accessor?, Accessor?, Accessor?, Accessor?, Accessor?), int>();
            foreach (var prim in node.Mesh.Primitives)
            {
                if (!staticMesh && prim.MorphTargetsCount != 0) throw new ModelFeaturesException("请先将形态键烘焙为网格。");
                if (!staticMesh && (prim.GetVertexAccessor("JOINTS_2") != null || prim.GetVertexAccessor("WEIGHTS_2") != null))
                    throw new ModelFeaturesException("工作台最多支持每个顶点绑定八根骨骼。");
                int slot = prim.Material?.LogicalIndex ?? doc.Materials.Count - 1;
                var position = prim.GetVertexAccessor("POSITION")
                    ?? throw new InvalidDataException("网格缺少顶点坐标。");
                var coords = prim.GetVertexAccessor("TEXCOORD_" + uvSets[slot]);
                var jointData = skin == null ? null : prim.GetVertexAccessor("JOINTS_0");
                var weightData = skin == null ? null : prim.GetVertexAccessor("WEIGHTS_0");
                // External glTFs may use the same attributes with different index buffers.
                var extraJointData = skin == null ? null : prim.GetVertexAccessor("JOINTS_1");
                var extraWeightData = skin == null ? null : prim.GetVertexAccessor("WEIGHTS_1");
                if ((extraJointData == null) != (extraWeightData == null))
                    throw new InvalidDataException("蒙皮网格第二组关节索引和权重不完整。");
                var key = (position, coords, jointData, weightData, extraJointData, extraWeightData);
                if (!order.IsEmpty || !shared.TryGetValue(key, out int start))
                {
                    start = doc.Vertices.Count;
                    shared[key] = start;
                    if (position.Count > limit - start) throw new InvalidDataException("导入模型超过 25 万顶点。");
                    var positions = position.AsVector3Array();
                    var uv = coords?.AsVector2Array();
                    var joints = jointData?.AsVector4Array();
                    var weights = weightData?.AsVector4Array();
                    var extraJoints = extraJointData?.AsVector4Array();
                    var extraWeights = extraWeightData?.AsVector4Array();
                    if (skin != null && (joints == null || weights == null))
                        throw new InvalidDataException("蒙皮网格缺少关节索引或权重。");
                    for (int i = 0; i < positions.Count; i++)
                    {
                        doc.Vertices.Add(Vector3.Transform(positions[i], transform));
                        doc.UV.Add(uv?[i] ?? default);
                        doc.Weights.Add(skin == null ? ModelWeight.Rigid(0) : Weight(joints![i], weights![i],
                            extraJoints?[i] ?? default, extraWeights?[i] ?? default));
                    }
                }
                int before = doc.FaceCount;
                foreach (var (a, b, c) in prim.GetTriangleIndices())
                {
                    if (doc.FaceCount == ModelDocument.MaxFaces) throw new InvalidDataException("导入模型超过 50 万三角面。");
                    doc.Indices.Add(start + a);
                    doc.Indices.Add(start + (reverse ? c : b));
                    doc.Indices.Add(start + (reverse ? b : c));
                    doc.FaceMaterials.Add(slot);
                }
                if (before == doc.FaceCount) throw new InvalidDataException("仅支持三角面网格，请先转换点和线。");
            }
            if (!order.IsEmpty) RestoreOrder(doc, firstVertex, firstFace, order);
        }
        if (skin != null && glb.LogicalAnimations.Count > 0)
        {
            int remaining = ModelDocument.MaxRotations;
            doc.Clips.Clear();
            foreach (var clip in glb.LogicalAnimations)
            {
                var settings = clip.Extras as JsonObject;
                var rate = settings?["cuiguangFps"]?.GetValue<int>() ?? fps;
                var action = new ModelAction
                {
                    Name = string.IsNullOrWhiteSpace(clip.Name) ? $"Clip {doc.Clips.Count + 1}" : clip.Name,
                    Fps = rate ?? 24,
                    EndFrame = Math.Max(1, settings?["cuiguangEndFrame"]?.GetValue<int>() ?? 1)
                };
                doc.Clips.Add(action);
                if (settings?["cuiguangEvents"] is JsonArray events)
                    action.Events = events.Deserialize<List<ModelActionEvent>>(TimelineJson) ?? [];
                if (settings?["cuiguangExpressions"] is JsonObject expressions)
                    action.Expressions = expressions.Deserialize<Dictionary<string, SortedDictionary<int,float>>>(TimelineJson) ?? [];
                doc.ActiveClip = doc.Clips.Count - 1;
                try
                {
                    ReadKeys(clip, rigNodes, doc, rate.HasValue, remaining);
                }
                catch (ModelFeaturesException e)
                {
                    // Never open a partially editable document that could lose
                    // other clips on save. The caller can preview the original.
                    throw new ModelFeaturesException($"动作「{action.Name}」无法编辑。{e.Message}");
                }
                remaining -= action.Keys.Count * rigNodes.Count;
            }
            doc.ActiveClip = 0;
        }
        return doc;
    }

    static ReadOnlySpan<int> ReadOrder(Mesh mesh)
    {
        var views = mesh.LogicalParent.LogicalBufferViews;
        if (mesh.Extras is not JsonObject extras || extras[OrderKey] is not JsonValue index ||
            !index.TryGetValue<int>(out int id) || (uint)id >= views.Count || views[id].Name != OrderKey)
            return [];
        var bytes = views[id].Content;
        if (bytes.Count < 8 || bytes.Count % 4 != 0) throw new InvalidDataException("工作台网格顺序数据无效。");
        return MemoryMarshal.Cast<byte,int>(bytes.AsSpan());
    }

    static void RestoreOrder(ModelDocument doc, int firstVertex, int firstFace, ReadOnlySpan<int> order)
    {
        // Validate the map against the actual geometry. Never merge distinct
        // attributes or weld adjacent parts merely because positions coincide.
        int count = order[0], faces = order[1], expanded = doc.Vertices.Count - firstVertex;
        if (count <= 0 || count > ModelDocument.MaxVertices - firstVertex || faces != doc.FaceCount - firstFace ||
            order.Length != 2 + expanded + faces)
            throw new InvalidDataException("工作台网格顺序与顶点或三角面数量不匹配。");
        var vertices = order.Slice(2, expanded);
        var source = new int[count];
        Array.Fill(source, -1);
        for (int i = 0; i < expanded; i++)
        {
            int id = vertices[i], current = firstVertex + i;
            if ((uint)id >= count) throw new InvalidDataException("工作台顶点索引越界。");
            int previous = source[id];
            if (previous >= 0 && (doc.Vertices[current] != doc.Vertices[previous] ||
                doc.UV[current] != doc.UV[previous] || doc.Weights[current] != doc.Weights[previous]))
                throw new InvalidDataException("工作台共享顶点的坐标或权重不一致。");
            source[id] = current;
        }
        if (source.Contains(-1)) throw new InvalidDataException("工作台顶点顺序不完整。");
        void Reorder<T>(List<T> values)
        {
            var compact = source.Select(i => values[i]).ToArray();
            values.RemoveRange(firstVertex, expanded);
            values.AddRange(compact);
        }
        Reorder(doc.Vertices);
        Reorder(doc.UV);
        Reorder(doc.Weights);
        var indices = new int[faces * 3];
        var slots = new int[faces];
        Array.Fill(slots, -1);
        for (int i = 0; i < faces; i++)
        {
            int face = order[2 + expanded + i];
            if ((uint)face >= faces || slots[face] != -1) throw new InvalidDataException("工作台三角面顺序无效。");
            slots[face] = doc.FaceMaterials[firstFace+i];
            for (int k = 0; k < 3; k++)
                indices[3*face+k] = firstVertex + vertices[doc.Indices[3*(firstFace+i)+k] - firstVertex];
        }
        for (int i = 0; i < faces; i++) doc.FaceMaterials[firstFace+i] = slots[i];
        for (int i = 0; i < indices.Length; i++) doc.Indices[3*firstFace+i] = indices[i];
    }

    static ModelWeight Weight(Vector4 ids, Vector4 w, Vector4 extra, Vector4 ew)
    {
        if (w == default && ew == default) throw new ModelFeaturesException("模型包含未绑定的顶点。");
        return ModelWeight.From([(int)ids.X, (int)ids.Y, (int)ids.Z, (int)ids.W,
                (int)extra.X, (int)extra.Y, (int)extra.Z, (int)extra.W],
            [w.X, w.Y, w.Z, w.W, ew.X, ew.Y, ew.Z, ew.W]);
    }

    // Every joint's inverse bind followed by its rest transform must give
    // the same mesh-to-model transform. A posed rest scene cannot be flattened.
    static Matrix4x4 ReadRig(Skin skin, ModelDocument doc, List<Node> joints)
    {
        if (skin.JointsCount == 0) throw new InvalidDataException("模型缺少关节。");
        if (skin.JointsCount > ModelDocument.MaxBones) throw new ModelFeaturesException("工作台最多支持 256 根骨骼。");
        // Keep animated or transformed armature pivots after the weighted
        // joints. Their original joint indices and local axes stay intact.
        var animated = skin.LogicalParent.LogicalAnimations.SelectMany(a => a.Channels)
            .Select(c => c.TargetNode).ToHashSet();
        var known = joints.ToHashSet();
        foreach (var joint in skin.Joints)
            for (var parent = joint.VisualParent; parent != null; parent = parent.VisualParent)
            {
                if (known.Contains(parent)) break;
                if (!animated.Contains(parent) && parent.LocalMatrix == Matrix4x4.Identity) continue;
                known.Add(parent);
                joints.Add(parent);
                if (joints.Count > ModelDocument.MaxBones) throw new ModelFeaturesException("骨架包含辅助节点后超过 256 根骨骼。");
            }
        var lookup = joints.Select((node, id) => (node, id)).ToDictionary(p => p.node, p => p.id);
        Matrix4x4 bind = default;
        for (int i = 0; i < joints.Count; i++)
        {
            var node = joints[i];
            if (i < skin.JointsCount)
            {
                var (_, inverseBind) = skin.GetJoint(i);
                var placement = inverseBind * node.WorldMatrix;
                if (i == 0) bind = placement;
                else for (int row = 0; row < 4; row++)
                    for (int col = 0; col < 4; col++)
                        if (MathF.Abs(placement[row,col] - bind[row,col]) > 1e-4f)
                            throw new ModelFeaturesException("骨架当前姿态与绑定姿态不符，请先恢复绑定姿态。");
            }
            int parent = -1;
            for (var p = node.VisualParent; p != null; p = p.VisualParent)
                if (lookup.TryGetValue(p, out int id)) { parent = id; break; }
            var head = node.WorldMatrix.Translation;
            var tail = node.VisualChildren.FirstOrDefault(lookup.ContainsKey)?.WorldMatrix.Translation ?? head;
            if (Vector3.DistanceSquared(head,tail) < 1e-12f)
                tail = head + (parent < 0 ? Vector3.UnitY * .25f : (head - joints[parent].WorldMatrix.Translation) * .5f);
            if (Vector3.DistanceSquared(head,tail) < 1e-12f) tail = head + Vector3.UnitY * .25f;
            if (node.Extras is JsonObject extras && extras["cuiguangTail"] is JsonArray { Count: 3 } saved)
                tail = new(saved[0]!.GetValue<float>(), saved[1]!.GetValue<float>(), saved[2]!.GetValue<float>());
            var rest = node.LocalTransform.GetDecomposed();
            if (!Matrix4x4.Invert(node.WorldMatrix, out _)) throw new ModelFeaturesException("骨骼绑定变换不可逆。");
            for (int row = 0; row < 4; row++)
                for (int col = 0; col < 4; col++)
                    if (MathF.Abs(node.LocalMatrix[row,col] - rest.Matrix[row,col]) > 1e-4f)
                        throw new ModelFeaturesException("骨架含剪切，请先应用变换。");
            doc.Bones.Add(new(string.IsNullOrWhiteSpace(node.Name) ? $"Bone.{i+1:000}" : node.Name, parent, head, tail)
                { RestScale = rest.Scale, RestRotation = rest.Rotation });
        }
        return bind;
    }
}
