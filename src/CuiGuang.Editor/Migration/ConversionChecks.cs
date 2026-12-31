using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;

namespace CuiGuang.Editor;

partial class Studio
{
    async Task CheckConversion(string source, string dir)
    {
        // Convert into a new project. Never compile sources from the input Unity repository.
        string target = Path.Combine(dir,Guid.NewGuid().ToString("N"),"UnityFrameWork");
        var result = await Task.Run(()=>UnityProject.ConvertProject(source,target));
        if (result.Errors.Length>0) throw new InvalidDataException(string.Join("\n",result.Errors));
        SwitchProject(Path.Combine(target,result.Project));
        if (project?.Root!=target || scene.Name!="Boot") throw new InvalidDataException("启动场景无效。");
        OpenFramework();
        await Task.Delay(350);
        UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)ActualWidth,(int)ActualHeight,96,96,PixelFormats.Pbgra32);
        bitmap.Render(this);
        WritePng(bitmap,Path.Combine(dir,"framework.png"));
        var expected = Path.Combine(target,"Assets","FrameWork","Scripts")+Path.DirectorySeparatorChar;
        var sources=Directory.GetFiles(project.AssetRoot,"*.cs",SearchOption.AllDirectories);
        if (sources.Length==0 || sources.Any(p => !p.StartsWith(expected,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("转换结果中有非生成的代码。");
        trusted = true;
        try
        {
            if (!await CompileScripts()) throw new InvalidOperationException("生成脚本编译失败。");
            var original=scene;
            TogglePlay();
            for(int i=0; i<200 && !FrameWork.FrameworkLauncher.HotUpdateStarted; i++) await Task.Delay(25);
            if (!playing || !FrameWork.FrameworkLauncher.HotUpdateStarted || FrameWork.UiManager.GetCamera()==null)
                throw new InvalidOperationException("框架启动未完成。");
            PausePreview();
            float t=sceneTime;
            StepPreview();
            if (!paused || sceneTime<=t) throw new InvalidOperationException("单步运行无效。");
            TogglePlay();
            if (scene!=original || FrameWork.FrameworkLauncher.IsRunning) throw new InvalidOperationException("停止时没有还原场景。");
            if (args.Contains("--package"))
            {
                var export=WriteGame(dir,scene.Clone(),await FindPlayer(),scriptBytes,target);
                File.WriteAllText(Path.Combine(dir,"framework-export.txt"),export);
            }
            File.WriteAllText(Path.Combine(dir,"framework.txt"),"PASS conversion, framework console, C# build, play, UI camera, pause, step and stop\n");
        }
        finally { trusted=false; }
    }
}
