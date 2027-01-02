using System.Numerics;
using CuiGuang.Core;
using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public readonly record struct TextureResidency(string Name,string ObjectName,string Size,int Wanted,int Resident,
        long Bytes,long Uploaded,int LastFrame,string Status);
    public int TextureFrame=>_frameNumber;
    public long FrameMapBytes { get; private set; }
    public long PeakMapBytes { get; private set; }
    bool _streamMaps;
    readonly List<((TextureMap Texture,bool Srgb) Key,UploadedMap Map)> _pendingMipChanges=[];
    public TextureResidency[] GetTextureResidency()=>_maps.Select(kv=>{
        var t=kv.Key.Texture;var e=kv.Value;
        return new TextureResidency(t.Name,e.ObjectName,$"{t.Width} × {t.Height}",e.Wanted,e.Resident,e.Bytes,
            e.UploadFrame==_frameNumber?e.Uploaded:0,e.LastUsed,
            !e.Stream?"完整":e.Pending!=null?"准备中":e.Resident>e.Wanted?"等待上传":e.Resident<e.Wanted?"保留高精度":"已驻留");
    }).OrderByDescending(m=>m.Bytes).ToArray();

    static int Dim(int d,int level)=>Math.Max(1,d>>level);
    // A BC mip can be smaller than a block but its use as the top level of
    // a new D3D11 resource requires block-aligned dimensions.
    static bool CanPromoteMip(TextureMap t,int level)=>t.Compression==TextureCompression.None ||
        ((Dim(t.Width,level)|Dim(t.Height,level))&3)==0;
    static long MapBytes(TextureMap map,int level,bool transfer)
    {
        int w=Dim(map.Width,level),h=Dim(map.Height,level);
        if(map.Compression==TextureCompression.None)
            return transfer?(long)w*h*(map.Radiance?8:4):MipBytes(w,h,map.Radiance?8:4);
        long bytes=0;
        while(true){
            bytes+=(long)BlockTexture.Pitch(w,map.Compression)*((h+3)/4);
            if(w==1&&h==1)return bytes;
            w=Math.Max(1,w/2);h=Math.Max(1,h/2);
        }
    }

    // A bounded initial preview; refine ordinary BGRA maps on a worker, using
    // linear-light averaging only for colour maps. BC chains use their authored levels.
    static byte[] Downsample(TextureMap map,int level,bool srgb,bool preview)
    {
        int w=Dim(map.Width,level),h=Dim(map.Height,level);
        byte[] pixels=map.Bgra,result=new byte[checked(w*h*4)];
        for(int y=0;y<h;y++)for(int x=0;x<w;x++){
            int sx=(int)((long)x*map.Width/w),sy=(int)((long)y*map.Height/h);
            int right=(int)((long)(x+1)*map.Width/w),bottom=(int)((long)(y+1)*map.Height/h);
            int dx=preview?Math.Max(1,(right-sx)/2):1,dy=preview?Math.Max(1,(bottom-sy)/2):1;
            int count=0;long b=0,g=0,r=0,a=0;
            for(int j=sy;j<bottom;j+=dy)for(int i=sx;i<right;i+=dx){
                int p=(j*map.Width+i)*4;
                int blue=pixels[p],green=pixels[p+1],red=pixels[p+2];
                b+=srgb?blue*blue:blue;g+=srgb?green*green:green;r+=srgb?red*red:red;
                a+=pixels[p+3];count++;
            }
            byte Channel(long v)=>(byte)Math.Round(srgb?Math.Sqrt((double)v/count):(double)v/count);
            int dest=4*(y*w+x);
            result[dest]=Channel(b);result[dest+1]=Channel(g);result[dest+2]=Channel(r);result[dest+3]=(byte)(a/count);
        }
        return result;
    }
    ID3D11ShaderResourceView UploadLevel(TextureMap t,bool srgb,int level,byte[]? pixels=null)=>
        t.Compression!=TextureCompression.None ? UploadBlocks(t,srgb,level) :
        t.Radiance?UploadRadiance(t):UploadTexture(_device,_context,pixels??(level==0?t.Bgra:Downsample(t,level,srgb,true)),
            Dim(t.Width,level),Dim(t.Height,level),srgb);

    void NoteUpload(UploadedMap entry,TextureMap t,int level)
    {
        entry.Resident=level;entry.Bytes=MapBytes(t,level,false);
        entry.Uploaded=MapBytes(t,level,true);entry.UploadFrame=_frameNumber;
        FrameMapBytes+=entry.Uploaded;
        PeakMapBytes=Math.Max(PeakMapBytes,FrameMapBytes);
    }
    UploadedMap FirstMap(TextureMap t,bool srgb,bool material)
    {
        int level=0;
        bool stream=_streamMaps&&material&&!t.Radiance&&Math.Max(t.Width,t.Height)>=512;
        if(stream)while(Dim(Math.Max(t.Width,t.Height),level)>128 && CanPromoteMip(t,level+1))level++;
        var entry=new UploadedMap(UploadLevel(t,srgb,level)){Stream=stream,Wanted=level};
        NoteUpload(entry,t,level);
        return entry;
    }

    void RequestMaterialMaps(in Item item, in Matrix4x4 world,Vector3 centre,RenderFrame input)
    {
        var slot=item.Slot!;
        var id=item.Owner.Name;
        static bool Large(TextureMap? tex)=>tex is {Radiance:false} && Math.Max(tex.Width,tex.Height)>=512;
        if(!Large(slot.Albedo) && !Large(slot.Normal) && !Large(slot.Orm) && !Large(slot.EmissionMap))return;
        var box=item.Mesh.Extents;
        var e=Vector3.Abs(new Vector3(world.M11,world.M12,world.M13))*box.X+
            Vector3.Abs(new Vector3(world.M21,world.M22,world.M23))*box.Y+
            Vector3.Abs(new Vector3(world.M31,world.M32,world.M33))*box.Z;
        float radius=e.Length();
        float z=input.Projection.M44==1?1:Math.Max(.01f,-Vector3.Transform(centre,input.View).Z-radius);
        float size=1.3f*_height*Math.Abs(input.Projection.M22)*radius/z;
        void Request(TextureMap? tex,bool colour)
        {
            if(!Large(tex) || tex is not {Valid:true})return;
            bool srgb=colour;
            if(!_maps.TryGetValue((tex,srgb),out var m))
            {
                MapTexture(tex,srgb,true);
                m=_maps[(tex,srgb)];
            }
            int wanted=0;
            m.Stream=true;
            int side=Math.Max(tex.Width,tex.Height);
            while(Dim(side,wanted+1)>=Math.Max(128,size) && CanPromoteMip(tex,wanted+1))wanted++;
            if(m.RequestedFrame!=_frameNumber||wanted<m.Wanted){
                m.ObjectName=id;m.Wanted=wanted;m.RequestedFrame=_frameNumber;
            }
        }
        Request(slot.Albedo,true);Request(slot.Normal,false);Request(slot.Orm,false);Request(slot.EmissionMap,false);
    }

    void BeginTextureFrame(RenderPipelineAsset asset)
    {
        FrameMapBytes=0;
        _streamMaps=asset.StreamMaterialMips && _stillSample==0 && !_captureOnly;
        _pendingMipChanges.Clear();
        int workers=0;
        foreach(var (key,m) in _maps){
            if(!m.Stream)continue;
            if(m.Pending is {IsCompleted:false})workers++;
            if(!_streamMaps)m.Wanted=0;
            if(m.Wanted==m.Resident){m.SmallSince=0;m.Pending=null;continue;}
            if(_streamMaps && m.RequestedFrame<_frameNumber-1)continue;
            if(m.Resident<m.Wanted && ++m.SmallSince<45)continue;
            if(m.Resident>m.Wanted)m.SmallSince=0;
            _pendingMipChanges.Add((key,m));
        }
        _pendingMipChanges.Sort(static (a,b)=>(b.Map.Resident-b.Map.Wanted).CompareTo(a.Map.Resident-a.Map.Wanted));
        long budget=Math.Clamp(asset.MipUploadKiB,64,262144)*1024L;
        // Replace resources only before any draws reference their SRVs. Reusing a
        // single mapping across instances makes the most detailed request win.
        foreach(var (key,m) in _pendingMipChanges){
            var t=key.Texture;
            int level=_streamMaps?Math.Max(m.Wanted,m.Resident-1):0;
            byte[]? pixels=null;
            if(level!=0 && t.Compression==TextureCompression.None){
                if(m.Pending==null || m.Preparing!=level){
                    if(workers>=2)continue;
                    m.Preparing=level;workers++;
                    m.Pending=Task.Run(()=>Downsample(t,level,key.Srgb,false));
                    continue;
                }
                if(!m.Pending.IsCompleted)continue;
                pixels=m.Pending.GetAwaiter().GetResult();
            }
            long bytes=MapBytes(t,level,true);
            if(_streamMaps && FrameMapBytes!=0 && FrameMapBytes+bytes>budget)continue;
            var next=UploadLevel(t,key.Srgb,level,pixels);
            var previous=m.View;m.View=next;previous.Dispose();
            m.Pending=null;m.SmallSince=0;
            NoteUpload(m,t,level);
        }
        _pendingMipChanges.Clear();
    }
}
