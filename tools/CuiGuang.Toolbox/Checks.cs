using System.IO.Compression;
using System.Text.Json;
using CuiGuang.Art;
using CuiGuang.Studio2D;
using CuiGuang.Tables;

namespace CuiGuang.Toolbox;

static class Checks
{
    static void Require(bool pass,string step) { if(!pass) throw new InvalidDataException(step); }
    static void Reject(Action action)
    {
        try {action();}
        catch(Exception e) when (e is InvalidDataException or IOException) {return;}
        throw new InvalidDataException("未拒绝无效包。");
    }
    internal static async Task Run(Shell shell,string output,string[] args)
    {
        string report=Path.Combine(output,"checks.txt");
        File.WriteAllText(report,"");
        void Pass(string topic)=>File.AppendAllText(report,"PASS  "+topic+"\n");
        var temp=Directory.CreateTempSubdirectory("CuiGuang-Toolbox-");
        try
        {
            string TestDir(string key)=>temp.CreateSubdirectory(key).FullName;
            await RepositoryChecks.Run(TestDir("git"),true); Pass("Git");
            await RepositoryChecks.Run(TestDir("svn"),false); Pass("SVN");
            ProjectInspect.SelfTest(TestDir("compare")); Pass("scene/prefab diff + API");
            ArtPanel.SelfTest(TestDir("art")); Pass("art");
            TablesPanel.SelfTest(TestDir("data")); Pass("tables");
            Studio2DPanel.SelfTest(TestDir("2d")); Pass("2D");
            LogPanel.SelfTest(TestDir("log")); Pass("log");
            await Task.Run(()=>TestPacks(TestDir("packs"))); Pass("packages, rollback, verification and backups");
            if(Array.IndexOf(args,"--trial") is int i && i>=0)
            {
                var library=TestDir("launch");
                var package=Path.Combine(temp.FullName,"trial.cgpack");
                await Task.Run(()=>{
                    Packages.Pack(args[i+1],package,"1.0");
                    Packages.Install(package,library);
                    Packages.Activate(library,"1.0");
                });
                var game=ReleasePanel.Start(Packages.GameFolder(library,"1.0"),true);
                var log=await ReleasePanel.Monitor(game,"1.0",TestDir("reports")).WaitAsync(TimeSpan.FromSeconds(70));
                Require(File.ReadAllText(log).Contains("ExitCode=0"),"试运行失败 "+File.ReadAllText(log));
                Pass("packaged Game.exe --check");
            }
            await shell.Screenshots(output,Path.Combine(temp.FullName,"svn","svn 副本")); Pass("seven panels + SVN view");
        }
        finally
        {
            // Git and Subversion both create read-only database objects on Windows.
            var options=new EnumerationOptions { RecurseSubdirectories=true, AttributesToSkip=FileAttributes.ReparsePoint };
            foreach(var file in temp.EnumerateFiles("*",options))
                if(file.IsReadOnly) file.IsReadOnly=false;
            temp.Delete(true);
        }
    }

    static void TestPacks(string dir)
    {
        string root=Directory.CreateDirectory(Path.Combine(dir,"game")).FullName;
        var lib=Path.Combine(dir,"local");
        void Write(string path,string text)=>File.WriteAllText(Path.Combine(root,path),text);
        Write("Game.exe","exe"); Write("Game.cgs","old"); Write("remove.txt","gone");
        string full=Path.Combine(dir,"full.cgpack"),delta=Path.Combine(dir,"delta.cgpack");
        var v1=Packages.Pack(root,full,"1.0");
        Packages.Install(full,lib); Packages.Activate(lib,"1.0");
        Write("Game.cgs","new"); File.Delete(Path.Combine(root,"remove.txt")); Write("新增.txt","ok");
        Packages.Pack(root,delta,"1.1",v1);
        using(var z=ZipFile.OpenRead(delta)) Require(z.Entries.Count==3 && z.GetEntry("data/Game.exe")==null,"不是增量包");
        Reject(()=>Packages.Install(delta,Path.Combine(dir,"wrong")));
        Packages.Install(delta,lib);
        Require(Packages.Active(lib)=="1.0","覆盖了旧版");
        Packages.Activate(lib,"1.1");
        var next=Packages.GameFolder(lib,"1.1");
        Require(!File.Exists(Path.Combine(next,"remove.txt")) && File.ReadAllText(Path.Combine(next,"Game.cgs"))=="new","增量错误");
        Packages.Activate(lib,"1.0");
        File.WriteAllText(Path.Combine(next,"Game.cgs"),"bad");
        Reject(()=>Packages.Activate(lib,"1.1"));
        Require(Packages.Active(lib)=="1.0","坏包改变了当前版本");
        File.Delete(Path.Combine(root,"Game.cgs"));
        Directory.CreateDirectory(Path.Combine(root,"Game_Data"));
        Write("Game_Data/resources.cgdata","ciphertext");
        string packed=Path.Combine(dir,"protected.cgpack");
        Packages.Pack(root,packed,"1.2");
        Packages.Install(packed,lib);
        Require(File.ReadAllText(Path.Combine(Packages.GameFolder(lib,"1.2"),"Game_Data","resources.cgdata"))=="ciphertext",
            "加密资源包未随游戏安装");
        var invalid=Path.Combine(dir,"bad.zip");
        using(var z=ZipFile.Open(invalid,ZipArchiveMode.Create))
        using(var s=z.CreateEntry("manifest.json").Open())
            JsonSerializer.Serialize(s,v1 with {Version="2.0",Files=[..v1.Files,new("../outside",0,new string('0',64))]});
        Reject(()=>Packages.Install(invalid,lib));
        Reject(()=>Packages.Pack(root,Path.Combine(root,"self.cgpack"),"3.0"));
        Directory.CreateDirectory(Path.Combine(root,"Assets","空目录"));
        Directory.CreateDirectory(Path.Combine(root,".svn")); Write(".svn/wc.db","skip");
        var backup=Path.Combine(dir,"save.cgbak");
        Packages.Pack(root,backup,"test",project:true);
        Packages.Install(backup,dir,true);
        string copy=Path.Combine(dir,"恢复-test");
        Require(File.Exists(Path.Combine(copy,"新增.txt")) && Directory.Exists(Path.Combine(copy,"Assets","空目录")) &&
            !Directory.Exists(Path.Combine(copy,".svn")),"备份恢复错误");
        Reject(()=>Packages.Install(backup,dir,true));
    }
}
