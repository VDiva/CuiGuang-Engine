using System.Collections.Immutable;
using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;

namespace CuiGuang.Core;

public sealed record VariantChanges(int Changed,int Missing,string[] Details,string Bake)
{
    public override string ToString() => $"差异 {Changed} 项，失效 {Missing} 项，烘焙 {Bake}。" + string.Join("、",Details);
}

/// <summary>Named, portable scene-local variants. Stable IDs survive a scene save, undo and rename.
/// Capture only rendering state. Never instantiate deleted objects, scripts or prefab structure.</summary>
public static class LevelVariants
{
    sealed record Slot(string Name,int Vertices,int Indices);
    sealed record Entry(Guid Owner,string Name,Slot[] Slots,GameObject State,bool Pose);
    sealed record Snapshot(float Sun,bool Shadows,Entry[] Entries,string Bake);

    static bool Baked(Component c)=> c is BakedProbesComponent or BakedSurfaceComponent;
    static bool Material(Component c)=> c is MaterialGraphComponent or LayeredMaterialComponent or MeshRendererComponent;
    static bool Supported(Component c)=> Material(c) || Baked(c) || c is LocalLightComponent or LightComponent or
        RadianceComponent or LightVolumeComponent or CineCameraComponent or CameraProjectionComponent or CameraComponent or
        CameraFollowComponent or ThirdPersonCameraComponent or PostProcessVolumeComponent or EnvironmentComponent or
        SkyAtmosphereComponent or ClimateComponent or WeatherDirectorComponent or WindZoneComponent or AirFlowComponent or LocalFogVolumeComponent;
    static bool Pose(GameObject n)=> n.Source is World.Light or World.Camera || n.Components.Any(c=>
        c is LocalLightComponent or LightComponent or LightVolumeComponent or CameraComponent or PostProcessVolumeComponent
            or WindZoneComponent or AirFlowComponent or LocalFogVolumeComponent);
    static Slot[] Slots(GameObject n)=>n.Meshes.Select(m=>new Slot(m.Material.Name,m.VertexCount,m.Indices.Length)).ToArray();
    static JsonElement Pack<T>(T value)=>JsonSerializer.SerializeToElement(value,SceneFile.JsonOptions);

    // The containing CGS1 archive already uses gzip. Deduplicate long strings
    // (texture and bake blobs) across variants before compressing each block.
    const int MaxBytes=256*1024*1024;
    const string Format="Brotli-1";
    sealed record Piece(int Offset,int Length,string Id);
    sealed record Envelope(string Format,int Length,byte[] Body,Piece[] Parts);
    static byte[] Compress(ReadOnlySpan<byte> bytes)
    {
        using var sink=new MemoryStream();
        using(var codec=new BrotliStream(sink,new BrotliCompressionOptions { Quality=4 },true)) codec.Write(bytes);
        return sink.ToArray();
    }

    static JsonElement Encode(Snapshot snapshot,ImmutableDictionary<string,JsonElement>.Builder blocks)
    {
        var raw=JsonSerializer.SerializeToUtf8Bytes(snapshot,SceneFile.JsonOptions);
        if(raw.Length<=4096) return Pack(snapshot);
        if(raw.Length>MaxBytes) throw new InvalidDataException("单个布景变体超过 256 MiB。");
        var reader=new Utf8JsonReader(raw);
        var parts=new List<Piece>();
        int consumed=0,used=0;
        while(reader.Read())
        {
            if(reader.TokenType!=JsonTokenType.String || reader.ValueSpan.Length<4096)continue;
            int start=(int)reader.TokenStartIndex;
            var token=raw.AsSpan(start,(int)reader.BytesConsumed-start);
            var id=Convert.ToHexString(SHA256.HashData(token));
            if(!blocks.ContainsKey(id))blocks.Add(id,Pack(Compress(token)));
            parts.Add(new(start,token.Length,id));
            raw.AsSpan(consumed,start-consumed).CopyTo(raw.AsSpan(used));
            used+=start-consumed;
            consumed=(int)reader.BytesConsumed;
        }
        raw.AsSpan(consumed).CopyTo(raw.AsSpan(used));
        return Pack(new Envelope(Format,raw.Length,Compress(raw.AsSpan(0,used+raw.Length-consumed)),[..parts]));
    }

