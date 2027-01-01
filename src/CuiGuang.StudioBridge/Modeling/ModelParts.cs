using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;
using SharpGLTF.Schema2;
using Scene = CuiGuang.Core.Scene;

namespace CuiGuang.StudioBridge.Modeling;

// Use source indices even when sub-assets have duplicate or empty names.
internal sealed record ModelPart(string kind, int index, string stamp)
{
    internal static ModelPart? From(JsonElement data) =>
        data.TryGetProperty("part", out var part) && part.ValueKind != JsonValueKind.Null
            ? part.Deserialize<ModelPart>() : null;

    internal void Check(string path)
    {
        var f = new FileInfo(path);
        if (kind is not ("clip" or "mesh" or "material" or "bone") || index < 0 ||
            stamp != $"{f.Length}-{f.LastWriteTimeUtc.Ticks}")
            throw new InvalidDataException("模型已更改，请重新选择子资源。");
    }

    internal void SelectClip(GameObject obj)
    {
        if (obj.GetComponent<AnimatorComponent>() is not { } animator || (uint)index >= animator.Clips.Length)
            throw new InvalidDataException("模型不含所选动作。");
        animator.Enabled = true;
        animator.Clip = index;
    }

    // Mirror ModelLoader's order of emitted mesh instances. Logical meshes
    // can contain many primitives, or be instanced on more than one node.
    static IEnumerable<(int Mesh,int Material)> Primitives(ModelRoot model)
    {
        foreach (var node in Node.Flatten(model.DefaultScene ?? model.LogicalScenes.First()))
        {
            if (node.Mesh == null || !Matrix4x4.Invert(node.WorldMatrix, out _)) continue;
            foreach (var part in node.Mesh.Primitives)
                if (part.GetVertexAccessor("POSITION") != null && part.GetTriangleIndices().Any())
                    yield return (node.Mesh.LogicalIndex, part.Material?.LogicalIndex ?? -1);
        }
    }

    internal void Prepare(string? root, string source, GameObject obj)
    {
        Check(source);
        if (kind == "clip") { SelectClip(obj); return; }
        if (kind != "mesh") throw new InvalidDataException("请将此子资源拖到目标模型上。");
        if (!Path.GetExtension(source).Equals(".obj",StringComparison.OrdinalIgnoreCase))
        {
            var model = ModelInspection.LoadAnimationSource(root, source);
            var primitives = Primitives(model).ToArray();
            if (primitives.Length != obj.Meshes.Count || (uint)index >= model.LogicalMeshes.Count)
                throw new InvalidDataException("网格与源文件不一致，请重新拖放。");
            var ids = Enumerable.Range(0, primitives.Length).Where(i => primitives[i].Mesh == index).ToArray();
            if (ids.Length == 0) throw new InvalidDataException("默认场景中没有此网格的实例。");
            var meshes = ids.Select(i => obj.Meshes[i]).ToArray();
            var slots = obj.MaterialSlots;
            obj.Meshes.Clear();
            obj.Meshes.AddRange(meshes);
            obj.MaterialSlots = ids.Index().Where(pair => slots.ContainsKey(pair.Item))
                .ToDictionary(pair => pair.Index, pair => slots[pair.Item]);
            if (obj.GetComponent<MaterialGraphComponent>() is { } graphs)
            {
                graphs.Graphs = ids.Index().Where(p => graphs.Graphs.ContainsKey(p.Item))
                    .ToDictionary(p => p.Index, p => graphs.Graphs[p.Item]);
                graphs.OriginalAlbedo = ids.Index().Where(p => graphs.OriginalAlbedo.ContainsKey(p.Item))
                    .ToDictionary(p => p.Index, p => graphs.OriginalAlbedo[p.Item]);
                if (graphs.Graphs.Count == 0) obj.Components.Remove(graphs);
            }
            obj.Name = ModelInspection.Describe(model).meshes[index];
        }
        else if (index != 0) throw new InvalidDataException("无效的 OBJ 网格序号。");
        obj.Components.RemoveAll(c => c is AnimatorComponent or ColliderComponent or LodGroupComponent);
        obj.AssetId = "";
        obj.ImportedModel = null;
        ModelImports.Configure(obj, ModelImports.Read(root, source));
    }

