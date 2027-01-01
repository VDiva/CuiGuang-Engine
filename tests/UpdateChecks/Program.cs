using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.Runtime;
using CuiGuang.Updates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

static void Check(bool ok,string message)
{
    if (!ok) throw new Exception(message);
    Console.WriteLine("PASS " + message);
}

static (string Path,string Hash)[] Snapshot(string root) =>
    Directory.EnumerateFileSystemEntries(root,"*",SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(path =>
    {
        if (Directory.Exists(path)) return (path,"");
        using var file=File.OpenRead(path);
        return (path,Convert.ToHexString(SHA256.HashData(file)));
    }).ToArray();

var temporary=Directory.CreateTempSubdirectory("CG-Updates-");
var db=ProjectDatabase.Create(Path.Combine(temporary.FullName,"Project"));
string? cache=null;
// Always sign fixtures with throwaway keys, even on a configured build agent.
Environment.SetEnvironmentVariable(UpdateSettings.SigningKeyEnvVar, null);
Environment.SetEnvironmentVariable(UpdateSettings.SigningKeyFileEnvVar, null);
var builder=WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:0");
await using var web=builder.Build();
var requests=new ConcurrentQueue<(string File,string Range)>();
var feed=new ConcurrentDictionary<string,byte[]>();
int redirects=0;
web.MapGet("/cdn/{**file}", (string file) =>
{
    Interlocked.Increment(ref redirects);
    return Results.Redirect("/game/" + file, preserveMethod: true);
});
web.MapGet("/game/{**file}",(HttpContext context,string file)=>
{
    requests.Enqueue((file,context.Request.Headers.Range.ToString()));
    return feed.TryGetValue(file,out var value)
        ? Results.Bytes(value,"application/octet-stream",enableRangeProcessing:true) : Results.NotFound();
});

try
{
    await web.StartAsync();
    var url=web.Urls.Single()+"/cdn";
    string NewSigningKey(string name)
    {
        string file=Path.Combine(temporary.FullName,name+".pem");
        File.WriteAllText(file,UpdateSettings.GeneratePrivateKeyPem());
        return file;
    }
    var firstKey=new UpdateSettings { SigningKeyPath=NewSigningKey("first") };
    var nextKey=new UpdateSettings { SigningKeyPath=NewSigningKey("next") };
    try
    {
        (firstKey with { TrustedPublicKeys=[nextKey.ExportPrivateKeyPem()] }).Save(db.Root);
        throw new Exception("Private key accepted in a public key field");
    }
    catch (InvalidDataException) { Console.WriteLine("PASS private PEM excluded from player trust list"); }
    (firstKey with { TrustedPublicKeys=[nextKey.ExportPublicKeyPem()] }).Save(db.Root);
    var fake=Path.Combine(temporary.FullName,"template.exe");
    File.WriteAllText(fake,"test");
    var player=args is ["--player",var exe] ? Path.GetFullPath(exe) : null;
    var output=temporary.CreateSubdirectory("Build").FullName;
    var scene=World.Create(false);
    var code=Path.Combine(db.AssetRoot,"Business.cs");
    var source=Path.Combine(temporary.FullName,"VersionLabel.cs");
    File.WriteAllText(source,"public static class VersionLabel { public static string Format(int n) => \"code\" + n; }");
    var plugin=GameCompiler.Compile([source]).Assembly ?? throw new Exception("plugin fixture failed to compile");
    var pluginDir=Directory.CreateDirectory(Path.Combine(db.AssetRoot,"Plugins"));
    File.WriteAllBytes(Path.Combine(pluginDir.FullName,"VersionLabel.dll"),plugin);
    var config=Path.Combine(db.AssetRoot,"Balance.json");
    var obsolete=Path.Combine(db.AssetRoot,"Old.txt");
    const string originalConfig = """{"balance_version":"v1"}""";
    File.WriteAllText(config,originalConfig);
    File.WriteAllText(obsolete,"remove this");
    File.WriteAllText(Path.Combine(db.AssetRoot,"NotShipped.dll"),"ignored");
    Directory.CreateDirectory(Path.Combine(db.AssetRoot,"Editor"));
    File.WriteAllText(Path.Combine(db.AssetRoot,"Editor","Private.txt"),"not shipped");
    void SetCode(int n) => File.WriteAllText(code,$$"""
        public sealed class Business : IGamePlugin
        {
            public sealed class Balance
            {
                [System.Text.Json.Serialization.JsonPropertyName("balance_version")]
                public string Version { get; set; }
            }
            private static string FormatVersion(int n)
            {
                var json=CuiGuang.Runtime.Resources.Load<string>("Balance");
                return VersionLabel.Format(n)+" "+System.Text.Json.JsonSerializer.Deserialize<Balance>(json).Version;
            }
            public void OnLoad(Scene scene)
            {
                string result=FormatVersion({{n}});
                Debug.Log(result);
                if (System.IO.File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory,"Game.exe")))
                    System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory,"update-probe.txt"),result);
            }
            public void OnFrame(float dt) {}
            public void OnUnload() {}
        }
        """);
    SetCode(1);
    string Export(bool actual=false,byte[]? overrideScripts=null)
    {
        db.Refresh();
        var result=GameCompiler.Compile([code],forExport:true);
        if (result.Assembly==null) throw new Exception(string.Join("\n",result.Issues.Select(x=>x.Message)));
        return GameBuilder.WriteGame(output,scene.Clone(),actual && player!=null ? player : fake,overrideScripts ?? result.Assembly,db.Root);
    }
    PublishedUpdate Publish(string game,string version,PublishedUpdate? baseline=null)
    {
        (UpdateSettings.Load(db.Root) with {Enabled=true,Url=url,Version=version}).Save(db.Root);
        return UpdatePublisher.Publish(db.Root,game,baseline?.Directory);
    }
    async Task<PublishedUpdate> Delta(PublishedUpdate baseline,string version,params byte[][] changed)
    {
        db.Refresh();
        (UpdateSettings.Load(db.Root) with {Version=version}).Save(db.Root);
        var folder=temporary.CreateSubdirectory("Delta-"+version).FullName;
        var update=await GameExport.ExportDeltaAsync(folder,scene.Clone(),db.Root,[code],
            issues=>throw new Exception(string.Join("\n",issues.Select(x=>x.Message))),baseline.Directory);
        var target=Path.Combine(folder,"Update-"+update.Revision);
        var files=Path.Combine(target,"files");
        var expected=new HashSet<string>{target,Path.Combine(target,"latest.json"),files};
        var blobs=Directory.GetFiles(files);
        Check(blobs.Length==changed.Length,version+" exports only changed records");
        foreach (var blob in blobs)
        {
            var bytes=File.ReadAllBytes(blob);
            expected.Add(blob);
            Check(Path.GetFileName(blob)==Convert.ToHexStringLower(SHA256.HashData(bytes))+".bin" &&
                !changed.Any(data=>data.Length>16 && bytes.AsSpan().IndexOf(data)>=0),
                version+" exports hashed ciphertext "+Path.GetFileName(blob));
        }
        Check(update.Revision>baseline.Revision && update.Directory==target &&
            expected.SetEquals(Directory.EnumerateFileSystemEntries(folder,"*",SearchOption.AllDirectories)),
            version+" standalone export contains only the signed manifest and changed blobs");
        return update;
    }
    async Task RejectDelta<T>(string baseline,string reason,bool expectDiagnostics=false) where T:Exception
    {
        var folder=temporary.CreateSubdirectory("Rejected").FullName;
        GameCompiler.Issue[] diagnostics=[];
        try
        {
            await GameExport.ExportDeltaAsync(folder,scene.Clone(),db.Root,[code],issues=>diagnostics=issues,baseline);
        }
        catch (T)
        {
            Check(!Directory.EnumerateFileSystemEntries(folder).Any() &&
                (expectDiagnostics ? diagnostics.Any(x=>x.File==code) : diagnostics.Length==0),
                reason+" rejects standalone export without leaving output");
            return;
        }
        throw new Exception("unexpected successful delta export: "+reason);
    }
    void Upload(PublishedUpdate update)
    {
        foreach (var file in Directory.GetFiles(Path.Combine(update.Directory,"files")))
            feed["files/"+Path.GetFileName(file)] = File.ReadAllBytes(file);
        feed["latest.json"]=File.ReadAllBytes(Path.Combine(update.Directory,"latest.json"));
        requests.Clear();
    }
    static void VerifyGame(UpdateSession session,string expected)
    {
        var lines=new List<string>();
        var previous=CuiGuang.Debug.Sink;
        try
        {
            CuiGuang.Debug.Sink=lines.Add;
            using var lib=new ScriptLibrary(session.ReadScripts()!);
            using var game=new PlaySession(SceneFile.Load(Path.Combine(session.DataRoot,"Game.cgs")));
            game.Start(lib,session.DataRoot);
            Check(lines.Contains(expected),"loaded "+expected+" from verified directory");
        }
        finally { CuiGuang.Debug.Sink=previous; }
    }
    var first=Export(true);
    async Task RunPlayer(string version,string expected)
    {
        File.Delete(Path.Combine(first,"player-check.txt"));
        File.Delete(Path.Combine(first,"update-probe.txt"));
        using var process=Process.Start(new ProcessStartInfo(Path.Combine(first,"Game.exe"))
        {
            WorkingDirectory=first, UseShellExecute=false, CreateNoWindow=true, ArgumentList={"--check","--warp"}
        })!;
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45));
        if (process.ExitCode!=0) throw new Exception(File.ReadAllText(Path.Combine(first,"player-error.log")));
        Check(File.ReadAllText(Path.Combine(first,"player-check.txt")).Contains("update="+version) &&
            File.ReadAllText(Path.Combine(first,"update-probe.txt"))==expected,"standalone Game.exe "+version+" "+expected);
    }
    using (var plain=await UpdateSession.PrepareAsync(first))
        Check(!UpdateSession.IsConfigured(first) && plain.DataRoot==first && requests.IsEmpty,"opt-out performs no update requests");
    foreach (var invalid in new[] {"http://example.org/build","file:///temp","https://a:b@example.org/","https://example.org/?token=test"})
    {
        try { UpdateSettings.BaseUri(invalid); throw new Exception("bad URL accepted"); }
        catch (InvalidDataException) {}
    }
    var a=Publish(first,"1.0");
    Upload(a);
    var original=feed["latest.json"];
    var manifest=Encoding.UTF8.GetString(original);
    Check(!manifest.Contains("Scripts.dll") && !manifest.Contains("Assets/") && !manifest.Contains("Balance.json") &&
        !manifest.Contains("NotShipped") && !manifest.Contains("VersionLabel.dll") && !manifest.Contains("Editor/") &&
        !manifest.Contains("Business.cs") && !File.Exists(Path.Combine(first,"ProjectSettings","Updates.json")),
        "signed feed excludes the editor, source files and arbitrary DLLs");
    using(var start=await UpdateSession.PrepareAsync(first))
    {
        Check(!start.IsPending && start.Notice==null && start.Version=="1.0" && requests.Count==1 && redirects==1,
            "loopback redirect accepted, no download when current");
        VerifyGame(start,"code1 v1");
    }
    if (player!=null) await RunPlayer("1.0","code1 v1");

    // Take the snapshot after the optional player has written its check logs.
    var originalBuild=Snapshot(output);
    var tampered=temporary.CreateSubdirectory("Tampered").FullName;
    File.WriteAllText(Path.Combine(tampered,"latest.json"),manifest.Replace("\"Version\":\"1.0\"","\"Version\":\"9.0\""));
    await RejectDelta<InvalidDataException>(tampered,"tampered baseline signature");
    var enabled=UpdateSettings.Load(db.Root);
    (enabled with {Enabled=false}).Save(db.Root);
    await RejectDelta<InvalidOperationException>(a.Directory,"disabled updates");
    enabled.Save(db.Root);
    File.WriteAllText(code,"public class Broken {");
    await RejectDelta<InvalidDataException>(a.Directory,"compiler error",expectDiagnostics:true);
    SetCode(1);

    File.WriteAllText(config,"""{"balance_version":"v2"}""");
    File.Delete(obsolete);
    var big=new byte[2*1024*1024];
    new Random(52).NextBytes(big);
    var largeFile=Path.Combine(db.AssetRoot,"New.bytes");
    File.WriteAllBytes(largeFile,big);
    var b=await Delta(a,"1.1",File.ReadAllBytes(config),big);
    var localMaps=Path.Combine(db.Root,"Library","BuildReports","ScriptSymbols");
    var mapFile=Directory.GetFiles(localMaps,"*.json").Single();
    Check(File.ReadAllText(mapFile).Contains("Business.FormatVersion") &&
        !Directory.EnumerateFiles(first,Path.GetFileName(mapFile),SearchOption.AllDirectories).Any(),
        "private script symbol map stays in the project");
    var resourceUpdate=Snapshot(b.Directory);
    Upload(b);
    Check(b.Changed==2 && b.Bytes>big.Length+2 && b.Bytes<big.Length+4096 && b.Revision>a.Revision,
        "resource-only delta excludes unchanged DLL and removed files");
    var good=feed["latest.json"];
    feed["latest.json"]=Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(good).Replace("\"Version\":\"1.1\"","\"Version\":\"9.9\""));
    using (var rejected=await UpdateSession.PrepareAsync(first))
        Check(rejected.Version=="1.0" && rejected.Notice!=null && requests.Count==1,"reject tampered manifest before file download");
    feed["latest.json"]=good;
    using (var stop=new CancellationTokenSource())
    {
        using var interrupted=await UpdateSession.PrepareAsync(first,new Interrupt(stop),stop.Token);
        Check(interrupted.Version=="1.0" && stop.IsCancellationRequested && !interrupted.IsPending,"cancel keeps original playable");
    }
    requests.Clear();
    using (var changed=await UpdateSession.PrepareAsync(first))
    {
        Check(changed.Version=="1.1" && changed.IsPending && requests.Any(x=>x.Range.StartsWith("bytes=")),
            "resume partially downloaded file with Range: "+changed.Notice);
        cache=Path.GetDirectoryName(changed.DataRoot);
        Check(!Directory.Exists(Path.Combine(changed.DataRoot,"Assets")) &&
            !GameFiles.Exists(Path.Combine(changed.DataRoot,"Assets","Old.txt")) &&
            GameFiles.ReadAllBytes(Path.Combine(changed.DataRoot,"Assets","New.bytes")).SequenceEqual(big) &&
            RuntimeAssets.InspectAssets(changed.DataRoot).Single(f=>f.Path=="Assets/Balance.json").Id==db.At(config)!.Id,
            "deletion, bytes and GUIDs match the new version");
        using (var competing=await UpdateSession.PrepareAsync(first))
            Check(competing.Version=="1.0" && !competing.IsPending,"another launch cannot see unconfirmed content");
        VerifyGame(changed,"code1 v2");
        changed.Confirm();
    }

    SetCode(2);
    var scripts=GameCompiler.Compile([code],forExport:true).Assembly ?? throw new Exception("script fixture failed to compile");
    var c=await Delta(b,"2.0",scripts);
    Check(Directory.GetFiles(localMaps,"*.json").Length==2 &&
        File.Exists(Path.Combine(localMaps,Convert.ToHexStringLower(SHA256.HashData(scripts))+".json")),
        "changed script has its own map and preserves the previous one");
    Check(originalBuild.SequenceEqual(Snapshot(output)) && resourceUpdate.SequenceEqual(Snapshot(b.Directory)),
        "standalone exports leave the original game and both signed baselines unchanged");
    Upload(c);
    Check(c.Changed==1 && c.Bytes>scripts.Length,"code-only delta contains one encrypted blob");
    var dll=Directory.GetFiles(Path.Combine(c.Directory,"files")).Single();
    string blob="files/"+Path.GetFileName(dll);
    feed[blob][10]^=1;
    using (var broken=await UpdateSession.PrepareAsync(first))
        Check(broken.Version=="1.1" && broken.Notice!=null && !broken.IsPending,"corrupt code cannot replace active version");
    Upload(c);
    if (player!=null) await RunPlayer("2.0","code2 v2");
    using (var upgraded=await UpdateSession.PrepareAsync(first))
    {
        Check(upgraded.Version=="2.0" && upgraded.IsPending==(player==null),"activation and restart persistence");
        VerifyGame(upgraded,"code2 v2");
        upgraded.Confirm();
    }

    feed["latest.json"]=original;
    using (var older=await UpdateSession.PrepareAsync(first))
        Check(older.Version=="2.0" && !older.IsPending,"ignore stale signed release");
    // The original bootstrap already trusts this second public key. Keep the
    // original public key in the publisher's list to validate the previous feed.
    (UpdateSettings.Load(db.Root) with {
        SigningKeyPath=nextKey.SigningKeyPath,
        TrustedPublicKeys=[firstKey.ExportPublicKey()]
    }).Save(db.Root);
    File.WriteAllText(config,"""{"balance_version":"v3"}""");
    var d=Publish(Export(),"3.0",c);
    Upload(d);
    using (var pending=await UpdateSession.PrepareAsync(first))
        Check(pending.Version=="3.0" && pending.IsPending,"pre-trusted signing key rotation accepted");
    // Closing the window before its first frame disposes the session without Confirm().
    using (var recovered=await UpdateSession.PrepareAsync(first))
        Check(!recovered.IsPending && recovered.Version=="2.0" && recovered.Notice!=null,"close before confirmation rolls back");
    using (var retry=await UpdateSession.PrepareAsync(first))
    {
        Check(retry.IsPending && retry.Version=="3.0","same release retries after early close");
        VerifyGame(retry,"code2 v3");
        retry.Confirm();
    }
    using (var confirmed=await UpdateSession.PrepareAsync(first))
        Check(!confirmed.IsPending && confirmed.Version=="3.0","retry can confirm and persist the same revision");
    var invalidGame=Export(overrideScripts:"invalid managed code"u8.ToArray());
    var bad=Publish(invalidGame,"3.1",d);
    Upload(bad);
    if (player!=null) await RunPlayer("3.0","code2 v3");
    for (int attempt=player==null ? 0 : 1; attempt<3; attempt++)
    {
        using var pending=await UpdateSession.PrepareAsync(first);
        Check(pending.Version=="3.1" && pending.Rollback("bad image") && pending.Version=="3.0",
            "immediate rollback after failed startup " + (attempt+1));
    }
    using (var paused=await UpdateSession.PrepareAsync(first))
        Check(!paused.IsPending && paused.Version=="3.0" && paused.Notice!=null,
            "only repeated failures pause the bad revision");
    await web.StopAsync();
    string corrupt;
    using (var offline=await UpdateSession.PrepareAsync(first))
    {
        Check(offline.Version=="3.0" && offline.Notice!=null,"offline boot uses last known good version");
        VerifyGame(offline,"code2 v3");
        var scriptsPath=Path.Combine(offline.DataRoot,"Scripts.dll");
        File.WriteAllText(scriptsPath,"altered");
        VerifyGame(offline,"code2 v3");
        File.Delete(scriptsPath);
        corrupt=Path.Combine(offline.DataRoot,"Game_Data","resources.cgdata");
        if (OperatingSystem.IsWindows())
        {
            try { File.WriteAllText(corrupt,"altered"); throw new Exception("verified game data is writable"); }
            catch (IOException) {}
        }
    }
    File.WriteAllText(corrupt,"altered");
    using (var repaired=await UpdateSession.PrepareAsync(first))
        Check(repaired.Version=="2.0" && !repaired.IsPending,"damaged active cache falls back to verified previous version");
    using (GameFiles.Mount(first))
        Check(GameFiles.ReadAllText(Path.Combine(first,"Assets","Balance.json"))==originalConfig,"original distribution remains untouched");

    new ProjectSettings { DevelopmentBuild=true, AllowUnsafeCode=true, ScriptingDefineSymbols="PATCH_TEST" }.Save(db.Root);
    File.AppendAllText(code,"\n" + """
        #if !DEBUG || !DEVELOPMENT_BUILD || !PATCH_TEST
        #error Patch compilation lost project settings
        #endif
        public unsafe class DevelopmentProbe {}
        """);
    var debug=GameCompiler.Compile([code],forExport:true,projectRoot:db.Root);
    Check(debug.Symbols is { Length: > 0 },"development patch includes embedded symbols");
    var patch=await Delta(d,"3.0-dev",debug.Assembly!,File.ReadAllBytes(Path.Combine(db.Root,"ProjectSettings","Player.json")));
    Check(patch.Changed==2,"incremental development build updates only player settings and scripts");
    Check(Directory.GetFiles(localMaps,"*.json").Length==2,"development build skips obfuscation and symbol map");
}
finally
{
    var updates=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CuiGuang","Updates");
    if (cache!=null && Path.GetDirectoryName(cache)==updates && Path.GetFileName(cache).Length==64 &&
        Path.GetFileName(cache).All(char.IsAsciiHexDigit) && Directory.Exists(cache))
        Directory.Delete(cache,true);
    temporary.Delete(true);
}

sealed class Interrupt(CancellationTokenSource source) : IProgress<UpdateProgress>
{
    public void Report(UpdateProgress value)
    {
        if (value.Message.StartsWith("正在下载") && value.Completed>65536 && value.Completed<value.Total) source.Cancel();
    }
}
