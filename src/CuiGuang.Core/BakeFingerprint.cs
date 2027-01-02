using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace CuiGuang.Core;

public static partial class LightBaker
{
    sealed record BakeStage(BakeSettings Settings,string Fingerprint);
    static readonly ConditionalWeakTable<Scene,BakeStage> stagedBakes=new();

    /// <summary>Stable digest of the inputs consumed by the baker, excluding overlay and runtime-only properties.</summary>
    public static string Fingerprint(Scene scene,BakeSettings settings) =>
        new BakeInputs(scene,settings,BakeLights(scene,settings.AssetRoot),default).Complete;

    // GetHashCode and HashCode.Combine vary between processes. Hash the actual
    // samples and numeric fields, including IES data and compressed texture bytes.
    sealed class BakeDigest : IDisposable
    {
        readonly IncrementalHash hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public void Add<T>(T value) where T:unmanaged =>
            hash.AppendData(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref value,1)));
        public void Append(byte[] bytes) => hash.AppendData(bytes);
        public byte[] Finish() => hash.GetHashAndReset();
        public void Dispose() => hash.Dispose();
    }

    sealed class BakeInputs
    {
        public readonly string Transport, Complete;
        readonly byte[] geometry;
        readonly bool local;
        readonly (Vector3 Center,float Range,byte[] Hash)[] lamps;

        public BakeInputs(Scene scene,BakeSettings settings,List<BakeLight> lights,CancellationToken token)
        {
            using var digest=new BakeDigest();
            var buffers=new Dictionary<Array,byte[]>(ReferenceEqualityComparer.Instance);
            void Buffer<T>(T[]? data) where T:unmanaged
            {
                digest.Add(data?.Length ?? -1);
                if (data==null) return;
                if (!buffers.TryGetValue(data,out var fingerprint))
                {
                    token.ThrowIfCancellationRequested();
                    buffers[data]=fingerprint=SHA256.HashData(MemoryMarshal.AsBytes(data.AsSpan()));
                }
                digest.Append(fingerprint);
            }
            void Texture(TextureMap? texture)
            {
                if (texture is not {Valid:true}) { digest.Add(0); return; }
                digest.Add(texture.Width); digest.Add(texture.Height); digest.Add(texture.Radiance);
                digest.Add(texture.Compression);
                Buffer(texture.Blocks ?? texture.Pixels);
            }
            digest.Add(1); // transport algorithm version
            digest.Add(settings.Quality); digest.Add(settings.Shadows); digest.Add(settings.DiffuseBounces);
            digest.Add(settings.StaticCollidersOnly);
            var sun=World.FindPrimaryLight(scene) ?? throw new InvalidOperationException("请先启用一盏平行光。");
            var env=sun.Get<EnvironmentComponent>();
            var directional=sun.GetComponent<LightComponent>();
            digest.Add(World.Sun(sun)); digest.Add(directional?.Intensity ?? 1);
            digest.Add(directional?.Color ?? Vector3.One); digest.Add(env?.SunRadiance ?? new Vector3(4));
            digest.Add(env?.SkyBrightness ?? 1); digest.Add(env?.SkyRotation ?? 0);
            Texture(env?.Panorama);
            foreach (var obj in scene.Objects)
            {
                token.ThrowIfCancellationRequested();
                if (!Static(obj,settings.StaticCollidersOnly)) continue;
                var renderer=obj.Get<MeshRendererComponent>();
                digest.Add(obj.World); digest.Add(renderer?.CastShadows ?? true);
                digest.Add(renderer?.BakeMode ?? LightBakeMode.Auto); digest.Add(renderer?.LightingChannels ?? 1);
                digest.Add(obj.Meshes.Count);
                for (int i=0;i<obj.Meshes.Count;i++)
                {
                    var mesh=obj.Meshes[i];
                    var slot=obj.MaterialSlots.GetValueOrDefault(i);
                    digest.Add(slot?.Tint ?? obj.Tint); digest.Add(slot?.AlphaMode ?? MaterialAlphaMode.Auto);
                    digest.Add(mesh.Material.Kind); digest.Add(slot?.Surface?.Model ?? SurfaceModel.Inherit);
                    digest.Add(slot is {Emission:>=0} ? slot.Emission : mesh.Material.Emission);
                    digest.Add(slot is {Roughness:>=0} ? slot.Roughness :
                        obj.Roughness>=0 ? obj.Roughness : mesh.Material.Roughness);
                    digest.Add(slot is {Metallic:>=0} ? slot.Metallic :
                        obj.Metallic>=0 ? obj.Metallic : mesh.Material.Metallic);
                    digest.Add(slot?.Tiling ?? Vector2.One); digest.Add(slot?.Offset ?? Vector2.Zero);
                    digest.Add(slot?.Animation?.WorldXZ==true); digest.Add(slot?.NormalStrength ?? 1);
                    digest.Add(slot?.UseSecondaryUV ?? MaterialSlot.SecondaryMaps.None);
                    Buffer(mesh.Vertices); Buffer(mesh.Indices); Buffer(slot?.SecondaryUV);
                    Texture(slot?.Albedo); Texture(slot?.Normal); Texture(slot?.Orm); Texture(slot?.EmissionMap);
                    if (slot?.Albedo==null)
                    {
                        digest.Add(mesh.TextureWidth); digest.Add(mesh.TextureHeight); Buffer(mesh.BaseColorBgra);
                    }
                }
            }
            geometry=digest.Finish();
            local=settings.DiffuseBounces==1;
            lamps=new (Vector3,float,byte[])[lights.Count];
            for (int i=0;i<lights.Count;i++)
            {
                var l=lights[i];
                digest.Add(l.Position); digest.Add(l.Axis); digest.Add(l.Color); digest.Add(l.Range);
                digest.Add(l.Shadow); digest.Add(l.Inner); digest.Add(l.Outer); digest.Add(l.Rect);
                digest.Add(l.Right); digest.Add(l.Up); digest.Add(l.Doors); digest.Add(l.Radius);
                digest.Add(l.BakeHighlight); digest.Add(l.Channels); digest.Add(l.CookieScale);
                Buffer(l.Profile?.Gains); Texture(l.Cookie?.Source);
                lamps[i]=(l.Position,l.Range,digest.Finish());
            }
            digest.Append(geometry);
            foreach (var lamp in lamps) digest.Append(lamp.Hash);
            byte[] transport=digest.Finish();
            Transport=Convert.ToHexString(transport);
            digest.Append(transport);
            digest.Add(settings.ProbeGrid); digest.Add(settings.ProbeAnchor);
            if ((uint)settings.ProbeAnchor<scene.Objects.Count)
                digest.Add(scene.Objects[settings.ProbeAnchor].WorldPosition);
            foreach (var obj in scene.Objects)
            {
                if (!obj.ActiveInHierarchy) continue;
                foreach (var region in obj.Components.OfType<LightVolumeComponent>())
                {
                    digest.Add(region.Enabled); digest.Add(obj.WorldPosition); digest.Add(region.Size);
                    if (region is LightProbeVolumeComponent volume)
                    {
                        digest.Add(volume.Grid); digest.Add(volume.VisibilityBias>0);
                    }
                    else if (region is ReflectionProbeComponent box)
                    {
                        digest.Add(0); digest.Add(box.Panorama==null && string.IsNullOrWhiteSpace(box.PanoramaPath));
                    }
                }
            }
            Complete=Convert.ToHexString(digest.Finish());
        }

        public string Surface(Vector3 min,Vector3 span,int index)
        {
            // One-bounce maps can see local direct lighting only at a first
            // hit within 12 metres. Geometry changes remain global, because a
            // remote occluder can block the sun. Multi-bounce rays are unbounded.
            using var digest=new BakeDigest();
            digest.Append(geometry); digest.Add(index);
            foreach (var lamp in lamps)
            {
                float reach=lamp.Range+12.01f;
                if (local && Vector3.DistanceSquared(lamp.Center,Vector3.Clamp(lamp.Center,min,min+span))>reach*reach)
                    continue;
                digest.Append(lamp.Hash);
            }
            return Convert.ToHexString(digest.Finish());
        }
    }
}
