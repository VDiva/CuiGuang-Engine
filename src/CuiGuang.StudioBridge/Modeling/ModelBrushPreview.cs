using System.Numerics;
using CuiGuang.Rendering;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelEngineMesh
{
    internal void ShowBrush(int id,byte[] bytes,int channel)
    {
        const int area=512*512*4;
        TextureMap Map(int k)=>new("笔刷预览",512,512,bytes[(area*k)..(area*(k+1))]);
        var color=channel is 0 or 5?Map(0):null;
        var orm=channel is 1 or 2 or 5?Map(1):null;
        var normal=channel is 4 or 5?Map(2):null;
        for(int i=0;i<batches.Count;i++)
        {
            if(batches[i].Slot!=id)continue;
            var slot=Actor.MaterialSlots[i];
            if(color!=null){slot.Albedo=color;slot.Tint=Vector4.One;}
            if(orm!=null){slot.Orm=orm;slot.Metallic=slot.Roughness=1;}
            if(normal!=null)slot.Normal=normal;
        }
    }
}
internal sealed partial class ModelView
{
    bool brushUnavailable;
    byte[]? previewBytes;
    int drawn;
    long lastPreview;
    internal string? BrushError;
    internal void ResetBrush(){previewBytes=null;drawn=0;lastPreview=0;}
    internal void PreviewStroke(int slot,ModelMaterial material,List<PaintDab> pending,int layer)
    {
        if(!EngineActive || renderer==null || brushUnavailable || pending.Count==0 || pending[^1].Channel==3 ||
            pending[^1].Stamp!=null || Environment.TickCount64-lastPreview<32)return;
        try
        {
            lastPreview=Environment.TickCount64;
            previewBytes??=[..SurfacePaint.Pixels(material.Albedo,SurfacePaint.Srgb(material.BaseColor),512),
                ..SurfacePaint.Pixels(material.MetallicRoughness,new(1,material.Roughness,material.Metallic),512),
                ..SurfacePaint.Pixels(material.Normal,Vector3.One,512,true)];
            float strength=material.Paint?.Layers.ElementAtOrDefault(layer)?.Opacity??1;
            var points=new List<Renderer.BrushPoint>();
            for(int i=drawn;i<pending.Count;i++)
            {
                var p=pending[i];
                void Point(int group)=>points.Add(new(new(p.UV,p.Radius,p.Opacity*strength),new(p.Rgb,1),
                    new(p.Channel==1?p.Amount:p.Metallic,p.Channel==2?p.Amount:p.Rough,p.Relief,group)));
                if(p.Channel==5){Point(0);Point(1);Point(2);}else Point(p.Channel switch{0=>0,4=>2,_=>1});
            }
            Device.BrushPreview(previewBytes,[..points]);
            drawn=pending.Count;
            engineMesh.ShowBrush(slot,previewBytes,pending[^1].Channel);RequestFrame();
        }
        catch(Exception ex)
        {
            // Lost devices and legacy drivers still use the CPU compositor.
            BrushError=ex.Message;brushUnavailable=true;ResetBrush();RefreshMaterials();
        }
    }
    internal void CheckBrushCompute()
    {
        var pixels=new byte[512*512*12];
        Device.BrushPreview(pixels,[new(new(.5f,.5f,.1f,1),new(1,0,0,1),default)]);
        int k=(256*512+256)*4;
        if(pixels[k+2]!=255 || pixels[k]!=0 || pixels[0]!=0)throw new InvalidDataException("GPU 画笔输出无效。");
    }
}
