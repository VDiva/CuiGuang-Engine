using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Rendering;

namespace CuiGuang.StudioBridge;

// One renderer, one thread. Only commands and compact scene metadata cross the pipe.
// The D3D swap chain targets the native viewport directly, never streaming pixels to Rust.
static partial class Program
{
    static void Reply(object data) => Console.WriteLine(JsonSerializer.Serialize(data));

    static int Main(string[] args)
    {
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        if (args is ["--create-project", ..])
        {
            try
            {
                if (args.Length != 3) throw new ArgumentException("请指定项目目录和 2d 或 3d 模板。");
                var document = new StudioDocument();
                document.CreateProject(args[1],args[2]);
                Reply(new { ok=true, path=document.ProjectFile });
                return 0;
            }
            catch (Exception error)
            {
                Reply(new { ok=false, message=error.GetBaseException().Message });
                return 1;
            }
        }
        if (args is ["--gpui-shaders", var source, var output])
        {
            GpuiShaders.Build(source, output);
            return 0;
        }
        if (args is ["--check-document", var folder]) return CheckDocument(folder);
        if (args is ["--check-assets", var scratch]) return CheckResources(scratch,true);
        bool checkFlight = args is ["--viewport", _, "--check-flight"];
        if ((!checkFlight && args is not ["--viewport", _]) || !nint.TryParse(args[1], CultureInfo.InvariantCulture, out nint hwnd))
            return 2;

        try
        {
            using var studio = new Viewport(hwnd,checkFlight);
            using var commands = new BlockingCollection<(string Text,double Received)>(128);
            _ = Task.Run(() =>
            {
                try { while (Console.ReadLine() is { } line) commands.Add((line,studio.Clock)); }
                finally { commands.CompleteAdding(); }
            });
            while (!commands.IsCompleted)
            {
                // Coalesce a burst of edits or pointer movement into a single render.
                if (commands.TryTake(out var line, studio.CommandTimeout))
                {
                    int batch = 0;
                    do
                    {
                        try
                        {
                            using var message = JsonDocument.Parse(line.Text);
                            studio.Handle(message.RootElement,line.Received);
                        }
                        catch (Exception e) { Reply(new { kind = "error", message = e.GetBaseException().Message }); }
                    } while (++batch < 64 && commands.TryTake(out line));
                }
                studio.Draw();
            }
            return 0;
        }
        catch (Exception e)
        {
            Reply(new { kind = "error", message = e.GetBaseException().Message });
            return 1;
        }
    }

}

