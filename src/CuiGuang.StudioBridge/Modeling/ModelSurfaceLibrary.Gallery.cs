using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelSurfaceLibrary
{
    internal const int Columns=5, Rows=4;
    internal static ModelDocument Gallery()
    {
        var doc=new ModelDocument { Materials=[] };
        const int slices=72,rings=36;
        for(int index=0;index<All.Length;index++)
        {
            var preset=All[index];
            int slot=doc.AddMaterial(Apply(preset));
            var center=new Vector3(2*(index%Columns)+1-Columns,Rows-1-2*(index/Columns),0);
            int[] previous=new int[slices+1],current=new int[slices+1];
            void Tri(int a,int b,int c)
            {
                if(a==b || b==c || c==a)return;
                doc.Indices.AddRange([a,b,c]);
                doc.FaceMaterials.Add(slot);
            }
            for(int j=0;j<=rings;j++)
            {
                float v=(float)j/rings;
                var (r,h)=MathF.SinCos(v*MathF.PI);
                for(int i=0;i<=slices;i++)
                {
                    float u=(float)i/slices;
                    var (s,c)=MathF.SinCos((u-.5f)*MathF.Tau);
                    if(i>0 && (j==0 || j==rings))current[i]=current[0];
                    else
                    {
                        current[i]=doc.Vertices.Count;
                        doc.Vertices.Add(center+.86f*new Vector3(r*s,h,r*c));
                        doc.UV.Add(new Vector2((j==0||j==rings)?.5f:3*u-1,1.5f*v-.25f));
                        doc.Weights.Add(ModelWeight.Rigid(0));
                    }
                    if(i==0 || j==0)continue;
                    Tri(previous[i-1],current[i-1],current[i]);
                    Tri(previous[i-1],current[i],previous[i]);
                }
                (previous,current)=(current,previous);
            }
        }
        doc.ObjectParts();
        for(int i=0;i<doc.Objects.Count;i++)doc.Objects[i]=doc.Objects[i] with {Name=doc.Materials[i].Name};
        doc.Validate();
        return doc;
    }
}

internal sealed partial class ModelStudio
{
    async Task OpenGallery()
    {
        if(!MayDiscard())return;
        await BlockUi("正在生成材质球和贴图…",async ()=>
        {
            var doc=await Task.Run(ModelSurfaceLibrary.Gallery);
            smooth=true;
            Replace(doc,"材质样本");
            libraryOpen=true;
            surfaceGroup=0;
            Look(0,0);
            view.Fit();
            SetStage(Stage.Material);
            Tell("点选球体查看材质。在右侧调整参数，也可另存 .cgmat 供其它模型使用。");
        });
    }
}

internal sealed partial class ModelView
{
    // Render all swatches in one GPU pass under the same studio lights.
    internal BitmapSource GalleryAtlas(int size)
    {
        FlushFrame();
        if(!EngineActive || renderer==null)throw new InvalidOperationException(RenderError??"需要引擎渲染。");
        int w=size*ModelSurfaceLibrary.Columns,h=size*ModelSurfaceLibrary.Rows;
        var camera=7*Vector3.UnitZ;
        var frame=MakeFrame() with { Width=w,Height=h,CameraPosition=camera,
            Projection=Matrix4x4.CreateOrthographic(2*ModelSurfaceLibrary.Columns*scale,2*ModelSurfaceLibrary.Rows*scale,.01f,24),
            View=Matrix4x4.CreateLookAt(camera,Vector3.Zero,Vector3.UnitY),
            SunDirection=UpdateStudioLights(),ViewMode=Core.SceneViewMode.Lit };
        var pixels=renderer.Render(scene,frame);
        return BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
    }
}
