using System.Numerics;
using System.Runtime.InteropServices;
using CuiGuang.Core;
using AlphaMode = SharpGLTF.Schema2.AlphaMode;

namespace CuiGuang.StudioBridge.Modeling;

// This actor belongs only to the workbench's render scene. Keep the engine's
// stream key (actor, mesh index) and index arrays stable while posing/sculpting.
internal sealed partial class ModelEngineMesh
{
    public GameObject Actor { get; } = new("模型预览") { Source = "model" };

    sealed record Batch(int Slot, int[] Sources, int[] Indices)
    {
        public byte[]? HeadWeights { get; set; }
    }
    static readonly Material Surface = new("模型材质");
    readonly List<Batch> batches = [];
    int[] topology = [], assignments = [];
    ModelBone[] bones = [];
    ModelWeight[]? weights;
    Vector3[] positions = [];
    Vector2[] coords = [];
    bool smoothed;

    readonly Dictionary<ModelTexture, TextureMap?> images = [];
    readonly record struct Packed(ModelTexture? MetallicRoughness, ModelTexture? Occlusion, float Strength);
    readonly Dictionary<Packed, TextureMap?> packed = [];
    int imageLimit;

    public bool Covers(ModelMaterial m, Vector2 uv)
    {
        float alpha = m.BaseColor.W;
        if (m.Albedo != null && images.TryGetValue(m.Albedo, out var map) && map != null)
        {
            static int Wrap(float v, int size) => Math.Clamp((int)((v-MathF.Floor(v))*size),0,size-1);
            int x = Wrap(uv.X,map.Width), y = Wrap(uv.Y,map.Height);
            alpha *= map.Bgra[(y*map.Width+x)*4+3]/255f;
        }
        return m.Alpha == AlphaMode.MASK ? alpha >= m.AlphaCutoff : alpha > .001f;
    }

    public void Update(ModelDocument doc, Vector3[] vertices, bool smooth)
    {
        bool rebuild = smoothed != smooth ||
            !CollectionsMarshal.AsSpan(doc.Indices).SequenceEqual(topology) ||
            !CollectionsMarshal.AsSpan(doc.FaceMaterials).SequenceEqual(assignments);
        if (rebuild) BuildBatches(doc, smooth);
        bool rebind = rebuild || !CollectionsMarshal.AsSpan(doc.Bones).SequenceEqual(bones) ||
            weights != null && !CollectionsMarshal.AsSpan(doc.Weights).SequenceEqual(weights);
        if (rebind) UpdateHeadWeights(doc);
        if (rebind || !vertices.AsSpan().SequenceEqual(positions) || !CollectionsMarshal.AsSpan(doc.UV).SequenceEqual(coords))
        {
            if (positions.Length != vertices.Length) positions = new Vector3[vertices.Length];
            if (coords.Length != doc.UV.Count) coords = new Vector2[doc.UV.Count];
            vertices.CopyTo(positions, 0);
            doc.UV.CopyTo(coords);
            // Compute normals across material boundaries in the displayed pose.
            var normals = smooth ? doc.Normals(vertices) : null;
            Actor.Meshes.Clear();
            foreach (var batch in batches)
            {
                var data = new Vertex[batch.Sources.Length];
                var flat = Vector3.UnitY;
                for (int i = 0; i < data.Length; i++)
                {
                    int id = batch.Sources[i];
                    if (normals == null && i % 3 == 0)
                    {
                        var a = vertices[id];
                        var cross = Vector3.Cross(vertices[batch.Sources[i+1]] - a, vertices[batch.Sources[i+2]] - a);
                        float length = cross.Length();
                        flat = length > 0 && float.IsFinite(length) ? cross / length : Vector3.UnitY;
                    }
                    data[i] = new Vertex(vertices[id], normals?[id] ?? flat, Vector4.One, coords[id]);
                }
                Actor.Meshes.Add(new Mesh(data, batch.Indices, Surface) { ToonHeadWeights = batch.HeadWeights });
            }
        }
        RefreshMaterials(doc.Materials);
    }

    // Cache by binding, independent of pose and material. Switching a slot to
    // skin should work immediately even when the batch was built as generic.
    void UpdateHeadWeights(ModelDocument doc)
    {
        bones = doc.Bones.ToArray();
        var heads = Array.ConvertAll(bones, b => ToonSettings.IsHead(b.Name));
        weights = heads.Contains(true) ? doc.Weights.ToArray() : null;
        foreach (var batch in batches)
        {
            batch.HeadWeights = null;
            if (weights == null) continue;
            for (int i = 0; i < batch.Sources.Length; i++)
            {
                var w = weights[batch.Sources[i]];
                float head = 0;
                for (int j = 0; j < w.Count; j++) if (heads[w.Joint(j)]) head += w.Weight(j);
                byte value = (byte)MathF.Round(Math.Clamp(head, 0, 1) * 255);
                if (value != 0) (batch.HeadWeights ??= new byte[batch.Sources.Length])[i] = value;
            }
        }
    }