    static MaterialAsset Material(GameObject imported, int slot, Vector4 tint)
    {
        var mesh = imported.Meshes[slot];
        var result = imported.MaterialSlots.GetValueOrDefault(slot)?.Clone() ?? new MaterialSlot();
        result.Tint = tint;
        result.Metallic = mesh.Material.Metallic;
        result.Roughness = mesh.Material.Roughness;
        result.Emission = mesh.Material.Emission;
        if (mesh.BaseColorBgra is { } data)
            result.Albedo = new(mesh.Material.Name, mesh.TextureWidth, mesh.TextureHeight, data);
        return new MaterialAsset(Vector4.One, -1, -1, new() { [0] = result });
    }

    static IEnumerable<(string Name, MaterialAsset Value)> Materials(string? root, string source, GameObject imported)
    {
        if (Path.GetExtension(source).Equals(".obj", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var group in imported.Meshes.Index().GroupBy(pair => pair.Item.Material.Name))
                yield return (group.Key, Material(imported, group.First().Index, Vector4.One));
            yield break;
        }
        var model = ModelInspection.LoadAnimationSource(root, source);
        var slots = Primitives(model).ToArray();
        if (slots.Length != imported.Meshes.Count) throw new InvalidDataException("材质槽与源文件不一致。");
        var embedded = new EmbeddedMaterial.Reader();
        foreach (var material in model.LogicalMaterials)
        {
            int id = Array.FindIndex(slots, p => p.Material == material.LogicalIndex);
            var color = material.FindChannel("BaseColor")?.Color ?? Vector4.One;
            static float Gamma(float value) => MathF.Pow(Math.Clamp(value,0,1),1 / 2.2f);
            color = new(Gamma(color.X),Gamma(color.Y),Gamma(color.Z),color.W);
            string name = material.Name ?? $"Material {material.LogicalIndex + 1}";
            if (embedded.Get(material) is { } native) yield return (name, native);
            else if (id >= 0) yield return (name, Material(imported, id, color));
            else
            {
                var fallback = new MaterialSlot { Tint = color };
                var mr = material.FindChannel("MetallicRoughness");
                fallback.Metallic = mr?.GetFactor("MetallicFactor") ?? 0;
                fallback.Roughness = mr?.GetFactor("RoughnessFactor") ?? .65f;
                yield return (name, new MaterialAsset(Vector4.One,-1,-1,new(){ [0] = fallback }));
            }
        }
    }

    internal static void ApplySurface(GameObject target, MaterialAsset surface, string id, int? slot)
    {
        if (slot == null || target.Meshes.Count == 1)
        {
            surface.Apply(target,id);
            return;
        }
        if ((uint)slot.Value >= target.Meshes.Count)
            throw new InvalidOperationException("请将材质拖放到网格表面。");
        // A multi-slot model may already have per-part graph overrides. Copy
        // just the requested surface and detach the old whole-object link.
        int source = surface.Slots.ContainsKey(slot.Value) ? slot.Value : surface.Slots.Keys.DefaultIfEmpty(0).Min();
        var value = surface.Slots.GetValueOrDefault(source)?.Clone() ?? new MaterialSlot();
        value.Tint ??= surface.Tint;
        if (value.Metallic < 0) value.Metallic = surface.Metallic;
        if (value.Roughness < 0) value.Roughness = surface.Roughness;
        target.MaterialSlots[slot.Value] = value;
        target.MaterialId = "";
        target.AssetLinks.Remove(".cgmat");
        target.AssetLinks.Remove(".cgmi");
        var component = target.GetComponent<MaterialGraphComponent>();
        component?.Graphs.Remove(slot.Value);
        component?.OriginalAlbedo.Remove(slot.Value);
        if (surface.Graphs.TryGetValue(source, out var graph))
        {
            component ??= target.Add(new MaterialGraphComponent());
            component.Graphs[slot.Value] = graph.Copy();
            if (surface.OriginalAlbedo.TryGetValue(source, out var image)) component.OriginalAlbedo[slot.Value] = image;
        }
        if (component is { Graphs.Count:0 }) target.Components.Remove(component);
    }

