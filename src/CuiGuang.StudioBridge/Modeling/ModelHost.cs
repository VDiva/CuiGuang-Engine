using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Threading;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge.Modeling;

// One dispatcher per project window. Its lifetime follows the parent's input pipe,
// independent of scene reloads, viewport restarts and individual window visibility.
internal static class ModelHost
{
    static void Report(Exception error)
    {
        try { Console.WriteLine("error:"+error.GetBaseException().Message.ReplaceLineEndings(" ")); }
        catch(IOException) { }
    }

    internal static int Run(string root)
    {
        int exit=0;
        var thread=new Thread(()=>
        {
            try
            {
                var dispatcher=Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                var studio=ModelStudio.Prewarm(root);
                var rig=ModelRigWindow.Prewarm(root);
                studio.OpenRig=rig.OpenOrActivate;
                int windows=2;
                void Closed(object? sender,EventArgs args)
                {
                    if(--windows==0) dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
                studio.Closed+=Closed;
                rig.Closed+=Closed;
                _=Task.Run(async ()=>
                {
                    try
                    {
                        // Serialize opens, including asynchronous imports. Never pump a
                        // second switch inside the previous file's discard prompt.
                        while(Console.ReadLine() is { } line)
                        {
                            try
                            {
                                var job=JsonSerializer.Deserialize<Request>(line)
                                    ?? throw new InvalidDataException("缺少工作台请求。");
                                await dispatcher.InvokeAsync(async ()=>
                                {
                                    await WaitForDialog();
                                    await Open(root,studio,rig,job);
                                }).Task.Unwrap();
                            }
                            catch(Exception e) { Report(e); }
                        }
                    }
                    catch(IOException) { }
                    finally
                    {
                        await dispatcher.InvokeAsync(async ()=>
                        {
                            await WaitForDialog();
                            // If the user cancels, let that window stay open on its
                            // own until the next close. Never kill an unsaved editor.
                            studio.OpenRig=null;
                            rig.Shutdown();
                            studio.Shutdown();
                        }).Task.Unwrap();
                    }
                });
                Dispatcher.Run();
            }
            catch(Exception e) { Report(e); exit=1; }
        }) { Name="Model workbenches" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exit;
    }

    static async Task WaitForDialog()
    {
        while(ComponentDispatcher.IsThreadModal) await Task.Delay(100);
    }

    sealed record Request(string op,string? path);

    static async Task Open(string root,ModelStudio studio,ModelRigWindow rig,Request job)
    {
        if(job is { op:"model", path:null }) { await studio.OpenOrActivate(null); return; }
        if(job.path is not { } file || !Path.IsPathFullyQualified(file) ||
            Path.GetExtension(file).ToLowerInvariant() is not (".fbx" or ".obj" or ".glb" or ".gltf" or ".cgmodel"))
            throw new InvalidDataException("请检查模型文件和格式。");
        if(job.op is "rig" or "create")
        {
            if(string.IsNullOrEmpty(root)) throw new InvalidDataException("请先打开项目。");
            file=ProjectDatabase.Inside(Path.Combine(root,"Assets"),file);
        }
        if(job.op=="create" && file.EndsWith(".fbx",StringComparison.OrdinalIgnoreCase))
        {
            file=await Task.Run(()=>ProjectFbx.Create(ProjectDatabase.Open(root),Path.GetDirectoryName(file)!,Path.GetFileName(file)));
            Console.WriteLine("created:"+file);
        }
        else if(!File.Exists(file)) throw new FileNotFoundException("找不到模型文件。");
        else if(job.op=="rig" && !file.EndsWith(".obj",StringComparison.OrdinalIgnoreCase))
        {
            await rig.OpenOrActivate(file);
            return;
        }
        else if(job.op!="model") throw new InvalidDataException("不支持此工作台请求。");
        await studio.OpenOrActivate(file);
    }
}
