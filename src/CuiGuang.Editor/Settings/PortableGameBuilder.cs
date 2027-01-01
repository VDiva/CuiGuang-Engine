using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CuiGuang.Core;
using CuiGuang.Runtime;

namespace CuiGuang.Editor;

internal static class PortableGameBuilder
{
    static readonly SemaphoreSlim publishing = new(1);
    static async Task<(string Web, string Hosts)> Template(string scratch)
    {
        string package=Path.Combine(GameBuilder.Distribution,"WebPlayer");
        if (File.Exists(Path.Combine(package,"wwwroot","_framework","dotnet.js")))
            return (Path.Combine(package,"wwwroot"),Path.Combine(package,"Hosts"));

        string source=GameBuilder.SourceRoot() ?? throw new FileNotFoundException("请保留编辑器随附的 WebPlayer 目录。");
        string project=Path.Combine(source,"src","CuiGuang.WebPlayer");
        var info=new ProcessStartInfo(GameBuilder.DotnetHost()) {
            WorkingDirectory=source,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            ArgumentList={"publish",project,"-c","Release","-p:BuildRust=false","-p:NuGetAudit=false","-p:DebugType=None",
                "--artifacts-path",Path.Combine(Path.GetDirectoryName(scratch)!,"artifacts"),"-o",scratch} };
        await publishing.WaitAsync();
        try
        {
            using var process=Process.Start(info)!;
            var log=process.StandardOutput.ReadToEndAsync();
            var errors=process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new InvalidOperationException("WebAssembly 播放器构建失败\n"+await errors+await log);
        }
        finally { publishing.Release(); }
        return (Path.Combine(scratch,"wwwroot"),Path.Combine(project,"Hosts"));
    }

