using System.Numerics;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using CuiGuang.Rendering;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static int RenderShots(string input,string output,bool software)
    {
        try
        {
            var doc=new StudioDocument();
            doc.Open(input);
            ShotQueue.Run(doc.Scene,doc.ProjectRoot,doc.Settings?.RenderPipeline,Path.GetFullPath(output),software,
                Console.WriteLine,CancellationToken.None);
            return 0;
        }
        catch(Exception ex) {Console.Error.WriteLine(ex.GetBaseException().Message); return 1;}
    }
}

internal sealed partial class StudioDocument
{
    volatile string renderStatus="";
    CancellationTokenSource? renderCancel;
    Task? renderTask;
    string RunShots()
    {
        if(renderTask is {IsCompleted:false}) throw new InvalidOperationException("已有任务正在输出。");
        if(Scene.Direction.Jobs.IsEmpty) throw new InvalidOperationException("请先将镜头区间加入输出队列。");
        string root=ProjectRoot;
        string basePath=root.Length>0 ? root : Path.GetDirectoryName(FilePath) ?? "";
        if(basePath.Length==0) throw new InvalidOperationException("请先保存场景。");
        string output=Path.Combine(basePath,"Captures",DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        var snapshot=Scene.Clone();
        var pipeline=Settings?.RenderPipeline;
        renderCancel?.Dispose();
        renderCancel=new();
        var token=renderCancel.Token;
        renderStatus="准备输出 · "+output;
        renderTask=Task.Run(()=>
        {
            try
            {
                ShotQueue.Run(snapshot,root,pipeline,output,false,s=>renderStatus=s,token);
                renderStatus="已输出 · "+output;
            }
            catch(OperationCanceledException) {renderStatus="已取消，已完成帧保留在 "+output;}
            catch(Exception ex){renderStatus="输出失败 · "+ex.GetBaseException().Message;}
        });
        return "已启动独立输出，点刷新查看进度";
    }
}

internal static class ShotQueue
{
    // Each attempt begins from a clean snapshot. Replay preceding frames, including
    // their render samples, so splitting a job doesn't remove cloth or TAA history.
    internal static void Run(Scene source,string root,RenderPipelineAsset? pipeline,string folder,bool software,
        Action<string> status,CancellationToken token)
    {
        if(source.Direction.Jobs.IsEmpty)throw new InvalidDataException("场景中没有镜头输出任务。");
        if(Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new IOException("请选择空的输出文件夹，避免覆盖已有帧。");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,"queue.json"),JsonSerializer.Serialize(new{
            source.Name,source.Direction.Shots,source.Direction.Jobs
        },new JsonSerializerOptions{WriteIndented=true}));
        int failed=0;
        for(int i=0;i<source.Direction.Jobs.Length;i++)
        {
            var job=source.Direction.Jobs[i];job.Validate();
            string directory=Path.Combine(folder,$"shot-{i+1:D3}");
            Directory.CreateDirectory(directory);
            for(int attempt=0;attempt<=job.Retries;attempt++)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using var renderer=new Renderer(software);
                    Render(source.Clone(),root,pipeline,directory,job,renderer,
                        text=>status($"任务 {i+1}/{source.Direction.Jobs.Length} · 第 {attempt+1} 次 · {text}"),token);
                    break;
                }
                catch(OperationCanceledException){throw;}
                catch(Exception ex)
                {
                    string error=ex.GetBaseException().Message;
                    File.WriteAllText(Path.Combine(directory,$"attempt-{attempt+1}.txt"),error);
                    status($"任务 {i+1} · {error}");
                    if(attempt==job.Retries) failed++;
                }
            }
        }
        if(failed!=0) throw new IOException($"{failed} 项输出失败，请检查 {folder} 中的 attempt 日志。");
        status("输出完成 · "+folder);
    }

    static void Render(Scene scene,string root,RenderPipelineAsset? pipeline,string folder,ShotJob job,Renderer renderer,
        Action<string> status,CancellationToken token)
    {
        var particles=new SceneParticles();
        var camera=new FlyCamera();
        var sun=World.FindPrimaryLight(scene) ?? new GameObject("默认光") { Source=World.Light };
        int w=job.Width,h=job.Height,bytes=checked(w*h*4);
        float dt=1f/job.Fps;
        var sum=job.Samples>1 ? new ushort[bytes] : null;
        var averaged=sum==null ? null : new byte[bytes];
        scene.Start();
        float prev=-1;
        for(int index=-job.PhysicsWarmup;index<=job.End;index++)
        {
            token.ThrowIfCancellationRequested();
            if(index%job.Fps==0 || index==job.Start || index==job.End) status(index<0 ? $"物理预热 {-index}" :
                index<job.Start ? $"回放 {index}/{job.Start}" : $"输出帧 {index}/{job.End}");
            scene.Update(dt);
            particles.Step(scene,dt);
            float seconds=Math.Max(0,index)/(float)job.Fps;
            var sample=ShotTrack.Evaluate(scene,seconds,prev);
            prev=seconds;
            if(sample.HardCut) renderer.ResetShotHistory();
            camera.Match(sample.Camera,w,h);
            var frame=new RenderFrame(w,h,camera.View,camera.Projection((float)w/h),camera.Position,
                World.Sun(sun),sun.ActiveInHierarchy ? scene.SunIntensity:0,(index+job.PhysicsWarmup)*dt,
                scene.Shadows,false,false,null){CameraOverride=sample.Camera,AssetRoot=root,Pipeline=pipeline};
            // Physics warmup runs GPU wind too. Extra history frames and spatial
            // samples keep exactly the same scene time and never call Scene.Update.
            if(index<0){renderer.RenderParticles(scene,frame,particles);continue;}
            if(index==0 || sample.HardCut)
            {
                if(index==0)renderer.ResetShotHistory();
                for(int warm=0;warm<job.HistoryWarmup;warm++)
                {
                    token.ThrowIfCancellationRequested();
                    renderer.RenderParticles(scene,frame,particles);
                }
            }
            byte[] pixels=[];
            for(int s=0;s<job.Samples;s++)
            {
                token.ThrowIfCancellationRequested();
                var matrix=frame.Projection;
                if(sum!=null)
                {
                    float angle=MathF.Tau*s/job.Samples;
                    float dx=.65f*MathF.Cos(angle)/w,dy=.65f*MathF.Sin(angle)/h;
                    if(camera.Orthographic){matrix.M41+=dx;matrix.M42+=dy;}
                    else {matrix.M31+=dx;matrix.M32+=dy;}
                }
                pixels=renderer.RenderParticles(scene,frame with {Projection=matrix},particles);
                if(sum!=null && index>=job.Start)
                    for(int j=0;j<bytes;j++) sum[j]+=pixels[j];
            }
            if(index<job.Start)continue;
            if(sum!=null)
            {
                for(int j=0;j<bytes;j++)averaged![j]=(byte)((sum[j]+job.Samples/2)/job.Samples);
                Array.Clear(sum);
                pixels=averaged!;
            }
            string path=Path.Combine(folder,$"{index:D6}.png");
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w,h,96,96,PixelFormats.Bgr32,null,pixels,w*4)));
            try
            {
                using(var file=File.Create(path+".part"))png.Save(file);
                File.Move(path+".part",path,true);
            }
            finally {if(File.Exists(path+".part"))File.Delete(path+".part");}
        }
    }
}
