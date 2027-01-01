using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Editor;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelRigWindow
{
    internal static void CheckMotionLinks()
    {
        static void Require(bool condition, string what)
        {
            if (!condition) throw new InvalidDataException("共享动作检查失败 · " + what);
            Console.WriteLine("PASS " + what);
        }
        var folder = Directory.CreateTempSubdirectory("CuiGuang-MotionLink-");
        try
        {
            CheckDirect(folder.FullName);
            var doc = new StudioDocument();
            doc.CreateProject(Path.Combine(folder.FullName, "动作库"));
            var db = ProjectDatabase.Open(doc.ProjectFile);
            CheckArmAlignment(db);
            string Asset(string name) => Path.Combine(db.AssetRoot, name);
            var target = Asset("目标.glb");
            var source = Asset("动作.glb");
            var controller = Asset("通用.cgstate");
            var output = Asset("共享.glb");
            var model = Character(true);
            ModelFiles.Save(Character(false), target);
            ModelFiles.Save(model, source);
            var state = new StateMachineAsset
            {
                Clip = 1, Speed = .7f,
                Layers = [new AnimationLayer { Clip = 0, RootBoneMask = "mixamorig:LeftArm" }]
            };
            state.Save(controller);
            db.Refresh();
            var to = new RigAsset(db.Root, target);
            var from = new RigAsset(db.Root, source);
            to.Rig.Save();
            from.Rig.Save();
            MotionLink.Create(to, from, 0, true, "", false, 1, controller, output);
            MotionLink Current() => MotionLink.ForModel(db.Root, output) ?? throw new InvalidDataException("未保存动作链接。");
            Require(!Current().Refresh(db.Root), "加载链接后跳过未更改的动作");
            doc.Change("import", JsonSerializer.SerializeToElement(new { path = output }), new FlyCamera());
            AnimatorComponent Actor() => doc.Object.GetComponent<AnimatorComponent>()!;
            Require(Actor().Clip == 1 && Actor().Layers.Single().RootBoneMask == "左上臂" &&
                ((StateMachineAsset)LogicAsset.Load(controller)).Layers![0].RootBoneMask == "mixamorig:LeftArm",
                "场景导入时复用控制器，单独重映射遮罩");
            state.Speed = .45f;
            state.Save(controller);
            Require(doc.RefreshLinkedAssets([controller]).Length == 1 && Actor().Speed == .45f &&
                Actor().Layers.Single().RootBoneMask == "左上臂", "共享控制器热更新");
            string other = Asset("场景覆盖.cgstate");
            state.Speed = .6f;
            state.Save(other);
            doc.Change("applyAsset", JsonSerializer.SerializeToElement(new { path = other }), new FlyCamera());
            Require(Actor().Speed == .6f && Actor().Layers.Single().RootBoneMask == "左上臂",
                "场景中单独指定其他来源控制器");
            string single = Asset("选段.glb");
            var selected = MotionLink.Create(to, from, 1, false, "自定义动作", false, 1, null, single);
            Require(new RigAsset(db.Root, single).Clips is [{ name: "自定义动作" }], "只关联所选动作");
            selected.Disconnect(db.Root);
            model.Clips.Reverse();
            model.Clips[1].Fps = 12;
            void WriteModel()
            {
                File.WriteAllBytes(source + ".tmp", ModelFiles.BuildGlb(model).WriteGLB().ToArray());
                File.Move(source + ".tmp", source, true);
            }
            using (var done = new ManualResetEventSlim())
            using (var watcher = new LinkedAssetWatcher(db.Root, _ => { }))
            {
                string? error = null;
                watcher.WatchMotionLinks((message, failed) => { if (failed) error = message; done.Set(); });
                WriteModel();
                if (!done.Wait(TimeSpan.FromSeconds(12)) || error != null)
                    throw new InvalidDataException(error ?? "自动更新超时。");
            }
            var clips = new RigAsset(db.Root, output).Clips;
            Require(clips.Length == 2 && clips[0].name == "挥手" && clips[1].name == "抬腿" &&
                Math.Abs(clips[0].duration - 2) < .01f && doc.RefreshLinkedAssets([output]).Length == 1 &&
                Math.Abs(Actor().ClipDuration(0) - 2) < .01f && Actor().Speed == .6f,
                "自动同步重排和变速的动作，保持控制器序号与对象单独设置");
            var additional = model.Clips[0].Clone();
            additional.Name = "新动作";
            model.Clips.Insert(0, additional);
            WriteModel();
            Require(Current().Refresh(db.Root) && new RigAsset(db.Root, output).Clips.Select(c => c.name)
                .SequenceEqual(["挥手", "抬腿", "新动作"]), "新增动作自动追加在原有动作之后");
            var next = MotionLink.Create(to, new RigAsset(db.Root, source), 0, true, "", false, 1, controller,
                Asset("共享二.glb"));
            Require(next.Takes.SequenceEqual(Current().Takes), "重新导出来源后加入的角色沿用共享控制器顺序");
            var linked = Current();
            model.Clips[1].Name = "改名";
            WriteModel();
            try { linked.Refresh(db.Root); throw new Exception("错误地替换了缺失的片段。"); }
            catch (InvalidDataException) { }
            Require(ProjectFbx.Digest(output) == linked.Generated, "来源缺失时保留原有模型");
            File.WriteAllBytes(output, File.ReadAllBytes(target));
            try { linked.Refresh(db.Root); throw new Exception("错误地覆盖了用户的模型。"); }
            catch (IOException) { }
            linked.Disconnect(db.Root);
            Require(ProjectFbx.Digest(output) == ProjectFbx.Digest(target) && MotionLink.ForModel(db.Root, output) == null,
                "保护手动修改的模型，取消链接时保留文件");
        }
        finally { folder.Delete(true); }
    }
}
