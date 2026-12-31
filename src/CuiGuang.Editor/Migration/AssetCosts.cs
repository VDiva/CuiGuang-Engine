using System.IO;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using CuiGuang.Runtime;

namespace CuiGuang.Editor;

partial class Studio
{
    // These are review hints, not import limits. No resolution or quality is changed.
    static IEnumerable<AuditRow> ReviewImportCosts(ProjectAsset[] files, string? root, CancellationToken token)
    {
        if (root==null) yield break;
        const long mib=1024*1024;
        foreach(var file in files.Where(f=>!f.IsFolder))
        {
            token.ThrowIfCancellationRequested();
            AuditRow Note(string kind,string detail)=>new(Finding.Warning,Path.GetRelativePath(root,file.Path),"—",
                kind,file.Name,detail,AssetPath:file.Path);
            if(file.Size>=32*mib)
                yield return Note("大文件",$"{file.Size/(double)mib:F1} MiB，请检查是否需要在首场景加载。");
            if(file.Extension==".wav" && file.Size>=4*mib)
                yield return Note("音频",$"未压缩音频占 {file.Size/(double)mib:F1} MiB，可评估流式播放或压缩副本。");
            if(file.Extension is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tiff")
            {
                AuditRow? result=null;
                try
                {
                    using var input=File.OpenRead(file.Path);
                    var decoder=BitmapDecoder.Create(input,BitmapCreateOptions.DelayCreation|BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
                    int w=decoder.Frames[0].PixelWidth, h=decoder.Frames[0].PixelHeight;
                    if(w>2048 || h>2048)
                        result=Note("纹理",$"{w} × {h}，按 RGBA8 估算单层 {w*(double)h*4/mib:F1} MiB，请检查导入尺寸。");
                }
                catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
                { result=Note("纹理","无法读取图像尺寸    "+ex.Message); }
                if(result!=null) yield return result;
            }
        }
        const string prefix = "Assets/FrameWork/Asset/";
        foreach (var group in files.Where(f=>!f.IsFolder && Path.GetRelativePath(root,f.Path).Replace('\\','/').StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
            .GroupBy(f=>Path.GetFileNameWithoutExtension(f.Path)+f.Extension,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1))
            foreach (var file in group)
                yield return new AuditRow(Finding.Warning,Path.GetRelativePath(root,file.Path),"—","框架同名资源",file.Name,
                    "使用子目录或 GUID 作为 ABMrg 地址，避免短名称冲突。",AssetPath:file.Path);
    }
}
