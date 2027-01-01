using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.StudioBridge.Modeling;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    internal void CreateMcpFbx(string file) =>
        ProjectFbx.Create(ResourceDatabase(),Path.GetDirectoryName(file)!,Path.GetFileName(file));
}

static partial class Program
{
    // Resolve at both the scene and workbench boundaries. A pipe client may
    // bypass the stdio server, so never accept a raw OS destination here.
    internal static string McpProjectPath(string? root,string relative)
    {
        if(string.IsNullOrEmpty(root)) throw new InvalidOperationException("请先打开项目。");
        relative=relative.Replace('\\','/');
        if(!relative.StartsWith("Assets/",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请使用 Assets/ 开头的项目相对路径。");
        try { foreach(var part in relative.Split('/')) StudioDocument.ValidateAssetName(part); }
        catch(ArgumentException e) { throw new InvalidDataException(e.Message,e); }
        var assets=ProjectDatabase.Inside(root,Path.Combine(root,"Assets"));
        return ProjectDatabase.Inside(assets,Path.Combine(root,relative));
    }

    internal static string ModelAssetPath(string? root,string relative,bool mustExist)
    {
        string file=McpProjectPath(root,relative);
        if(Path.GetExtension(file).ToLowerInvariant() is not (".glb" or ".gltf" or ".obj" or ".fbx" or ".cgmodel"))
            throw new InvalidDataException("仅支持 .cgmodel、FBX、OBJ、GLB 和 glTF 模型。");
        if(!Directory.Exists(Path.GetDirectoryName(file))) throw new DirectoryNotFoundException("目标文件夹不存在。");
        if(mustExist && !File.Exists(file)) throw new FileNotFoundException("项目中未找到该模型。");
        if(!mustExist && (Path.Exists(file) || Path.Exists(file+".meta")))
            throw new IOException("同名模型或元数据已经存在，请使用新文件名。");
        return file;
    }

    sealed partial class Viewport
    {
        object LaunchMcpModel(string tool,McpInput a)
        {
            var root=doc.ProjectRoot;
            if(string.IsNullOrEmpty(root)) throw new InvalidOperationException("请先打开项目。");
            string mode="edit",file="";
            if(tool=="model_open")
            {
                a.Only("path","staticOnly");
                file=ModelAssetPath(root,a.Text("path",1024),true);
                if(a.Flag("staticOnly",false))
                {
                    if(file.EndsWith(".cgmodel",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("模型工程请直接打开。");
                    mode="static";
                }
            }
            else
            {
                a.Only("path","empty","template");
                if(a.Flag("empty",false)) mode="empty";
                if(a.Has("template"))
                {
                    if(mode=="empty" || a.Has("path"))
                        throw new InvalidDataException("使用示例模板时请省略 empty 和 path，完成后另存 GLB。");
                    mode=a.Text("template") switch
                    {
                        "robot"=>"robot", "arm"=>"arm", "fox"=>"fox", _=>throw new InvalidDataException("模型模板可选 robot、fox 或 arm。")
                    };
                }
                if(a.Has("path"))
                {
                    file=ModelAssetPath(root,a.Text("path",1024),false);
                    if(mode=="empty" || !file.EndsWith(".fbx",StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("创建项目文件需使用 .fbx 和默认立方体。空网格请省略 path。");
                    doc.CreateMcpFbx(file);
                    Reply(new {kind="modelSaved",projectRoot=root});
                }
            }
            var start=new ProcessStartInfo(Environment.ProcessPath ?? throw new IOException("未找到模型工作台。"))
            {
                CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardInput=true,
                StandardOutputEncoding=Encoding.UTF8,WorkingDirectory=AppContext.BaseDirectory
            };
            if(Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(Program).Assembly.Location);
            start.ArgumentList.Add("--mcp-workbench");
            start.ArgumentList.Add(root);
            start.ArgumentList.Add(file);
            start.ArgumentList.Add(mode);
            var child=Process.Start(start) ?? throw new IOException("无法启动模型工作台。");
            // Never let a workbench inherit the scene's live command pipe.
            child.StandardInput.Close();
            return AwaitModel(child,root);
        }

        // Keep the viewport responsive while importing large models.
        static async Task<object> AwaitModel(Process child,string root)
        {
            bool ready=false;
            try
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(205));
                while(await child.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
                {
                    if(!line.StartsWith("modelReady:",StringComparison.Ordinal)) continue;
                    using var data=JsonDocument.Parse(line["modelReady:".Length..]);
                    var reply=data.RootElement;
                    if(reply.TryGetProperty("error",out var error)) throw new IOException(error.GetString());
                    if(reply.GetProperty("modelId").GetInt32()!=child.Id) throw new IOException("模型会话不匹配。");
                    ready=true;
                    _=WatchModel(child,root);
                    return reply.Clone();
                }
                throw new IOException("模型工作台在打开文件前退出。");
            }
            finally { if(!ready) child.Dispose(); }
        }

        static async Task WatchModel(Process child,string root)
        {
            try
            {
                while(await child.StandardOutput.ReadLineAsync() is { } line)
                    if(line=="saved") Reply(new {kind="modelSaved",projectRoot=root});
            }
            catch(IOException) { }
            finally { child.Dispose(); }
        }
    }
}
