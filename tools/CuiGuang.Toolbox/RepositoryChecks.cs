namespace CuiGuang.Toolbox;

static class RepositoryChecks
{
    static void Check(bool ok, string step) { if(!ok) throw new InvalidDataException(step); }

    public static async Task Run(string temp, bool git)
    {
        var root = Directory.CreateDirectory(Path.Combine(temp, git ? "git 仓库" : "svn 副本")).FullName;
        var repo = new Repository(root,git?Vcs.Git:Vcs.Svn);
        const string path = "资源 @名称 [1].txt";
        var file = Path.Combine(root,path);
        var remote=Path.Combine(temp,git?"remote.git":"repository");
        if(git)
        {
            await Repository.Run(temp,"git","init","--bare",remote);
            await Repository.Run(root,"git","init","-b","main");
            await Repository.Run(root,"git","config","user.name","Toolbox Check");
            await Repository.Run(root,"git","config","user.email","toolbox@example.invalid");
            await Repository.Run(root,"git","config","commit.gpgsign","false");
            await Repository.Run(root,"git","config","core.hooksPath",Path.Combine(temp,"no-hooks"));
            await Repository.Run(root,"git","remote","add","origin",remote);
        }
        else
        {
            await Repository.Run(temp,"svnadmin","create",remote);
            await Repository.Run(root,"svn","checkout",new Uri(remote).AbsoluteUri,".");
        }
        Check(Repository.Detect(root)?.Kind==repo.Kind, "检测仓库失败");
        File.WriteAllText(file,"Base version 1.00 of the scene content for review. 初始内容\n");
        var change=(await repo.Status()).Changes.Single();
        Check(change.Path==path && change.State=="未跟踪","状态错误 "+change);
        await repo.Add([change]);
        if(git)
        {
            await repo.Unstage((await repo.Status()).Changes.ToArray());
            Check((await repo.Status()).Changes.Single().State=="未跟踪" && File.Exists(file),"首次提交前取消暂存");
            await repo.Add([change]);
        }
        await repo.Commit((await repo.Status()).Changes.ToArray(),"首次提交");
        if(git) await repo.Push(await repo.Destination());
        File.WriteAllText(file,"编辑关卡 assets\n");
        File.WriteAllText(Path.Combine(root,"other.txt"),"keep");
        var changes=(await repo.Status()).Changes;
        change=changes.Single(i=>i.Path==path);
        var diff=await repo.Diff(change);
        Check(diff.Contains("编辑关卡"),"差异错误 "+diff);
        if(git)
        {
            await repo.Add(changes.ToArray());
            await repo.Unstage([(await repo.Status()).Changes.Single(i=>i.Path==path)]);
            Check((await repo.Status()).Changes.Single(c=>c.Path==path).State=="修改","取消暂存");
            await repo.Add([change]);
        }
        await repo.Commit([(await repo.Status()).Changes.Single(i=>i.Path==path)],"第二次提交");
        Check((await repo.Status()).Changes.Single().Path=="other.txt","误提交");
        if(git)
        {
            await repo.Push(await repo.Destination());
            await repo.Branch("feature/new",true);
            Check((await repo.Branches()).Contains("feature/new"),"新分支");
            await repo.Branch("main",false);
        }
        await repo.Update();
        var log=await repo.History();
        Check(log.Count==2 && log[0].Message=="第二次提交","历史记录错误 "+string.Join(" | ",log));
        Check((await repo.History(path)).Count==2,"单文件历史");
        Check((await repo.RevisionDiff(log[0])).Contains("编辑关卡"),"历史差异");
        var scene=CuiGuang.Core.World.Create(false);
        var pathScene=Path.Combine(root,"山谷.cgs");
        CuiGuang.Core.SceneFile.Save(scene,pathScene);
        await repo.Add([(await repo.Status()).Changes.Single(c=>c.Path=="山谷.cgs")]);
        await repo.Commit([(await repo.Status()).Changes.Single(c=>c.Path=="山谷.cgs")],"关卡");
        scene.Name="山谷 · 夜间";
        scene.SunIntensity=.4f;
        CuiGuang.Core.SceneFile.Save(scene,pathScene);
        var compare=await repo.Diff((await repo.Status()).Changes.Single(c=>c.Path=="山谷.cgs"));
        Check(compare.Contains("山谷 · 夜间") && compare.Contains("光照强度"),"版本库场景差异");
        if(!git)
        {
            File.WriteAllText(file,"编辑关卡 assets\n新增道具\n");
            await repo.Lock(path,true);
            Check((await repo.Status()).Changes.Any(i=>i.Path==path && i.State.Contains("锁")),"SVN 锁定");
            await repo.Lock(path,false);
        }
    }
}