    static void Inflate(ReadOnlySpan<byte> packed,Span<byte> destination)
    {
        using var codec=new BrotliDecoder();
        if(codec.Decompress(packed,destination,out int read,out int written)!=System.Buffers.OperationStatus.Done ||
            read!=packed.Length || written!=destination.Length) throw new InvalidDataException("变体压缩数据不完整或超过声明长度。");
    }

    static Snapshot Decode(SceneDirection direction,JsonElement data)
    {
        if(!data.TryGetProperty("Format",out var format))
            return data.Deserialize<Snapshot>(SceneFile.JsonOptions) ?? throw new InvalidDataException("变体数据损坏。");
        if(format.GetString()!=Format || !data.TryGetProperty("Length",out var size) || !size.TryGetInt32(out int length) ||
            length is <1 or >MaxBytes || !data.TryGetProperty("Parts",out var list) || list.GetArrayLength()>length/4096)
            throw new InvalidDataException("不支持此变体版本或长度。");
        var payload=data.Deserialize<Envelope>(SceneFile.JsonOptions) ?? throw new InvalidDataException("变体数据损坏。");
        int start=0,body=length;
        foreach(var part in payload.Parts)
        {
            if(part.Offset<start || part.Length<4096 || part.Length>length-part.Offset ||
                direction.VariantBlocks?.ContainsKey(part.Id)!=true)
                throw new InvalidDataException("变体贴图块缺失或索引无效。");
            start=part.Offset+part.Length;
            body-=part.Length;
        }
        var raw=GC.AllocateUninitializedArray<byte>(length);
        Inflate(payload.Body,raw.AsSpan(0,body));
        int end=length;
        for(int i=payload.Parts.Length-1;i>=0;i--)
        {
            var part=payload.Parts[i];
            int next=part.Offset+part.Length;
            body-=end-next;
            raw.AsSpan(body,end-next).CopyTo(raw.AsSpan(next));
            var token=raw.AsSpan(part.Offset,part.Length);
            Inflate(direction.VariantBlocks![part.Id].GetBytesFromBase64(),token);
            if(Convert.ToHexString(SHA256.HashData(token))!=part.Id)throw new InvalidDataException("变体贴图块校验失败。");
            end=part.Offset;
        }
        return JsonSerializer.Deserialize<Snapshot>(raw,SceneFile.JsonOptions) ?? throw new InvalidDataException("变体数据损坏。");
    }

    static SceneDirection Trim(SceneDirection direction)
    {
        if(direction.VariantBlocks==null)return direction;
        var used=new HashSet<string>();
        foreach(var variant in direction.Variants)
            if(variant.Data.TryGetProperty("Parts",out var parts))
                foreach(var p in parts.EnumerateArray())used.Add(p.GetProperty("Id").GetString()!);
        return direction with {VariantBlocks=used.Count==0 ? null : direction.VariantBlocks.RemoveRange(direction.VariantBlocks.Keys.Where(k=>!used.Contains(k)))};
    }

    public static void Remove(Scene scene,string name)=>scene.Direction=Trim(scene.Direction with {
        Variants=scene.Direction.Variants.Remove(scene.Direction.Variants.Single(v=>v.Name==name))});

    public static void Compact(Scene scene)
    {
        var blocks=ImmutableDictionary.CreateBuilder<string,JsonElement>();
        var variants=scene.Direction.Variants.Select(v=>new LevelVariant(v.Name,Encode(Decode(scene.Direction,v.Data),blocks))).ToImmutableArray();
        scene.Direction=scene.Direction with {Variants=variants,VariantBlocks=blocks.Count>0 ? blocks.ToImmutable():null};
    }