    internal GameObject Apply(string root, ProjectAsset asset, Scene scene, GameObject target, int? slot = null,
        GameObject? prepared = null)
    {
        Check(asset.Path);
        if (!asset.IsModel && asset.Extension is not (".fbx" or ".cgmodel")) throw new InvalidDataException("请选择项目中的模型。");
        var imported = prepared ?? ModelImports.Load(root, asset.Path, out _);
        if (kind == "mesh")
        {
            if (prepared == null) Prepare(root, asset.Path, imported);
            scene.AddObject(imported);
            if (!scene.Reparent(imported, target, false)) throw new InvalidOperationException("无法添加网格子对象。");
            return imported;
        }
        if (kind == "material")
        {
            if (target.Meshes.Count == 0) throw new InvalidOperationException("请将材质拖到有网格的对象。");
            var material = Materials(root, asset.Path, imported).ElementAt(index).Value;
            if (slot == null)
                for (int i = 1; i < target.Meshes.Count; ++i) material.Slots[i] = material.Slots[0].Clone();
            ApplySurface(target,material,"",slot);
            target.AssetLinks.Remove(".cgmat");
            target.AssetLinks.Remove(".cgmi");
            return target;
        }
        if (target.Meshes.Count != imported.Meshes.Count || imported.Meshes.Where((mesh, i) =>
            mesh.VertexCount != target.Meshes[i].VertexCount ||
            !mesh.Indices.AsSpan().SequenceEqual(target.Meshes[i].Indices)).Any())
            throw new InvalidOperationException("目标网格不匹配，请拖到同一模型实例，或通过 Rig 复用动作。");
        if (kind == "clip")
        {
            var original = imported.GetComponent<AnimatorComponent>() ?? throw new InvalidDataException("模型没有动作。");
            var animator = target.GetComponent<AnimatorComponent>() ?? target.Add(new AnimatorComponent());
            if (animator.Data.Length != 0 && !animator.Data.AsSpan().SequenceEqual(original.Data))
                throw new InvalidOperationException("目标使用不同动画数据，请通过 Rig 复用动作。");
            if (animator.Data.Length == 0) animator.Data = original.Data;
            SelectClip(target);
            return target;
        }
        var model = ModelInspection.LoadAnimationSource(root, asset.Path);
        var joint = model.LogicalSkins.SelectMany(s => s.Joints).Distinct().ElementAt(index);
        int node = Node.Flatten(model.DefaultScene ?? model.LogicalScenes.First()).ToList().IndexOf(joint);
        if (node < 0 || !Matrix4x4.Decompose(joint.WorldMatrix, out var scale, out var rotation, out var translation))
            throw new InvalidDataException("无法确定骨骼的静止姿势。");
        var marker = new GameObject(ModelInspection.Describe(model).bones[index] + " · 挂点")
            { Position = translation, LocalRotation = rotation, Scale = scale };
        marker.Add(new BoneAttachmentComponent { Bone = joint.Name ?? "", NodeIndex = node });
        scene.AddObject(marker);
        if (!scene.Reparent(marker, target, false)) throw new InvalidOperationException("无法创建骨骼挂点。");
        return marker;
    }

    internal static string Extract(string root, string source, bool images)
    {
        var db = ProjectDatabase.Open(root);
        source = ModelInspection.SourcePath(root,source);
        var folder = Path.GetDirectoryName(source)!;
        string name = Path.GetFileNameWithoutExtension(source) + (images ? "_贴图" : "_材质");
        string output = ProjectDatabase.Inside(db.AssetRoot, Path.Combine(folder, name));
        for (int i = 2; Path.Exists(output) || Path.Exists(output + ".meta"); i++)
            output = ProjectDatabase.Inside(db.AssetRoot, Path.Combine(folder, name + "_" + i));
        string staging = ProjectDatabase.Inside(root, Path.Combine(root, "Library", "Extract-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(staging);
        try
        {
            int count = 0;
            string Next(string? label, string extension)
            {
                var safe = new string((label ?? "").Where(c => !Path.GetInvalidFileNameChars().Contains(c))
                    .Take(60).ToArray()).Trim(' ','.');
                return Path.Combine(staging, $"{++count:D3}_{safe}{extension}");
            }
            if (images)
            {
                var model = ModelInspection.LoadAnimationSource(root, source);
                foreach (var image in model.LogicalImages)
                {
                    string extension = image.Content.FileExtension.ToLowerInvariant() switch
                    {
                        "png" => ".png", "jpg" or "jpeg" => ".jpg", "webp" => ".webp", "ktx2" => ".ktx2",
                        "dds" => ".dds", _ => throw new InvalidDataException("有不支持的图像格式。")
                    };
                    File.WriteAllBytes(Next(image.Name, extension), image.Content.Content.ToArray());
                }
            }
            else
            {
                var imported = ModelImports.Load(root, source, out _);
                foreach (var material in Materials(root, source, imported)) material.Value.Save(Next(material.Name, ".cgmat"));
            }
            if (count == 0) throw new InvalidDataException(images ? "没有可提取的贴图。" : "没有可提取的材质。");
            Directory.Move(staging, output);
            db.Refresh();
            return output;
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging,true); }
    }
}
