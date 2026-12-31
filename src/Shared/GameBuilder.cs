using System.Diagnostics;
using System.IO;
using CuiGuang.Core;

namespace CuiGuang.Editor;

// Shared by Studio and the full editor. Only publish the output after every dependency is staged.
internal static class GameBuilder
{
    static string Distribution => File.Exists(Path.Combine(AppContext.BaseDirectory,"Player","CuiGuang.Player.exe"))
        ? AppContext.BaseDirectory : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","classic"));
    static string? SourceRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName,"CuiGuangEngine.sln")) && File.Exists(Path.Combine(folder.FullName,"src","CuiGuang.Player","CuiGuang.Player.csproj")))
                return folder.FullName;
        return null;
    }
    internal static async Task<string> FindPlayer()
    {
        var release = Path.Combine(Distribution,"Player","CuiGuang.Player.exe");
        if (File.Exists(release)) return release;
        // Source tree launches can build the player without a pre-existing editor publish.
        var source = SourceRoot() ?? throw new FileNotFoundException("请保留编辑器附带的 Player 目录。");
        string output = Path.Combine(source,"build","Player-template");
        var cli = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".dotnet","dotnet.exe");
        var info = new ProcessStartInfo(File.Exists(cli) ? cli : "dotnet.exe") {
            WorkingDirectory=source,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            ArgumentList = { "publish","src/CuiGuang.Player","-c","Release","-r","win-x64","--self-contained","true",
                "-p:PublishSingleFile=true","-p:IncludeNativeLibrariesForSelfExtract=true","-p:EnableCompressionInSingleFile=true",
                "-p:DebugType=None","-o",output } };
        using var process = Process.Start(info)!;
        var log = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException("Player 构建失败\n"+await errors+await log);
        return Path.Combine(output,"CuiGuang.Player.exe");
    }

    internal static string WriteGame(string folder, Scene data, string player, byte[]? scripts, string? root)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (root != null)
        {
            var assets = Path.GetFullPath(Path.Combine(root,"Assets")) + Path.DirectorySeparatorChar;
            if ((folder+Path.DirectorySeparatorChar).StartsWith(assets,StringComparison.OrdinalIgnoreCase))
                throw new IOException("请在项目 Assets 目录外选择游戏输出位置。");
        }
        // Game.cgs already contains the selected snapshot, which may override the project's default.
        var settings = ProjectSettings.Load(root) with { StartScene = "" };
        foreach (var ch in Path.GetInvalidFileNameChars()) data.Name = data.Name.Replace(ch,'_');
        var name = "Game-" + data.Name.Trim().TrimEnd('.');
        var target = Path.Combine(folder,name);
        for (int n=2; Directory.Exists(target) || File.Exists(target); n++) target=Path.Combine(folder,name+"-"+n);
        var staging = Directory.CreateDirectory(Path.Combine(folder,".cg-build-"+Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            if (settings != new ProjectSettings()) settings.Save(staging);
            SceneFile.Save(data,Path.Combine(staging,"Game.cgs"));
            _ = SceneFile.Load(Path.Combine(staging,"Game.cgs"));
            if (scripts != null) File.WriteAllBytes(Path.Combine(staging,"Scripts.dll"),scripts);
            CuiGuang.Runtime.RuntimeAssets.Export(data,root,staging);
            if (root != null && data.SourcePath != null)
            {
                string source = Path.GetRelativePath(root,data.SourcePath).Replace('\\','/');
                if (source.StartsWith("Assets/",StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(staging,source)))
                    File.WriteAllText(Path.Combine(staging,"Game.scene"),source);
            }
            foreach (var notice in new[]{"LICENSE","THIRD-PARTY-NOTICES.md","RUST-NATIVE-MIT.txt","DOTNET-LICENSE.txt","DOTNET-THIRD-PARTY-NOTICES.txt","WINDOWSDESKTOP-LICENSE.txt"})
            {
                string origin=Path.Combine(Distribution,notice);
                if (!File.Exists(origin) && SourceRoot() is { } source) origin=Path.Combine(source,notice);
                if (File.Exists(origin)) File.Copy(origin,Path.Combine(staging,notice));
            }
            File.Copy(player,Path.Combine(staging,"Game.exe"));
            string native = Path.Combine(Path.GetDirectoryName(player)!, NativeEngine.Library + ".dll");
            if (File.Exists(native)) File.Copy(native, Path.Combine(staging,Path.GetFileName(native)));
            Directory.Move(staging,target);
            return target;
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging,true); }
    }
}