    public static void Save(Scene scene,string name, bool replace=false) =>
        Save(scene,name,scene.SunIntensity,scene.Shadows,n=>n,replace);

    internal static void Save(Scene scene,string name,float sun,bool shadows,Func<GameObject,GameObject?> original,bool replace=false)
    {
        name=name.Trim();
        if(name.Length is <1 or >64 || name.Any(char.IsControl)) throw new InvalidDataException("变体名称需为 1 到 64 个字符。");
        var variants=scene.Direction.Variants;
        var existing=variants.FirstOrDefault(v=>v.Name==name);
        if(existing!=null && !replace) throw new InvalidDataException("名称已存在，请换一个名称。");
        if(existing==null && variants.Length>=128) throw new InvalidDataException("变体数量已达 128。");
        var entries=new List<Entry>();
        bool baked=false;
        foreach(var n in scene.Objects)
        {
            if(original(n) is not {} source || (source.Meshes.Count==0 && !Pose(source) && !source.Components.Any(Supported)
                && source.GetComponent<ParticlesComponent>()==null)) continue;
            var state=new GameObject(source.Name)
            {
                Position=source.Position, LocalRotation=source.LocalRotation, Scale=source.Scale,
                Tint=source.Tint, Roughness=source.Roughness, Metallic=source.Metallic,
                MaterialId=source.MaterialId, MaterialSlots=source.MaterialSlots, Enabled=source.Enabled
            };
            if(source.AssetLinks.TryGetValue(".cgvolume",out var profile)) state.AssetLinks[".cgvolume"]=profile;
            foreach(var part in source.Components.Where(Supported))
            {
                var clone=part.Clone();
                if(Baked(part)) baked=true;
                else
                {
                    int ordinal=source.Components.TakeWhile(x=>x!=part).Count(x=>x.GetType()==part.GetType());
                    var live=n.Components.Where(x=>x.GetType()==part.GetType()).Skip(ordinal).FirstOrDefault();
                    if(live==null) throw new InvalidOperationException($"「{n.Name}」组件已变更，请重新记录布景。");
                    clone.CollaborationId=SceneDirection.Bind(live);
                }
                state.Components.Add(clone);
            }
            entries.Add(new(SceneDirection.Bind(n),source.Name,Slots(source),state,Pose(source)));
        }
        var snapshot=new Snapshot(sun,shadows,entries.ToArray(),baked ? Guid.NewGuid().ToString("N")[..8] : "无");
        var blocks=(scene.Direction.VariantBlocks ?? ImmutableDictionary<string,JsonElement>.Empty).ToBuilder();
        var variant=new LevelVariant(name,Encode(snapshot,blocks));
        scene.Direction=Trim(scene.Direction with {Variants=existing==null ? variants.Add(variant):variants.Replace(existing,variant),
            VariantBlocks=blocks.Count>0 ? blocks.ToImmutable():null});
    }

