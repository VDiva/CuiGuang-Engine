using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using CuiGuang.Core;
using CuiGuang.Editor;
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
string? key=null;
var builder=WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:0");
await using var web=builder.Build();
var requests=new ConcurrentQueue<(string File,string Range)>();
var feed=new ConcurrentDictionary<string,byte[]>();
web.MapGet("/game/{**file}",(HttpContext context,string file)=>
{
    requests.Enqueue((file,context.Request.Headers.Range.ToString()));
    return feed.TryGetValue(file,out var value)
        ? Results.Bytes(value,"application/octet-stream",enableRangeProcessing:true) : Results.NotFound();
});

try
{
    await web.StartAsync();
    var url=web.Urls.Single()+"/game";
    var fake=Path.Combine(temporary.FullName,"template.exe");
    File.WriteAllText(fake,"test");
    var player=args is ["--player",var exe] ? Path.GetFullPath(exe) : null;
    var output=temporary.CreateSubdirectory("Build").FullName;
    var scene=World.Create(false);
    var code=Path.Combine(db.AssetRoot,"Business.cs");
    var config=Path.Combine(db.AssetRoot,"Balance.json");
    var obsolete=Path.Combine(db.AssetRoot,"Old.txt");
    File.WriteAllText(config,"v1");
    File.WriteAllText(obsolete,"remove this");
    File.WriteAllText(Path.Combine(db.AssetRoot,"NotShipped.dll"),"ignored");
    Directory.CreateDirectory(Path.Combine(db.AssetRoot,"Editor"));
    File.WriteAllText(Path.Combine(db.AssetRoot,"Editor","Private.txt"),"not shipped");
    void SetCode(int n) => File.WriteAllText(code,$$"""
        public sealed class Business : IGamePlugin
        {
            public void OnLoad(Scene scene)
            {
                string result="code{{n}} "+FrameWork.ABMrg.Load<string>("Balance");
                Debug.Log(result);
                if (System.IO.File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory,"Game.exe")))
                    System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory,"update-probe.txt"),result);
            }
            public void OnFrame(float dt) {}
            public void OnUnload() {}
        }
        """);
    SetCode(1);
    string Export(bool actual=false)
    {
        db.Refresh();
        var result=GameCompiler.Compile([code],forExport:true);
        if (result.Assembly==null) throw new Exception(string.Join("\n",result.Issues.Select(x=>x.Message)));
        return GameBuilder.WriteGame(output,scene.Clone(),actual && player!=null ? player : fake,result.Assembly,db.Root);
    }
    PublishedUpdate Publish(string game,string version,PublishedUpdate? baseline=null)
    {
        (UpdateSettings.Load(db.Root) with {Enabled=true,Url=url,Version=version}).Save(db.Root);
        key ??= UpdateSettings.Load(db.Root).KeyId;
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
        foreach (var bytes in changed)
        {
            var blob=Path.Combine(files,Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()+".bin");
            expected.Add(blob);
            Check(File.ReadAllBytes(blob).SequenceEqual(bytes),version+" exports expected blob "+Path.GetFileName(blob));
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
    Check(manifest.Contains("Scripts.dll") && !manifest.Contains("NotShipped") && !manifest.Contains("Editor/") &&
        !manifest.Contains("Business.cs") && !File.Exists(Path.Combine(first,"ProjectSettings","Updates.json")),
        "signed feed excludes the editor, source files and arbitrary DLLs");
    using(var start=await UpdateSession.PrepareAsync(first))
    {
        Check(!start.IsPending && start.Notice==null && start.Version=="1.0" && requests.Count==1,"no download when current");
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

    File.WriteAllText(config,"v2");
    File.Delete(obsolete);
    var big=new byte[2*1024*1024];
    new Random(52).NextBytes(big);
    var largeFile=Path.Combine(db.AssetRoot,"New.bytes");
    File.WriteAllBytes(largeFile,big);
    var b=await Delta(a,"1.1",File.ReadAllBytes(config),big);
    var resourceUpdate=Snapshot(b.Directory);
    Upload(b);
    Check(b.Changed==2 && b.Bytes==big.Length+2 && b.Revision>a.Revision,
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
        Check(!File.Exists(Path.Combine(changed.DataRoot,"Assets","Old.txt")) &&
            File.ReadAllBytes(Path.Combine(changed.DataRoot,"Assets","New.bytes")).SequenceEqual(big) &&
            File.ReadAllText(Path.Combine(changed.DataRoot,"Assets","Balance.json.meta")).Contains(db.At(config)!.Id),
            "deletion, bytes and GUIDs match the new version");
        using (var competing=await UpdateSession.PrepareAsync(first))
            Check(competing.Version=="1.0" && !competing.IsPending,"another launch cannot see unconfirmed content");
        VerifyGame(changed,"code1 v2");
        changed.Confirm();
    }

    SetCode(2);
    var scripts=GameCompiler.Compile([code],forExport:true).Assembly ?? throw new Exception("script fixture failed to compile");
    var c=await Delta(b,"2.0",scripts);
    Check(originalBuild.SequenceEqual(Snapshot(output)) && resourceUpdate.SequenceEqual(Snapshot(b.Directory)),
        "standalone exports leave the original game and both signed baselines unchanged");
    Upload(c);
    Check(c.Changed==1 && c.Bytes==scripts.Length,"code-only delta contains one blob");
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
    File.WriteAllText(config,"unconfirmed");
    var d=Publish(Export(),"3.0",c);
    Upload(d);
    using (var pending=await UpdateSession.PrepareAsync(first))
        Check(pending.Version=="3.0" && pending.IsPending,"new candidate awaits successful startup");
    using (var recovered=await UpdateSession.PrepareAsync(first))
        Check(!recovered.IsPending && recovered.Version=="2.0" && recovered.Notice!=null,"crash before confirmation rolls back");
    var invalidGame=Export();
    File.WriteAllText(Path.Combine(invalidGame,"Scripts.dll"),"invalid managed code");
    var bad=Publish(invalidGame,"3.1",d);
    Upload(bad);
    if (player!=null) await RunPlayer("2.0","code2 v2");
    else
    {
        using var pending=await UpdateSession.PrepareAsync(first);
        Check(pending.Rollback("bad image") && pending.Version=="2.0","immediate rollback");
    }
    await web.StopAsync();
    using (var offline=await UpdateSession.PrepareAsync(first))
    {
        Check(offline.Version=="2.0" && offline.Notice!=null,"offline boot uses last known good version");
        VerifyGame(offline,"code2 v2");
        File.WriteAllText(Path.Combine(offline.DataRoot,"Scripts.dll"),"altered");
        try { offline.ReadScripts(); throw new Exception("accepted changed DLL"); }
        catch (InvalidDataException) {}
    }
    using (var repaired=await UpdateSession.PrepareAsync(first))
        Check(repaired.Version=="1.1" && !repaired.IsPending,"damaged active cache falls back to verified previous version");
    Check(File.ReadAllText(Path.Combine(first,"Assets","Balance.json"))=="v1","original distribution remains untouched");
}
finally
{
    if (key!=null && CngKey.Exists("CuiGuang.Update."+key))
    {
        using var generated=CngKey.Open("CuiGuang.Update."+key);
        generated.Delete();
    }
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
