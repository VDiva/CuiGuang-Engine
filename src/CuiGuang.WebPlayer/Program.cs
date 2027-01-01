using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Text;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Core.Audio;
using CuiGuang.PlayKit.Effects;
using CuiGuang.Runtime;

[System.Runtime.Versioning.SupportedOSPlatform("browser")]
public static partial class WebPlayer
{
    const string Root="/game";
    static readonly FlyCamera camera=new();
    static readonly SceneParticles particles=new();
    static readonly MemoryStream frame=new();
    static readonly BinaryWriter output=new(frame);
    static readonly Dictionary<object,int> assets=new(ReferenceEqualityComparer.Instance);
    static readonly Dictionary<string,byte[]> images=new();
    static readonly HashSet<object> used=new(ReferenceEqualityComparer.Instance);
    static readonly List<(GameObject Owner,HudComponent Spec,Vector4 Bounds,Vector4? Clip)> buttons=[];
    static readonly Queue<AudioSourceComponent> audio=[];
    static readonly Dictionary<AudioSourceComponent,(int Id,GameObject Owner)> loops=[];
    static AudioMix? mix;
    static int voiceId;
    static PlaySession game=null!;
    static ScriptLibrary? library;
    static int sequence;
    public static void Main() { }

    [JSImport("read","saves")]
    internal static partial string? ReadSave(string path);
    [JSImport("write","saves")]
    internal static partial void WriteSave(string path,string json,bool rotate);
    [JSImport("importKey","gameData")]
    internal static partial Task<JSObject> ImportKey(byte[] key);
    [JSImport("decrypt","gameData")]
    internal static partial Task<JSObject> Decrypt(JSObject key,byte[] nonce,byte[] block);

    // Open the backing store between Prepare and Start, before running any Awake or Start.
    [JSExport]
    public static async Task<string> Prepare(byte[] package)
    {
        // Keep one package-sized buffer. No ZIP content reaches the game before every tag verifies.
        using var key=await ImportKey(PortablePackage.DeriveKey(package));
        int position=0;
        foreach (var (range,nonce) in PortablePackage.Chunks(package.Length))
        {
            using var result=await Decrypt(key,nonce,package[range]);
            var plain=result.GetPropertyAsByteArray("plain")!;
            plain.CopyTo(package,position);
            position+=plain.Length;
        }
        CuiGuang.Gameplay.AdventureDemo.Register();
        using var archive=new ZipArchive(new MemoryStream(package,0,position,false),ZipArchiveMode.Read);
        archive.ExtractToDirectory(Root);
        var settings=ProjectSettings.Load(Root);
        return System.Text.Json.JsonSerializer.Serialize(new
        {
            settings.ApplicationIdentifier,
            settings.Input.VirtualStick,
            Actions=settings.Input.Resolve().Where(a=>!string.IsNullOrWhiteSpace(a.Touch))
        });
    }

    [JSExport]
    public static string Start()
    {
        CuiGuang.Gameplay.PortableSaves.Read=ReadSave;
        CuiGuang.Gameplay.PortableSaves.Write=WriteSave;
        string path=Root+"/Scripts.dll";
        if(File.Exists(path)) library=new ScriptLibrary(File.ReadAllBytes(path));
        Restart();
        var product=game.Settings.ProductName;
        return string.IsNullOrWhiteSpace(product) ? game.Scene.Name : product;
    }

    static void Restart()
    {
        game?.Dispose();
        audio.Clear();
        loops.Clear();
        mix=null;
        particles.Reset();
        buttons.Clear();
        game=new PlaySession(SceneFile.Load(Root+"/Game.cgs")) { Burst=particles.Burst,PlayAudio=audio.Enqueue };
        game.SceneChanged+=()=> { particles.Reset(); buttons.Clear(); };
        game.Start(library,Root);
    }

