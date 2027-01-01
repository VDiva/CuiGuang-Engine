using System.Globalization;
using System.Numerics;
using CuiGuang.Runtime;
using SharpGLTF.Schema2;
using SharpGLTF.Validation;

namespace CuiGuang.Core;

public readonly record struct ModelImportReport(int Meshes, int Vertices, int Triangles, int Animations,
    int NormalMaps, int MissingImages, bool RepairedDirections)
{
    public override string ToString() =>
        $"{Meshes} 个网格 · {Vertices:N0} 顶点 · {Triangles:N0} 三角形 · {Animations} 段动画 · {NormalMaps} 个法线贴图槽" +
        (RepairedDirections ? " · 已修正异常切线或法线" : "") +
        (MissingImages > 0 ? $" · {MissingImages} 张贴图解码失败" : "");
}

public static class ModelLoader
{
    public delegate (byte[]? Bgra, int Width, int Height) DecodeImage(ReadOnlyMemory<byte> content);

    public static GameObject Load(string path, DecodeImage? decode = null) => Load(path, out _, decode);

    public static GameObject Load(string path, out ModelImportReport report, DecodeImage? decode = null)
    {
        if (decode == null && OperatingSystem.IsWindows())
            decode = static data => (ImageDecoder.Decode(data.ToArray(), out int w, out int h, resize: true), w, h);
        bool repaired = false;
        int missing = 0, clips = 0;
        var obj = new GameObject(Path.GetFileNameWithoutExtension(path)) { Source = "model" };
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".obj") LoadObj(path, obj);
        else if (ext is ".glb" or ".gltf") LoadGltf(path, obj, decode, out repaired, out missing, out clips);
        else throw new NotSupportedException("请选择 .obj、.gltf 或 .glb 模型。");
        if (obj.Meshes.Count == 0) throw new InvalidDataException("模型中没有可渲染的三角形。");
        foreach (var mesh in obj.Meshes) MeshDetail.Prepare(mesh);
        obj.RememberModel();
        report = new(obj.Meshes.Count, obj.Meshes.Sum(m => m.VertexCount), obj.Meshes.Sum(m => m.Indices.Length / 3),
            clips, obj.MaterialSlots.Values.Count(m => m.Normal != null), missing, repaired);
        return obj;
    }

    internal static ToonSettings? ReadToon(SharpGLTF.Schema2.Material? material)
    {
        if (material?.Extras is not System.Text.Json.Nodes.JsonObject extras ||
            extras["cuiguangToon"] is not System.Text.Json.Nodes.JsonObject node) return null;
        try
        {
            var settings = System.Text.Json.JsonSerializer.Deserialize<ToonSettings>(node);
            return settings?.IsValid() == true ? settings : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    // Legacy previews use scalar emission. Imported slots also carry independent linear RGB.
    internal static float ReadEmission(SharpGLTF.Schema2.Material? material, Vector4 baseColor)
    {
        if (material?.Extras is System.Text.Json.Nodes.JsonObject extras &&
            extras["cuiguangEmission"] is System.Text.Json.Nodes.JsonValue value &&
            value.TryGetValue<float>(out var saved) && saved is >= 0 and <= 16) return saved;
        if (material?.FindChannel("Emissive") is not { } channel) return 0;
        var rgb = channel.Color;
        float peak = Math.Max(rgb.X, Math.Max(rgb.Y, rgb.Z));
        if (peak <= 0) return 0;
        float albedo = Math.Max(baseColor.X, Math.Max(baseColor.Y, baseColor.Z));
        return Math.Clamp(peak * channel.GetFactor("EmissiveStrength") / Math.Max(.001f, albedo), 0, 16);
    }

    internal static ModelRoot ReadGltf(string path, ValidationMode validation)
    {
        if (GameFiles.RootFor(path) is not { } root)
            return ModelRoot.Load(path, new ReadSettings { Validation = validation });

        // External buffers and textures can live in sibling folders inside the same package.
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var context = ReadContext.Create(uri =>
        {
            string name = Uri.UnescapeDataString(uri);
            if (Path.IsPathRooted(name) || name.Contains(':'))
                throw new InvalidDataException("glTF 外部引用必须位于游戏资源包内。");
            string target = Path.GetFullPath(name, folder);
            string relative = Path.GetRelativePath(root, target).Replace('\\','/');
            if (!RuntimeAssets.IsRuntimePath(relative) || !GameFiles.IsPacked(target))
                throw new InvalidDataException("glTF 外部引用必须位于游戏资源包内。");
            return new ArraySegment<byte>(GameFiles.ReadAllBytes(target));
        });
        context.Validation = validation;
        using var input = GameFiles.OpenRead(path);
        return context.ReadSchema2(input);
    }

    static void LoadGltf(string path, GameObject obj, DecodeImage? decode, out bool repaired, out int missing, out int clips)
    {
        ModelRoot model;
        repaired = false;
        try { model = ReadGltf(path, ValidationMode.Strict); }
        catch (DataException e) when (e.Message.Contains(" TANGENT[", StringComparison.Ordinal) ||
                                      e.Message.Contains(" NORMAL[", StringComparison.Ordinal))
        {
            // Some exporters emit zero tangents at degenerate UVs. Never edit the user's file
            // or bypass validation. The serializer also validates the repaired asset.
            model = ReadGltf(path, ValidationMode.TryFix);
            if (model.LogicalAnimations.Count == 0) model.WriteGLB();
            repaired = true;
        }
        clips = model.LogicalAnimations.Count;
        var scene = model.DefaultScene ?? model.LogicalScenes.FirstOrDefault()
            ?? throw new InvalidDataException("缺少 glTF 场景。");
        if (model.LogicalAnimations.Count != 0)
        {
            var animator = obj.Add(new AnimatorComponent { Data = model.WriteGLB().ToArray() });
            animator.UseImportedModel(model);
        }
        ModelPhysics.Apply(model, obj);
        var embedded = new EmbeddedMaterial.Reader();
        Dictionary<SharpGLTF.Schema2.Image, TextureMap?> images = [];
        Dictionary<(TextureMap?, TextureMap?, float), TextureMap> packedMaps = [];
        Dictionary<(TextureMap?, Vector3), TextureMap> emissionMaps = [];
        (TextureMap? Map,float Strength) ImportGlow(SharpGLTF.Schema2.Material? source, MaterialChannel? channel)
        {
            if (channel == null || source?.Extras is System.Text.Json.Nodes.JsonObject extras &&
                extras["cuiguangEmission"] != null) return (null,-1);
            var c=channel.Value.Color;
            float peak=Math.Max(c.X,Math.Max(c.Y,c.Z));
            if (!(peak>0)) return (null,-1);
            var tint=new Vector3(c.X,c.Y,c.Z)/peak;
            float strength=Math.Min(65504,peak*channel.Value.GetFactor("EmissiveStrength"));
            var map=Decode(channel);
            if (emissionMaps.TryGetValue((map,tint),out var cached)) return (cached,strength);
            byte[] src=map?.Bgra ?? [255,255,255,255];
            byte[] dst=new byte[src.Length];
            static byte Linear(byte value,float gain)
            {
                float x=value/255f;
                float linear=x<=.04045f ? x/12.92f : MathF.Pow((x+.055f)/1.055f,2.4f);
                return (byte)Math.Clamp((int)MathF.Round(linear*gain*255),0,255);
            }
            for (int i=0;i<src.Length;i+=4)
            {
                dst[i]=Linear(src[i],tint.Z); dst[i+1]=Linear(src[i+1],tint.Y);
                dst[i+2]=Linear(src[i+2],tint.X); dst[i+3]=255;
            }
            var result=new TextureMap("glTF Emission",map?.Width ?? 1,map?.Height ?? 1,dst);
            emissionMaps.Add((map,tint),result);
            return (result,strength);
        }
        TextureMap? Decode(MaterialChannel? channel)
        {
            var image = channel?.Texture?.PrimaryImage;
            if (image == null) return null;
            if (images.TryGetValue(image, out var cached)) return cached;
            if (decode == null) return images[image] = null;
            var (pixels, width, height) = decode(image.Content.Content);
            if (pixels == null) return images[image] = null;
            var map = new TextureMap(image.Name ?? $"Texture {image.LogicalIndex + 1}", width, height, pixels);
            if (!map.Valid) throw new InvalidDataException("无效的 glTF 贴图尺寸。");
            return images[image] = map;
        }
        static float Factor(MaterialChannel? channel) =>
            channel?.Parameters.FirstOrDefault()?.Value is float value ? value : 1;
        foreach (var node in Node.Flatten(scene))
        {
            if (node.Mesh == null) continue;
            var world = node.WorldMatrix;
            if (!Matrix4x4.Invert(world, out var inv)) continue;
            Matrix4x4 normals = Matrix4x4.Transpose(inv);
            foreach (var prim in node.Mesh.Primitives)
            {
                var p = prim.GetVertexAccessor("POSITION")?.AsVector3Array();
                if (p == null) continue;
                var ns = prim.GetVertexAccessor("NORMAL")?.AsVector3Array();
                var cs = prim.GetVertexAccessor("COLOR_0")?.AsColorArray(1);
                var baseColor = prim.Material?.FindChannel("BaseColor");
                var mr = prim.Material?.FindChannel("MetallicRoughness");
                var normal = prim.Material?.FindChannel("Normal");
                var occlusion = prim.Material?.FindChannel("Occlusion");
                var emissive = prim.Material?.FindChannel("Emissive");
                int texCoord = new[] { baseColor, normal, mr, occlusion, emissive }
                    .FirstOrDefault(c => c?.Texture != null)?.TextureCoordinate ?? 0;
                var uv = prim.GetVertexAccessor("TEXCOORD_" + texCoord)?.AsVector2Array();
                int extraIndex = -1;
                MaterialSlot.SecondaryMaps uvFlags=0;
                void ChannelUV(MaterialChannel? channel, MaterialSlot.SecondaryMaps flag)
                {
                    if (channel?.Texture == null || channel.Value.TextureCoordinate == texCoord) return;
                    if (extraIndex==-1) extraIndex=channel.Value.TextureCoordinate;
                    if (extraIndex==channel.Value.TextureCoordinate) uvFlags|=flag;
                }
                ChannelUV(normal,MaterialSlot.SecondaryMaps.Normal);
                ChannelUV(occlusion,MaterialSlot.SecondaryMaps.Occlusion);
                ChannelUV(mr,MaterialSlot.SecondaryMaps.MetallicRoughness);
                ChannelUV(emissive,MaterialSlot.SecondaryMaps.Emissive);
                var extraUV = extraIndex<0 ? null : prim.GetVertexAccessor("TEXCOORD_" + extraIndex)?.AsVector2Array().ToArray();
                var albedo = baseColor?.Color ?? Vector4.One;
                // Native slots already carry the surface tint. Only bake the
                // glTF fallback factor into vertices on ordinary imports.
                var native = embedded.Get(prim.Material);
                var factor = native == null ? albedo : Vector4.One;
                var vertices = new Vertex[p.Count];
                static float Gamma(float v) => MathF.Pow(Math.Clamp(v, 0, 1), 1 / 2.2f);
                for (int i = 0; i < p.Count; i++)
                {
                    var color = factor * (cs?[i] ?? Vector4.One);
                    vertices[i] = new(Vector3.Transform(p[i], world),
                        ns == null ? Vector3.Zero : Unit(Vector3.TransformNormal(ns[i], normals)),
                        new(Gamma(color.X), Gamma(color.Y), Gamma(color.Z), color.W), uv?[i] ?? default);
                }
                var indices = new List<int>();
                foreach (var (a, b, c) in prim.GetTriangleIndices())
                {
                    indices.Add(a); indices.Add(b); indices.Add(c);
                }
                if (indices.Count == 0) continue;
                var material = new Material(prim.Material?.Name ?? "glTF",
                    mr?.GetFactor("RoughnessFactor") ?? .65f, mr?.GetFactor("MetallicFactor") ?? 0,
                    ReadEmission(prim.Material, albedo));
                if (ns == null) MakeNormals(vertices, indices);
                TextureMap? albedoMap = null;
                var toon = native?.Slots[0].Toon ?? ReadToon(prim.Material);
                if (native != null)
                {
                    int index = obj.Meshes.Count;
                    var slot = obj.MaterialSlots[index] = native.Slots[0].Clone();
                    slot.SecondaryUV = extraUV;
                    slot.UseSecondaryUV = extraUV == null ? 0 : uvFlags;
                    if (native.Graphs.Count != 0 || native.OriginalAlbedo.Count != 0)
                    {
                        var component = obj.GetComponent<MaterialGraphComponent>() ?? obj.Add(new MaterialGraphComponent());
                        if (native.Graphs.TryGetValue(0, out var graph)) component.Graphs[index] = graph.Copy();
                        if (native.OriginalAlbedo.TryGetValue(0, out var original))
                            component.OriginalAlbedo[index] = original;
                    }
                }
                else if (prim.Material is { } imported)
                {
                    albedoMap = Decode(baseColor);
                    var normalMap = Decode(normal);
                    var mrMap = Decode(mr);
                    var aoMap = Decode(occlusion);
                    TextureMap? orm = null;
                    if (mrMap != null || aoMap != null)
                    {
                        float strength = Math.Clamp(Factor(occlusion), 0, 1);
                        var key = (mrMap, aoMap, strength);
                        if (!packedMaps.TryGetValue(key, out orm))
                            packedMaps[key] = orm = CombineOrm(mrMap, aoMap, strength);
                    }
                    var glow = ImportGlow(imported,emissive);
                    obj.MaterialSlots[obj.Meshes.Count] = new()
                    {
                        Toon = toon,
                        EmissionMap = glow.Map, Emission = glow.Strength,
                        SecondaryUV = extraUV, UseSecondaryUV = extraUV == null ? 0 : uvFlags,
                        Normal = normalMap, NormalStrength = Factor(normal), Orm = orm,
                        AlphaMode = imported.Alpha switch
                        {
                            AlphaMode.BLEND => MaterialAlphaMode.Blend,
                            AlphaMode.MASK => MaterialAlphaMode.Mask,
                            _ => MaterialAlphaMode.Opaque
                        },
                        AlphaCutoff = imported.AlphaCutoff,
                        DoubleSided = imported.DoubleSided
                    };
                }
                obj.Meshes.Add(new(vertices, indices.ToArray(), material)
                {
                    ToonHeadWeights = node.Skin is { } skin &&
                        (toon ?? ToonSettings.Default).Resolve(material.Name) == ToonMaterialKind.Skin
                        ? ReadHeadWeights(skin, prim, vertices.Length) : null,
                    BaseColorBgra = albedoMap?.Bgra,
                    TextureWidth = albedoMap?.Width ?? 0,
                    TextureHeight = albedoMap?.Height ?? 0
                });
            }
        }
        missing = images.Values.Count(map => map == null);
    }

    static byte[]? ReadHeadWeights(Skin skin, MeshPrimitive prim, int count)
    {
        var heads = skin.Joints.Select(j => ToonSettings.IsHead(j.Name)).ToArray();
        if (!heads.Contains(true)) return null;
        var joints = prim.GetVertexAccessor("JOINTS_0")?.AsVector4Array();
        var weights = prim.GetVertexAccessor("WEIGHTS_0")?.AsVector4Array();
        if (joints == null || weights == null || joints.Count != count || weights.Count != count) return null;
        var extraJoints = prim.GetVertexAccessor("JOINTS_1")?.AsVector4Array();
        var extraWeights = prim.GetVertexAccessor("WEIGHTS_1")?.AsVector4Array();
        bool extra = extraJoints?.Count == count && extraWeights?.Count == count;
        byte[]? mask = null;
        for (int i = 0; i < count; i++)
        {
            var ids = joints[i];
            var w = weights[i];
            float head = 0;
            for (int k = 0; k < (extra ? 8 : 4); k++)
            {
                int id = (int)(k < 4 ? ids[k] : extraJoints![i][k - 4]);
                if ((uint)id < heads.Length && heads[id]) head += k < 4 ? w[k] : extraWeights![i][k - 4];
            }
            byte value = (byte)MathF.Round(Math.Clamp(head, 0, 1) * 255);
            if (value != 0) (mask ??= new byte[count])[i] = value;
        }
        return mask;
    }

    // glTF stores metallic in blue and roughness in green. Occlusion can use
    // a separate, differently sized image. Missing channels are neutral (1).
    internal static TextureMap CombineOrm(TextureMap? mr, TextureMap? ao, float strength)
    {
        if (mr != null && mr == ao && strength == 1) return mr;
        var size = mr ?? ao!;
        int width = size.Width, height = size.Height;
        var result = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                result[i] = mr?.Bgra[i] ?? 255;
                result[i + 1] = mr?.Bgra[i + 1] ?? 255;
                byte red = 255;
                if (ao != null)
                {
                    int ax = (2 * x + 1) * ao.Width / (2 * width), ay = (2 * y + 1) * ao.Height / (2 * height);
                    red = ao.Bgra[(ay * ao.Width + ax) * 4 + 2];
                }
                result[i + 2] = (byte)MathF.Round(255 - strength * (255 - red));
                result[i + 3] = 255;
            }
        }
        return new("ORM", width, height, result);
    }

    static void LoadObj(string path, GameObject obj)
    {
        List<Vector3> points = [], normals = [];
        List<Vector2> uvs = [];
        List<Vertex> vertices = [];
        List<int> indices = [];
        Dictionary<(int, int, int), int> map = [];
        static float F(string v) => float.Parse(v, CultureInfo.InvariantCulture);
        static int Index(string s, int count)
        {
            var i = int.Parse(s, CultureInfo.InvariantCulture);
            return i < 0 ? count + i : i - 1;
        }
        int Get(string str)
        {
            var f = str.Split('/');
            int a = Index(f[0], points.Count);
            int b = f.Length > 1 && f[1].Length > 0 ? Index(f[1], uvs.Count) : -1;
            int c = f.Length > 2 && f[2].Length > 0 ? Index(f[2], normals.Count) : -1;
            if (map.TryGetValue((a, b, c), out var found)) return found;
            map[(a, b, c)] = vertices.Count;
            vertices.Add(new(points[a], c < 0 ? Vector3.Zero : Unit(normals[c]), Vector4.One, b < 0 ? default : uvs[b]));
            return vertices.Count - 1;
        }
        foreach (var line in GameFiles.ReadLines(path))
        {
            var parts = line.Split('#')[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) continue;
            Vector3 V() => new(F(parts[1]), F(parts[2]), F(parts[3]));
            switch (parts[0])
            {
                case "v": points.Add(V()); break;
                case "vn": normals.Add(V()); break;
                case "vt": uvs.Add(new(F(parts[1]), 1 - F(parts[2]))); break;
                case "f":
                    int first = Get(parts[1]), last = Get(parts[2]);
                    for (int i = 3; i < parts.Length; i++)
                    {
                        int next = Get(parts[i]);
                        indices.AddRange([first, last, next]);
                        last = next;
                    }
                    break;
            }
        }
        if (indices.Count == 0) return;
        var array = vertices.ToArray();
        MakeNormals(array, indices);
        obj.Meshes.Add(new(array, indices.ToArray(), new Material("OBJ")));
    }

    static Vector3 Unit(Vector3 n) => n.LengthSquared() < 1e-12f ? Vector3.UnitY : Vector3.Normalize(n);
    internal static void MakeNormals(Vertex[] vertices, IReadOnlyList<int> indices)
    {
        Vector3[] normals = new Vector3[vertices.Length];
        for (int i = 0; i < indices.Count; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            var n = Vector3.Cross(vertices[b].Position - vertices[a].Position, vertices[c].Position - vertices[a].Position);
            normals[a] += n; normals[b] += n; normals[c] += n;
        }
        for (int i = 0; i < vertices.Length; i++)
            if (vertices[i].Normal == default) vertices[i] = vertices[i] with { Normal = Unit(normals[i]) };
    }
}
