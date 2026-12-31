using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelFiles
{
    static ModelDocument ReadGltf(string path, bool staticMesh, string? expectedFbxHash = null)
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
            return new ArraySegment<byte>(data);
        });
        var glb = context.ReadSchema2(file);
        var extras = glb.Extras as JsonObject;
        if (expectedFbxHash != null && (extras?["cuiguangFbxHash"] is not JsonValue value ||
            !value.TryGetValue<string>(out var hash) || hash != expectedFbxHash))
            throw new InvalidDataException("FBX 文件与工作台缓存不匹配。");
        var doc = new ModelDocument();
        var fps = staticMesh ? null : extras?["cuiguangFps"];
        if (fps != null) doc.Fps = fps.GetValue<int>();
        var scene = glb.DefaultScene ?? glb.LogicalScenes.FirstOrDefault() ?? throw new InvalidDataException("缺少模型场景。");
        var meshes = Node.Flatten(scene).Where(n => n.Mesh != null).ToArray();
        var uvSets = ReadMaterials(glb, doc, meshes.Any(n => n.Mesh.Primitives.Any(p => p.Material == null)));
        var skin = staticMesh ? null : meshes.FirstOrDefault()?.Skin;
        if (!staticMesh)
        {
            if (glb.LogicalAnimations.Count > 1)
                throw new ModelFeaturesException("工作台一次只能编辑一个动作，请先将所需片段单独导出。");
            if (meshes.Any(n => n.Skin != skin))
                throw new ModelFeaturesException("请分别导入使用不同骨架的网格和静态网格。");
            if (skin == null && glb.LogicalAnimations.Count != 0)
                throw new ModelFeaturesException("工作台当前只支持骨骼动画，请先将节点动画烘焙到骨架。");
        }
        Matrix4x4 bind = skin != null ? ReadRig(skin, doc) : Matrix4x4.Identity;
        foreach (var node in meshes)
        {
            if (node.GetGpuInstancing() != null) throw new InvalidDataException("请先将实例转换为独立网格。");
            var transform = skin == null ? node.WorldMatrix : bind;
            bool reverse = transform.GetDeterminant() < 0;
            var order = ReadOrder(node.Mesh);
            int firstVertex = doc.Vertices.Count, firstFace = doc.FaceCount;
            int limit = order.IsEmpty ? ModelDocument.MaxVertices : ModelDocument.MaxVertices + 3 * ModelDocument.MaxFaces;
            var shared = new Dictionary<(Accessor, Accessor?, Accessor?, Accessor?), int>();
            foreach (var prim in node.Mesh.Primitives)
            {
                if (!staticMesh && prim.MorphTargetsCount != 0) throw new ModelFeaturesException("请先将形态键烘焙为网格。");
                if (!staticMesh && prim.GetVertexAccessor("JOINTS_1") != null)
                    throw new ModelFeaturesException("工作台只支持一组关节索引和每顶点最多两根骨骼。");
                int slot = prim.Material?.LogicalIndex ?? doc.Materials.Count - 1;
                var position = prim.GetVertexAccessor("POSITION")
                    ?? throw new InvalidDataException("网格缺少顶点坐标。");
                var coords = prim.GetVertexAccessor("TEXCOORD_" + uvSets[slot]);
                var jointData = skin == null ? null : prim.GetVertexAccessor("JOINTS_0");
                var weightData = skin == null ? null : prim.GetVertexAccessor("WEIGHTS_0");
                // External glTFs may use the same attributes with different index buffers.
                var key = (position, coords, jointData, weightData);
                if (!order.IsEmpty || !shared.TryGetValue(key, out int start))
                {
                    start = doc.Vertices.Count;
                    shared[key] = start;
                    if (position.Count > limit - start) throw new InvalidDataException("导入模型超过 25 万顶点。");
                    var positions = position.AsVector3Array();
                    var uv = coords?.AsVector2Array();
                    var joints = jointData?.AsVector4Array();
                    var weights = weightData?.AsVector4Array();
                    if (skin != null && (joints == null || weights == null))
                        throw new InvalidDataException("蒙皮网格缺少关节索引或权重。");
                    for (int i = 0; i < positions.Count; i++)
                    {
                        doc.Vertices.Add(Vector3.Transform(positions[i], transform));
                        doc.UV.Add(uv?[i] ?? default);
                        doc.Weights.Add(skin == null ? ModelWeight.Rigid(0) : Weight(joints![i], weights![i]));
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
        if (skin != null && glb.LogicalAnimations.Count == 1)
            ReadKeys(glb.LogicalAnimations[0], skin.Joints, doc, fps != null);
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

    static ModelWeight Weight(Vector4 ids, Vector4 weights)
    {
        // Retain the paint brush's second joint even when its current weight is zero.
        if (weights.Z == 0 && weights.W == 0 && weights.X + weights.Y > 0)
            return new((int)ids.X, (int)ids.Y, weights.X / (weights.X + weights.Y));
        int a = -1, b = -1;
        for (int k = 0; k < 4; k++)
        {
            if (weights[k] <= 0) continue;
            if (a == -1) a = k;
            else if (b == -1) b = k;
            else throw new ModelFeaturesException("请先将每个顶点的权重限制为两根骨骼并归一化。");
        }
        if (a < 0) throw new ModelFeaturesException("模型包含未绑定的顶点。");
        return b < 0 ? ModelWeight.Rigid((int)ids[a])
            : new ModelWeight((int)ids[a], (int)ids[b], weights[a] / (weights[a]+weights[b]));
    }

    // Every joint's inverse bind followed by its rest transform must give
    // the same mesh-to-model transform. A posed rest scene cannot be flattened.
    static Matrix4x4 ReadRig(Skin skin, ModelDocument doc)
    {
        if (skin.JointsCount == 0) throw new InvalidDataException("模型缺少关节。");
        if (skin.JointsCount > ModelDocument.MaxBones) throw new ModelFeaturesException("工作台最多支持 256 根骨骼。");
        var joints = skin.Joints;
        var lookup = joints.Select((node, id) => (node, id)).ToDictionary(p => p.node, p => p.id);
        Matrix4x4 bind = default;
        for (int i = 0; i < joints.Count; i++)
        {
            var (node, inverseBind) = skin.GetJoint(i);
            var placement = inverseBind * node.WorldMatrix;
            if (i == 0) bind = placement;
            else for (int row = 0; row < 4; row++)
                for (int col = 0; col < 4; col++)
                    if (MathF.Abs(placement[row,col] - bind[row,col]) > 1e-4f)
                        throw new ModelFeaturesException("骨架当前姿态与绑定姿态不符，请先恢复绑定姿态。");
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
            doc.Bones.Add(new(string.IsNullOrWhiteSpace(node.Name) ? $"Bone.{i+1:000}" : node.Name, parent, head, tail));
        }
        return bind;
    }

    static void ReadKeys(SharpGLTF.Schema2.Animation clip, IReadOnlyList<Node> joints, ModelDocument doc, bool hasFps)
    {
        // Blender also writes constant scale/translation and helper-node channels.
        // Accept those only when discarding them leaves the pose unchanged.
        var times = new SortedSet<float>();
        foreach (var channel in clip.Channels)
        {
            var node = channel.TargetNode ?? throw new ModelFeaturesException("工作台仅支持骨骼旋转轨道。");
            var rest = node.LocalTransform.GetDecomposed();
            if (channel.TargetNodePath is PropertyPath.translation or PropertyPath.scale)
            {
                bool scale = channel.TargetNodePath == PropertyPath.scale;
                var track = scale ? channel.GetScaleSampler() : channel.GetTranslationSampler();
                if (track.InterpolationMode == AnimationInterpolationMode.CUBICSPLINE ||
                    track.GetLinearKeys().Any(k => Vector3.DistanceSquared(k.Item2, scale ? rest.Scale : rest.Translation) > 1e-8f))
                    throw new ModelFeaturesException("动作包含位移或缩放变化，请先转换为原地旋转动画。");
                continue;
            }
            if (channel.TargetNodePath != PropertyPath.rotation) throw new ModelFeaturesException("工作台仅支持骨骼旋转轨道。");
            var rotation = channel.GetRotationSampler();
            if (rotation.InterpolationMode == AnimationInterpolationMode.CUBICSPLINE)
                throw new ModelFeaturesException("请先将骨骼旋转烘焙为线性关键帧。");
            bool joint = joints.Contains(node);
            foreach (var (seconds, q) in rotation.GetLinearKeys())
            {
                if ((!joint || rotation.InterpolationMode == AnimationInterpolationMode.STEP) &&
                    MathF.Abs(Quaternion.Dot(q,rest.Rotation)) < .999999f)
                    throw new ModelFeaturesException("工作台仅支持骨骼上的线性旋转关键帧。");
                if (joint && times.Add(seconds) && times.Count > ModelDocument.MaxKeys)
                    throw new ModelFeaturesException("动作关键帧过多。");
            }
        }
        times.Add(clip.Duration);
        if (!hasFps)
        {
            int[] rates = [24, 25, 30, 48, 50, 60, 120, 240];
            doc.Fps = rates.FirstOrDefault(rate => times.All(t => MathF.Abs(t*rate - MathF.Round(t*rate)) < .01f));
            if (doc.Fps == 0) throw new ModelFeaturesException("无法将动作时间对齐到整数帧，请先按固定帧率烘焙。");
        }
        if (times.Count > ModelDocument.MaxKeys || MathF.Round(clip.Duration*doc.Fps) > ModelDocument.MaxFrame)
            throw new ModelFeaturesException("动画长度或关键帧数量超出工作台限制。");
        // Remove the imported rest axes. An animated local rotation becomes a
        // model-space pivot followed by the parent's skin transform.
        var tracks = joints.Select(node =>
        {
            var sampler = node.GetCurveSamplers(clip).Rotation?.CreateCurveSampler(true);
            Matrix4x4 parent = node.VisualParent?.WorldMatrix ?? Matrix4x4.Identity;
            var local = node.LocalTransform.GetDecomposed();
            if (!Matrix4x4.Invert(node.WorldMatrix, out var inverse)) throw new ModelFeaturesException("关节变换不可逆。");
            bool sameAxes = parent == Matrix4x4.CreateTranslation(parent.Translation) &&
                local.Scale == Vector3.One && local.Rotation == Quaternion.Identity;
            Quaternion Sample(float t)
            {
                if (sampler == null) return Quaternion.Identity;
                if (sameAxes) return sampler.GetPoint(t);
                var pose = new SharpGLTF.Transforms.AffineTransform(local.Scale, sampler.GetPoint(t), local.Translation);
                if (!Matrix4x4.Decompose(inverse * pose.Matrix * parent, out var scale, out var q, out _) ||
                    Vector3.DistanceSquared(scale, Vector3.One) > 1e-8f)
                    throw new ModelFeaturesException("骨架含剪切或非均匀缩放，请先应用变换。");
                return q;
            }
            return (Func<float,Quaternion>)Sample;
        }).ToArray();
        foreach (float time in times)
        {
            int frame = checked((int)MathF.Round(time * doc.Fps));
            if (doc.Keys.ContainsKey(frame)) throw new ModelFeaturesException("多个关键帧重合，请检查导入帧率。");
            doc.SetKey(frame, tracks.Select(sample => sample(time)).ToArray());
        }
    }
}