    static void Put<T>(T item) where T:unmanaged => output.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref item,1)));
    static void Blob(byte[] bytes) { output.Write(bytes.Length); output.Write(bytes); }
    static void Text(string text)=>Blob(Encoding.UTF8.GetBytes(text));

    // Send geometry and texture data only on first use. JS retires the same ids after each frame.
    static bool First(object item)
    {
        used.Add(item);
        if(assets.TryGetValue(item,out int id)) { output.Write(id); return false; }
        assets.Add(item,++sequence);
        output.Write(-sequence);
        return true;
    }

    // The WebGL pass consumes the same four vectors per instance as D3D11.
    // Preserve output order and transfer image data only when a texture changes.
    static void ParticleDraw(float projectionY)
    {
        var items=particles.Items;
        for(int first=0; first<items.Count;)
        {
            var head=items[first];
            var material=head.Output;
            int end=first+1;
            while(end<items.Count && items[end].Output==material && items[end].PlaneX==head.PlaneX &&
                items[end].PlaneZ==head.PlaneZ) end++;
            output.Write(11);
            output.Write(end-first);
            output.Write(material==null ? -1 : (int)material.Style);
            output.Write(material==null ? 0 : (int)material.Blend);
            Put(new Vector4(material?.Columns??1,material?.Rows??1,Math.Abs(projectionY),0));
            Put(head.PlaneX);
            Put(head.PlaneZ);
            Put(new Vector4(material?.TailWidth??1,material?.Tiling??1,material?.Flow??0,material?.Density??1));
            Put(new Vector2((material?.Spin??0)*MathF.Tau,Time.time));
            if(material is {Style:FxStyle.Mesh,MeshFaces:{} faces})
            {
                if(First(faces))
                {
                    output.Write(faces.Length);
                    output.Write(MemoryMarshal.AsBytes(faces.AsSpan()));
                }
            }
            else output.Write(0);
            if(material?.Texture is {} image)
            {
                if(First(image))
                {
                    output.Write(image.Width);
                    output.Write(image.Height);
                    Blob(image.Bgra);
                }
            }
            else output.Write(0);
            for(int i=first;i<end;i++)
            {
                var particle=items[i];
                var tint=UiRichText.SceneColor(particle.Color);
                tint*=new Vector4(particle.EmissionGain,particle.EmissionGain,particle.EmissionGain,particle.Opacity);
                Put(new Vector4(particle.Position,material==null ? particle.DisplaySize : particle.Size*.1f));
                Put(tint);
                Put(new Vector4(particle.Tail??particle.Position,particle.Tail.HasValue?1:0));
                Put(new Vector4(particle.Age,particle.Age/particle.Life,particle.FrameIndex,particle.Seed));
            }
            first=end;
        }
    }

    static void MeshDraw(Mesh mesh,Matrix4x4 world,Vector4 tint,MaterialSlot? slot,Graphic2DComponent? sprite=null,
        string? texture=null)
    {
        if(mesh.VertexCount==0 || mesh.Indices.Length==0) return;
        var animation = sprite == null ? slot?.Animation : null;
        var glow = sprite == null ? slot?.EmissionMap : null;
        bool extended = animation != null || glow != null || slot?.AlphaMode is MaterialAlphaMode.Mask or MaterialAlphaMode.Opaque;
        output.Write(extended ? 10 : 1);
        if(First(mesh))
        {
            output.Write(mesh.VertexCount);
            output.Write(mesh.Indices.Length);
            output.Write(MemoryMarshal.AsBytes(mesh.Vertices.AsSpan()));
            output.Write(MemoryMarshal.AsBytes(mesh.Indices.AsSpan()));
        }
        var map=slot?.Albedo;
        var pixels=map?.Bgra??mesh.BaseColorBgra;
        if((texture ?? sprite?.Texture) is {Length:>0} name)
        {
            if(!images.TryGetValue(name,out pixels))
            {
                using var stream=Resources.OpenStream(name);
                using var buffer=new MemoryStream();
                stream.CopyTo(buffer);
                images[name]=pixels=buffer.ToArray();
            }
            if(First(pixels)) { output.Write(0); output.Write(0); Blob(pixels); }
        }
        else if(pixels!=null)
        {
            if(First(pixels))
            {
                output.Write(map?.Width??mesh.TextureWidth);
                output.Write(map?.Height??mesh.TextureHeight);
                Blob(pixels);
            }
        }
        else output.Write(0);
        Put(world);
        if (slot != null && slot.Tint.HasValue) tint=slot.Tint.Value;
        output.Write(tint.X); output.Write(tint.Y); output.Write(tint.Z); output.Write(tint.W);
        Put(slot?.Tiling??Vector2.One);
        var scroll = (animation?.Scroll ?? Vector2.Zero) * Time.time;
        Put((slot?.Offset??Vector2.Zero) + new Vector2(scroll.X % 1, scroll.Y % 1));
        output.Write(sprite==null?Math.Max(0,slot is {Emission:>=0}?slot.Emission:mesh.Material.Emission):-1f);
        if (!extended) return;
        var (sin, cos) = MathF.SinCos(MathF.Tau * (((animation?.Rotation ?? 0) * Time.time) % 1));
        Put(new Vector4(sin, cos - 1, animation is { WorldXZ:true } ? 1 : 0, animation?.Dissolve ?? 0));
        float pulse = animation is { PulseHz: > 0 } ? .5f + .5f * MathF.Cos(MathF.Tau * Time.time * animation.PulseHz) : 1;
        Put(new Vector4(animation?.Fresnel ?? 0, animation?.FresnelPower ?? 4, pulse, glow != null ? 1 : 0));
        Put(new Vector4(camera.Position, slot?.AlphaMode switch
        {
            // Zero selects blending in the WebGL packet. A zero-cutoff mask accepts
            // every texel and writes full alpha, just like the opaque branch.
            MaterialAlphaMode.Opaque => -1, MaterialAlphaMode.Mask => slot.AlphaCutoff > 0 ? slot.AlphaCutoff : -1, _ => 0
        }));
        if (glow == null) output.Write(0);
        else if (First(glow))
        {
            output.Write(glow.Width);
            output.Write(glow.Height);
            Blob(glow.Bgra);
        }
    }

    // The browser HUD draws axis-aligned canvas rectangles. Keep its input mask and
    // drawing clip identical, including the intersection of nested scroll views.
    static Vector4? ScrollClip(GameObject owner,int width,int height)
    {
        Vector4? clip=null;
        for(var parent=UiLayout.ScrollParent(owner);parent!=null;parent=UiLayout.ScrollParent(parent))
        {
            if(!UiLayout.TryResolve(parent,width,height,out var box) || !box.Visible) return Vector4.Zero;
            var r=clip??new Vector4(0,0,width,height);
            clip=new Vector4(Math.Max(r.X,box.X),Math.Max(r.Y,box.Y),
                Math.Min(r.Z,box.X+box.Width),Math.Min(r.W,box.Y+box.Height));
        }
        return clip;
    }

    // Four standard gamepad slots, each with presence, XInput mask, four axes and two triggers.
    static int ReadGamepads(ReadOnlySpan<byte> bytes, Span<GamepadState> pads)
    {
        if (bytes.Length != 4*13) return 0;
        int count=0;
        for(int i=0;i<4;i++)
        {
            var p=bytes.Slice(i*13,13);
            if(p[0]!=0) pads[count++]=new(i,(PadButtons)BinaryPrimitives.ReadUInt16LittleEndian(p[1..]),
                BinaryPrimitives.ReadInt16LittleEndian(p[3..]),BinaryPrimitives.ReadInt16LittleEndian(p[5..]),
                BinaryPrimitives.ReadInt16LittleEndian(p[7..]),BinaryPrimitives.ReadInt16LittleEndian(p[9..]),p[11],p[12]);
        }
        return count;
    }

    static void SendAudio()
    {
        if (mix==null) output.Write(7); // release every voice from an earlier play session
        if (mix!=game.Mixer)
        {
            mix=game.Mixer;
            output.Write(8);
            output.Write(mix.Gain(AudioBus.Sfx)); output.Write(mix.Gain(AudioBus.Music));
            output.Write(mix.Gain(AudioBus.Voice)); output.Write(mix.Master);
        }
        foreach(var (source,record) in loops)
            if(!source.Enabled || !source.Loop || !record.Owner.ActiveInHierarchy ||
                !record.Owner.Components.Contains(source) || !game.Scene.Objects.Contains(record.Owner))
            {
                output.Write(6); output.Write(record.Id);
                loops.Remove(source);
            }
        while(audio.TryDequeue(out var sound))
        {
            if(!float.IsFinite(sound.Volume) || sound.Volume<=0 || RuntimeAssets.AudioPath(Root,sound.File) is not {} path) continue;
            int id=++voiceId;
            if(sound.Loop)
            {
                var owner=game.Scene.Objects.FirstOrDefault(o=>o.ActiveInHierarchy && o.Components.Contains(sound));
                if(owner==null || !sound.Enabled) continue;
                if(loops.TryGetValue(sound,out var old)) { output.Write(6); output.Write(old.Id); }
                loops[sound]=(id,owner);
            }
            output.Write(5); output.Write(id);
            output.Write(sound.Bus switch {AudioBus.Music=>1,AudioBus.Voice=>2,AudioBus.Master=>3,_=>0});
            output.Write(Math.Min(1,sound.Volume)); output.Write(sound.Loop?1:0); Blob(File.ReadAllBytes(path));
        }
    }

    [JSExport]
    public static byte[] Frame(double dt,int width,int height,string keys,double x,double y,double wheel,string text,double wheelX,byte[] devices)
    {
        if(game.RestartRequested) Restart();
        var point=new Vector2((float)x,(float)y);
        Span<GamepadState> pads=stackalloc GamepadState[4];
        int count=ReadGamepads(devices,pads);
        Input.Sample(keys.Split(' ',StringSplitOptions.RemoveEmptyEntries),point,new Vector2((float)wheelX,(float)wheel),pads[..count]);
        UiInput.TextInput=text;
        if(Input.GetMouseButtonDown(0))
        {
            for(int i=buttons.Count-1;i>=0;i--)
            {
                var (owner,spec,b,clip)=buttons[i];
                if(clip is {} r && (x<r.X || y<r.Y || x>=r.Z || y>=r.W)) continue;
                float u=(point.X-b.X)/b.Z,v=(point.Y-b.Y)/b.W;
                if(u>=0 && v>=0 && u<1 && v<1)
                {
                    if(!UiInput.DeferScrollClick(game,owner,spec,new(u,v)))
                        UiInput.Activate(game,owner,spec,u,v);
                    break;
                }
            }
        }
        game.Step((float)dt);
        if(!game.Paused) particles.Step(game.Scene,Time.deltaTime);
        frame.SetLength(0);
        buttons.Clear();
        used.Clear();
        var main=World.FindMainCamera(game.Scene);
        if(main!=null) camera.Match(main,width,height);
        var projection=camera.Projection((float)width/height);
        var vp=new UiView(game.Scene,width,height,camera.View,projection,false).ViewProjection;
        Put(vp);
        Put(main?.Get<CameraComponent>() is {SolidBackground:true} cam?cam.ClearColor:new Vector4(.14f,.21f,.30f,1));
        output.Write(Input.CursorLocked?1:0);
        var visible=game.Scene.Objects.Where(o=>o.ActiveInHierarchy).ToArray();
        foreach(var o in visible)
            for(int i=0;i<o.Meshes.Count;i++)
                MeshDraw(o.Meshes[i],o.World,o.Tint,o.MaterialSlots.GetValueOrDefault(i));
        foreach(var (owner,sprite) in visible.SelectMany(o=>o.Components.OfType<Graphic2DComponent>()
            .Where(g=>g.Enabled).Select(g=>(o,g))).OrderBy(t=>t.g.SortingOrder))
        {
            if(sprite is Skeleton2DComponent skeleton)
            {
                foreach(var part in skeleton.Parts)
                    MeshDraw(part.Mesh,part.Local * owner.World,sprite.Tint * owner.Tint * part.Tint,null,sprite,part.Texture);
                continue;
            }
            if(sprite.Geometry is not {} mesh) continue;
            var slot=new MaterialSlot();
            sprite.ApplyUV(slot);
            MeshDraw(mesh,owner.World,sprite.Tint*owner.Tint,slot,sprite);
        }
        bool rasterStage=false;
        foreach(var stage in visible.Select(o=>o.Get<Stage2DComponent>()).OfType<Stage2DComponent>())
        {
            if(stage.Pixels.Length==0) continue;
            rasterStage=true;
            output.Write(2); output.Write(stage.FrameWidth); output.Write(stage.FrameHeight);
            output.Write(MemoryMarshal.AsBytes(stage.Pixels));
        }
        if(!rasterStage) ParticleDraw(projection.M22);
        else foreach(var p in particles.Items)
        {
            var pos=Vector4.Transform(new Vector4(p.Position,1),vp);
            if(pos.W<=0 || pos.Z<0 || pos.Z>pos.W) continue;
            output.Write(3);
            Put(new Vector4((1+pos.X/pos.W)*width*.5f,(1-pos.Y/pos.W)*height*.5f,p.DisplaySize,p.Opacity));
            Text(p.Color);
        }
        foreach(var o in visible.OrderBy(UiManager.GetLayer).ThenBy(UiLayout.SortingLayer))
        foreach(var h in o.Components.OfType<HudComponent>())
        {
            if(!h.Enabled || (h.OnlyOnWin && !game.Won)) continue;
            string label=UiRichText.PlainText(h.DisplayText(game));
            float size=Math.Clamp(h.FontSize,6,256);
            bool button=UiInput.Clickable(h);
            var bounds=new Vector4(width*h.X/100,height*h.Y/100,Math.Max(56,label.Length*size*.8f+20),size*1.65f);
            Vector4? clip=null;
            if(UiLayout.TryResolve(o,width,height,out var box))
            {
                if(!box.Visible) continue;
                bounds=new(box.X,box.Y,box.Width,box.Height);
                size*=box.Scale;
                clip=ScrollClip(o,width,height);
                if(clip is {} r && (r.Z<=r.X || r.W<=r.Y || bounds.X>=r.Z || bounds.Y>=r.W ||
                    bounds.X+bounds.Z<=r.X || bounds.Y+bounds.W<=r.Y)) continue;
            }
            if(button && h.Widget?.RaycastTarget!=false) buttons.Add((o,h,bounds,clip));
            bool background=h.Widget?.Kind==UiKind.Image && UiLayout.IsScrollView(o);
            var style = h.Kind == HudKind.Button ? h.ButtonStyle : null;
            output.Write(4); Put(bounds); output.Write(size);
            output.Write((button?1:0)|(clip.HasValue?2:0)|(background?4:0)|(style != null ? 8 : 0));
            if(clip is {} mask) Put(mask);
            if (style != null)
            {
                var p = Input.MousePosition;
                bool over = p.X >= bounds.X && p.Y >= bounds.Y && p.X < bounds.X+bounds.Z && p.Y < bounds.Y+bounds.W &&
                    (clip is not {} c || p.X >= c.X && p.Y >= c.Y && p.X < c.Z && p.Y < c.W);
                Text(style.Background(UiInput.ButtonState(game, o, h, over, Input.GetMouseButton(0))));
            }
            Text(h.Color); Text(label);
        }
        SendAudio();
        output.Write(0);
        foreach(var key in assets.Keys.Where(k=>!used.Contains(k)).ToArray()) assets.Remove(key);
        return frame.ToArray();
    }
}