    public static VariantChanges Compare(Scene scene,string name)=>Switch(scene,name,false);
    public static VariantChanges Apply(Scene scene,string name)=>Switch(scene,name,true);
    static VariantChanges Switch(Scene scene,string name,bool apply)
    {
        var variant=scene.Direction.Variants.FirstOrDefault(v=>v.Name==name) ?? throw new InvalidOperationException("找不到变体。");
        var snap=Decode(scene.Direction,variant.Data);
        var byId=scene.Objects.Where(n=>n.CollaborationId!=Guid.Empty).GroupBy(n=>n.CollaborationId)
            .Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single());
        int changed=0,missing=0;
        var details=new List<string>();
        var changes=new List<Action>();
        void Difference(string text,Action edit)
        {
            changed++;
            if(details.Count<5)details.Add(text);
            if(apply)changes.Add(edit);
        }
        void Lost(string text)
        {
            missing++;
            if(missing<=5) details.Insert(0,"缺失 "+text);
        }
        if(scene.SunIntensity!=snap.Sun || scene.Shadows!=snap.Shadows)
            Difference("主光",()=>{ scene.SunIntensity=snap.Sun;scene.Shadows=snap.Shadows; });
        foreach(var entry in snap.Entries)
        {
            if(entry.Owner==Guid.Empty || !byId.TryGetValue(entry.Owner,out var node)) {Lost(entry.Name);continue;}
            var state=entry.State;
            // Euler persistence can flip a quaternion's sign or round its least significant bits.
            if(entry.Pose && (state.Position!=node.Position || MathF.Abs(Quaternion.Dot(state.LocalRotation,node.LocalRotation))<.9999999f ||
                                state.Scale!=node.Scale || state.Enabled!=node.Enabled))
                Difference(node.Name+" · 变换/开关",()=>{
                    node.Position=state.Position;node.LocalRotation=state.LocalRotation;node.Scale=state.Scale;node.Enabled=state.Enabled;
                });
            bool compatible=entry.Slots.SequenceEqual(Slots(node));
            if(!entry.Pose && compatible && node.Enabled!=state.Enabled)
                Difference(node.Name+" · 开关",()=>node.Enabled=state.Enabled);
            if(!compatible) Lost(entry.Name+" · 材质槽布局");
            else if(entry.Slots.Length>0 && (state.Tint!=node.Tint || state.Metallic!=node.Metallic || state.Roughness!=node.Roughness ||
                state.MaterialId!=node.MaterialId || !JsonElement.DeepEquals(Pack(state.MaterialSlots),Pack(node.MaterialSlots))))
                Difference(node.Name+" · 材质",()=>{
                    node.Tint=state.Tint;node.Metallic=state.Metallic;node.Roughness=state.Roughness;
                    node.MaterialId=state.MaterialId;node.MaterialSlots=state.MaterialSlots;
                });
            foreach(var part in state.Components)
            {
                if(!Supported(part) || Baked(part) || !compatible && Material(part)) continue;
                var live=node.Components.Where(c=>c.GetType()==part.GetType() && c.CollaborationId==part.CollaborationId).ToArray();
                if(part.CollaborationId==Guid.Empty || live.Length!=1) { Lost(node.Name+" · "+part.GetType().Name);continue; }
                var current=live[0];
                if(!JsonElement.DeepEquals(Pack(current),Pack(part)) || part is PostProcessVolumeComponent &&
                    node.AssetLinks.GetValueOrDefault(".cgvolume")!=state.AssetLinks.GetValueOrDefault(".cgvolume"))
                    Difference(node.Name+" · "+part.GetType().Name,()=>{
                        part.ScriptId=current.ScriptId;part.PrefabComponentId=current.PrefabComponentId;
                        node.Components[node.Components.IndexOf(current)]=part;
                        if(part is PostProcessVolumeComponent)
                        {
                            if(state.AssetLinks.TryGetValue(".cgvolume",out var link)) node.AssetLinks[".cgvolume"]=link;
                            else node.AssetLinks.Remove(".cgvolume");
                        }
                    });
            }
            var old=node.Components.Where(Baked).ToArray();
            var desired=state.Components.Where(Baked).ToArray();
            if(compatible && (old.Length!=0 || desired.Length!=0) && !JsonElement.DeepEquals(Pack(old),Pack(desired)))
                Difference(node.Name+" · 烘焙",()=>{node.Components.RemoveAll(Baked);node.Components.AddRange(desired);});
            if(apply && compatible && entry.Slots.Length!=0) changes.Add(node.RestoreSurfaceShaders);
        }
        if(apply)
        {
            foreach(var edit in changes) edit();
            scene.NotifyStructureChanged();
        }
        return new(changed,missing,details.Take(5).ToArray(),snap.Bake);
    }
}