    void BuildBatches(ModelDocument doc, bool smooth)
    {
        smoothed = smooth;
        topology = doc.Indices.ToArray();
        assignments = doc.FaceMaterials.ToArray();
        batches.Clear();
        Actor.MaterialSlots.Clear();
        // Flatten only flat-shaded faces. For smooth shading a shared corner
        // needs one vertex per material, not one for every adjacent triangle.
        var sizes = new int[doc.Materials.Count];
        foreach (int slot in assignments) sizes[slot] += 3;
        var offsets = new int[sizes.Length];
        var groups = new int[sizes.Length][];
        for (int slot = 0; slot < sizes.Length; slot++) groups[slot] = new int[sizes[slot]];
        for (int i = 0; i < assignments.Length; i++)
        {
            int slot = assignments[i];
            Array.Copy(topology, 3*i, groups[slot], offsets[slot], 3);
            offsets[slot] += 3;
        }
        for (int slot = 0; slot < sizes.Length; slot++)
        {
            var ids = groups[slot];
            if (ids.Length == 0) continue;
            if (!smooth) batches.Add(new(slot, ids, Enumerable.Range(0, ids.Length).ToArray()));
            else
            {
                var local = new Dictionary<int, int>();
                var sources = new List<int>();
                for (int i = 0; i < ids.Length; i++)
                {
                    int id = ids[i];
                    if (local.TryAdd(id, sources.Count)) sources.Add(id);
                    ids[i] = local[id];
                }
                batches.Add(new(slot, sources.ToArray(), ids));
            }
            Actor.MaterialSlots.Add(batches.Count - 1, new MaterialSlot());
        }
    }

    TextureMap? Decode(ModelTexture? image)
    {
        if (image == null) return null;
        if (images.TryGetValue(image, out var texture)) return texture;
        var pixels = ImageDecoder.Decode(image.Data, out int w, out int h, imageLimit, resize: true);
        return images[image] = pixels == null ? null : new TextureMap(image.Name, w, h, pixels);
    }

    TextureMap? Orm(Packed key)
    {
        if (key.MetallicRoughness == null && key.Occlusion == null) return null;
        if (packed.TryGetValue(key, out var texture)) return texture;
        var mr = Decode(key.MetallicRoughness);
        var ao = Decode(key.Occlusion);
        return packed[key] = mr == null && ao == null ? null : ModelLoader.CombineOrm(mr, ao, key.Strength);
    }

    public void RefreshMaterials(IReadOnlyList<ModelMaterial> materials)
    {
        static Packed Key(ModelMaterial m) => new(m.MetallicRoughness, m.Occlusion, m.OcclusionStrength);
        var active = new HashSet<ModelTexture>();
        var required = new HashSet<Packed>();
        foreach (var batch in batches)
        {
            var m = materials[batch.Slot];
            active.UnionWith(m.Textures());
            if (m.MetallicRoughness != null || m.Occlusion != null) required.Add(Key(m));
        }
        // Limit decoded surfaces to ~128 MiB even for heavily textured assets.
        // Keep only live references so removed maps can leave the renderer cache.
        int limit = 4096;
        while ((long)limit * limit * 4 * (active.Count + required.Count) > 128L << 20) limit /= 2;
        if (imageLimit != limit)
        {
            imageLimit = limit;
            images.Clear();
            packed.Clear();
        }
        foreach (var key in images.Keys)
            if (!active.Contains(key)) images.Remove(key);
        foreach (var key in packed.Keys)
            if (!required.Contains(key)) packed.Remove(key);

        // Put the same gamma-encoded factors used by ModelLoader on the slot
        // instead of baking them into vertices. A color edit needs no mesh upload.
        static float Gamma(float v) => MathF.Pow(Math.Clamp(v, 0, 1), 1 / 2.2f);
        for (int i = 0; i < batches.Count; i++)
        {
            var m = materials[batches[i].Slot];
            var slot = Actor.MaterialSlots[i];
            var c = m.BaseColor;
            slot.Tint = new Vector4(Gamma(c.X), Gamma(c.Y), Gamma(c.Z), c.W);
            slot.Metallic = m.Metallic;
            slot.Roughness = m.Roughness;
            slot.Emission = m.Emission;
            var toon = m.Toon ?? ToonSettings.ForName(m.Name);
            var kind = toon.Resolve(m.Name);
            slot.Toon = m.Toon == null && kind == ToonMaterialKind.Generic ? null :
                toon.Kind == kind ? toon : toon with { Kind = kind };
            slot.AlphaMode = m.Alpha switch
            {
                AlphaMode.BLEND => MaterialAlphaMode.Blend,
                AlphaMode.MASK => MaterialAlphaMode.Mask,
                _ => MaterialAlphaMode.Opaque
            };
            slot.AlphaCutoff = m.AlphaCutoff;
            slot.DoubleSided = m.DoubleSided;
            slot.Albedo = Decode(m.Albedo);
            slot.Normal = Decode(m.Normal);
            slot.NormalStrength = m.NormalScale;
            slot.Orm = Orm(Key(m));
        }
    }
}
