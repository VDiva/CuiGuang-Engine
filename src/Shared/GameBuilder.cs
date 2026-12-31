using System.Diagnostics;
using System.IO;
using CuiGuang.Core;

namespace CuiGuang.Editor;

// Shared by Studio and the full editor. Only publish the output after every dependency is staged.
internal static class GameBuilder
{
    internal static bool HasSdk(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) ||
            !File.Exists(Path.Combine(folder,"dotnet.exe"))) return false;
        string sdk = Path.Combine(folder,"sdk");
        return Directory.Exists(sdk) && Directory.EnumerateDirectories(sdk,"10.0.*")
            .Any(path => Version.TryParse(Path.GetFileName(path), out _) && File.Exists(Path.Combine(path,"dotnet.dll")));
    }

    internal static string DotnetHost()
    {
        foreach (var folder in new[] { Environment.GetEnvironmentVariable("DOTNET_ROOT"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".dotnet"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"dotnet") })
            if (HasSdk(folder)) return Path.Combine(folder!,"dotnet.exe");
        return "dotnet.exe";
    }
    internal static string Distribution => File.Exists(Path.Combine(AppContext.BaseDirectory,"Player","CuiGuang.Player.exe"))
        ? AppContext.BaseDirectory : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","classic"));
    internal static string? SourceRoot()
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
        var info = new ProcessStartInfo(DotnetHost()) {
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

    // Only a local SDK redistributable or the player template may supply the optional native library.
    // Check from the root down before probing a child, including on junctions and file symlinks.
    static string? SteamLibrary(string directory)
    {
        var file = new FileInfo(Path.Combine(directory, "steam_api64.dll"));
        if (file.FullName.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        var folders = new Stack<DirectoryInfo>();
        for (var folder = file.Directory; folder != null; folder = folder.Parent) folders.Push(folder);
        foreach (var folder in folders)
            if (!folder.Exists || (folder.Attributes & FileAttributes.ReparsePoint) != 0) return null;
        return file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0 ? file.FullName : null;
    }

    internal static string PrepareOutput(string folder, Scene data, string? root)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (root != null)
        {
            var assets = Path.GetFullPath(Path.Combine(root,"Assets")) + Path.DirectorySeparatorChar;
            if ((folder+Path.DirectorySeparatorChar).StartsWith(assets,StringComparison.OrdinalIgnoreCase))
                throw new IOException("请在项目 Assets 目录外选择游戏输出位置。");
        }
        foreach (var ch in Path.GetInvalidFileNameChars()) data.Name = data.Name.Replace(ch,'_');
        return folder;
    }

    internal static string WriteGame(string folder, Scene data, string player, byte[]? scripts, string? root)
    {
        folder = PrepareOutput(folder,data,root);
        var name = "Game-" + data.Name.Trim().TrimEnd('.');
        var target = Path.Combine(folder,name);
        for (int n=2; Directory.Exists(target) || File.Exists(target); n++) target=Path.Combine(folder,name+"-"+n);
        var staging = Directory.CreateDirectory(Path.Combine(folder,".cg-build-"+Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            CuiGuang.Runtime.RuntimeAssets.ExportGameData(data,root,staging,scripts);
            foreach (var notice in new[]{"LICENSE","THIRD-PARTY-NOTICES.md","RUST-NATIVE-MIT.txt","DOTNET-LICENSE.txt","DOTNET-THIRD-PARTY-NOTICES.txt"})
            {
                string origin=Path.Combine(Distribution,notice);
                if (!File.Exists(origin) && SourceRoot() is { } source) origin=Path.Combine(source,notice);
                if (File.Exists(origin)) File.Copy(origin,Path.Combine(staging,notice));
            }
            foreach (var nameInBundle in new[] { "Apache-2.0.txt","README.md","NAudio.txt" })
            {
                string origin = Path.Combine(Distribution,"AssetEditors","Licenses",nameInBundle);
                if (!File.Exists(origin) && SourceRoot() is { } source)
                    origin = Path.Combine(source,"extensions","CuiGuang.PlayKit",nameInBundle=="NAudio.txt" ? "Licenses" : "Physics",nameInBundle);
                if (!File.Exists(origin)) continue;
                var licenses = Directory.CreateDirectory(Path.Combine(staging,"Licenses"));
                File.Copy(origin,Path.Combine(licenses.FullName,nameInBundle));
            }
            var executable = Path.Combine(staging,"Game.exe");
            File.Copy(player,executable);
            WindowsGameResources.Apply(executable, ProjectSettings.Load(staging), root, data.Name);
            string playerFolder = Path.GetDirectoryName(player)!;
            CuiGuang.Runtime.PlayerLibraries.CopyTo(playerFolder, staging);
            string? steam = string.IsNullOrWhiteSpace(root) ? null :
                SteamLibrary(Path.Combine(root, "Steamworks", "redistributable_bin", "win64"));
            steam ??= SteamLibrary(playerFolder);
            if (steam != null) File.Copy(steam, Path.Combine(staging, "steam_api64.dll"));
            Directory.Move(staging,target);
            return target;
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging,true); }
    }
}