    // In-place upgrades can leave several fingerprinted revisions of one
    // assembly beside dotnet.js. Only the SDK's current publish set belongs
    // in a new export. Keep custom and legacy templates without a manifest.
    static HashSet<string>? FrameworkFiles(string template)
    {
        var path=Path.Combine(template,"..","CuiGuang.WebPlayer.staticwebassets.endpoints.json");
        if (!File.Exists(path)) return null;
        using var stream=File.OpenRead(path);
        using var manifest=JsonDocument.Parse(stream);
        var root=manifest.RootElement;
        if (!root.TryGetProperty("ManifestType",out var kind) || kind.GetString()!="Publish" ||
            !root.TryGetProperty("Endpoints",out var endpoints) || endpoints.ValueKind!=JsonValueKind.Array) return null;
        var current=new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in endpoints.EnumerateArray())
            if (entry.TryGetProperty("AssetFile",out var file) && file.GetString() is {} asset &&
                asset.StartsWith("_framework/",StringComparison.Ordinal))
                current.Add(asset);
        return current.Contains("_framework/dotnet.js") ? current : null;
    }

    static void CopyTree(string origin, string destination, HashSet<string>? framework=null)
    {
        Directory.CreateDirectory(destination);
        var options=new EnumerationOptions { RecurseSubdirectories=true,IgnoreInaccessible=false,
            AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System };
        foreach (var file in Directory.EnumerateFiles(origin,"*",options))
        {
            string relative=Path.GetRelativePath(origin,file);
            if (framework!=null && relative.StartsWith("_framework"+Path.DirectorySeparatorChar,StringComparison.Ordinal) &&
                !framework.Contains(relative.Replace(Path.DirectorySeparatorChar,'/'))) continue;
            // Never copy an old game package or precompressed HTML from a reused template.
            if (relative is "index.html.br" or "index.html.gz" or "game.zip" or "game.cgdata") continue;
            if (relative.Split(Path.DirectorySeparatorChar).Any(x=>x is "build" or "DerivedData" or ".gradle" or "xcuserdata" or "local.properties" or "__pycache__")) continue;
            string output=Path.Combine(destination,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.Copy(file,output);
        }
    }

    static void ConfigureHost(string platform,string output,string web,string? root,ProjectSettings settings,string sceneName)
    {
        string title=string.IsNullOrWhiteSpace(settings.ProductName) ? sceneName : settings.ProductName;
        string id=settings.ApplicationIdentifier.Length==0 ? "com.cuiguang.game" : settings.ApplicationIdentifier;
        string index=Path.Combine(web,"index.html");
        string html=File.ReadAllText(index).Replace("<title>淬光引擎</title>","<title>"+WebUtility.HtmlEncode(title)+"</title>");
        if (ProjectIcon.Png(root,settings.DefaultIcon,256) is { } icon)
        {
            File.WriteAllBytes(Path.Combine(web,"icon.png"),icon);
            html=html.Replace("href=\"data:,\"","type=\"image/png\" href=\"icon.png\"");
        }
        File.WriteAllText(index,html);

        if (platform is "Linux" or "Android")
        {
            // Keep arbitrary project strings out of Python and executable Gradle source.
            var metadata=new { title, applicationId=id, versionName=settings.Version, versionCode=settings.BuildNumber };
            File.WriteAllText(Path.Combine(output,"game.json"),JsonSerializer.Serialize(metadata,new JsonSerializerOptions { WriteIndented=true }));
        }
        if (platform=="Android")
        {
            string main=Path.Combine(output,"app","src","main");
            string manifest=Path.Combine(main,"AndroidManifest.xml");
            var xml=XDocument.Load(manifest);
            var app=xml.Root!.Element("application")!;
            XNamespace android="http://schemas.android.com/apk/res/android";
            app.SetAttributeValue(android+"label","@string/game_title");
            // Quoting the resource preserves whitespace and literal @, ?, quotes and apostrophes in AAPT.
            string literal="\""+title.Replace("\\","\\\\").Replace("\"","\\\"")+"\"";
            string values=Directory.CreateDirectory(Path.Combine(main,"res","values")).FullName;
            new XElement("resources",new XElement("string",new XAttribute("name","game_title"),
                new XAttribute("formatted",false),literal)).Save(Path.Combine(values,"game.xml"));
            if (settings.DefaultIcon.Length!=0)
            {
                app.SetAttributeValue(android+"icon","@mipmap/game_icon");
                foreach (var (density,size) in new[] { ("mdpi",48),("hdpi",72),("xhdpi",96),("xxhdpi",144),("xxxhdpi",192) })
                {
                    string folder=Directory.CreateDirectory(Path.Combine(main,"res","mipmap-"+density)).FullName;
                    File.WriteAllBytes(Path.Combine(folder,"game_icon.png"),ProjectIcon.Png(root,settings.DefaultIcon,size)!);
                }
            }
            xml.Save(manifest);
        }
        if (platform=="iOS")
        {
            string game=Path.Combine(output,"Game");
            string plist=Path.Combine(game,"Info.plist");
            var xml=XDocument.Load(plist);
            xml.Descendants("key").Single(k=>k.Value=="CFBundleDisplayName").ElementsAfterSelf().First().Value=title;
            xml.Save(plist);

            // Apple only accepts numeric marketing versions. Keep the full version in the game data.
            var digits=Regex.Match(settings.Version,@"^[vV]?([0-9]+)(?:\.([0-9]+))?(?:\.([0-9]+))?");
            string Part(int i)=>digits.Groups[i].Success ? digits.Groups[i].Value : "0";
            string version=digits.Success ? $"{Part(1)}.{Part(2)}.{Part(3)}" : "1.0.0";
            string project=Path.Combine(output,"CuiGuangGame.xcodeproj","project.pbxproj");
            string pbx=File.ReadAllText(project)
                .Replace("PRODUCT_BUNDLE_IDENTIFIER = com.cuiguang.game;",$"PRODUCT_BUNDLE_IDENTIFIER = {id};")
                .Replace("CURRENT_PROJECT_VERSION = 1;",$"CURRENT_PROJECT_VERSION = {settings.BuildNumber};")
                .Replace("MARKETING_VERSION = 1.0;",$"MARKETING_VERSION = {version};");
            if (ProjectIcon.Png(root,settings.DefaultIcon,1024,opaque:true) is { } appIcon)
            {
                string catalog=Directory.CreateDirectory(Path.Combine(game,"Assets.xcassets","AppIcon.appiconset")).FullName;
                File.WriteAllBytes(Path.Combine(catalog,"AppIcon.png"),appIcon);
                File.WriteAllText(Path.Combine(catalog,"Contents.json"),"""
                    {
                        "images": [{ "idiom": "universal", "platform": "ios", "size": "1024x1024", "filename": "AppIcon.png" }],
                        "info": { "author": "xcode", "version": 1 }
                    }
                    """);
                pbx=pbx.Replace("CODE_SIGN_STYLE = Automatic;","ASSETCATALOG_COMPILER_APPICON_NAME = AppIcon;\n                CODE_SIGN_STYLE = Automatic;");
            }
            File.WriteAllText(project,pbx);
        }
    }

    public static async Task<string> Write(string folder,Scene scene,string? root,byte[]? scripts,string platform)
    {
        if (platform is not ("Web" or "Linux" or "Android" or "iOS")) throw new InvalidDataException("未知目标平台 "+platform);
        folder=GameBuilder.PrepareOutput(folder,scene,root);
        string name="Game-"+scene.Name.Trim().TrimEnd('.')+"-"+platform;
        var staging=Directory.CreateDirectory(Path.Combine(folder,".cg-build-"+Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string data=Directory.CreateDirectory(Path.Combine(staging,"Data")).FullName;
            RuntimeAssets.ExportGameData(scene,root,data,scripts);
            var (template,hosts)=await Template(Path.Combine(staging,"Player"));
            string output=Directory.CreateDirectory(Path.Combine(staging,"Output")).FullName;
            if (platform!="Web") CopyTree(Path.Combine(hosts,platform),output);
            string web=platform=="Web"? output : Path.Combine(output,"wwwroot");
            CopyTree(template,web,FrameworkFiles(template));
            foreach (string file in new[]{"index.html","player.js","game-data.js","_framework/dotnet.js"})
                if (!File.Exists(Path.Combine(web,file))) throw new FileNotFoundException("Web 播放器缺少 "+file);
            if (!Directory.EnumerateFiles(Path.Combine(web,"_framework"),"dotnet.native*.wasm").Any())
                throw new FileNotFoundException("Web 播放器缺少 .NET WebAssembly 运行时。");
            ConfigureHost(platform,output,web,root,ProjectSettings.Load(data),scene.Name);
            PortablePackage.Write(data,Path.Combine(web,"game.cgdata"));
            foreach (var notice in new[]{"LICENSE","THIRD-PARTY-NOTICES.md","DOTNET-LICENSE.txt","DOTNET-THIRD-PARTY-NOTICES.txt"})
            {
                string origin=Path.Combine(GameBuilder.Distribution,notice);
                if (!File.Exists(origin) && GameBuilder.SourceRoot() is {} source) origin=Path.Combine(source,notice);
                if (File.Exists(origin)) File.Copy(origin,Path.Combine(output,notice));
            }
            string target=Path.Combine(folder,name);
            for (int i=2;Directory.Exists(target)||File.Exists(target);i++) target=Path.Combine(folder,name+"-"+i);
            Directory.Move(output,target);
            return target;
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging,true); }
    }
}
