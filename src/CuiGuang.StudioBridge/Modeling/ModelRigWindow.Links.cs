using CuiGuang.Core;
using Microsoft.Win32;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelRigWindow
{
    string? sharedController;

    void ShowCurrentLink()
    {
        if (target.Project is not { } root) return;
        MotionLink? link;
        try { link = MotionLink.ForModel(root, target.FileName); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            motion.Children.Add(Hint("共享动作配置不可用 · " + e.Message));
            return;
        }
        if (link == null) return;
        bool direct = link.Direct != null;
        motion.Children.Add(Heading(direct ? "已直接引用动作" : "已链接的动作库"));
        if (direct) motion.Children.Add(Command("载入来源和引用设置", () =>
        {
            if (source!=null && changed.Contains(source) && !Discard("放弃来源骨架尚未保存的修改并载入设置吗？")) return;
            _=LoadSource(link.Source.Resolve(root),link);
        }));
        var clips = link.All ? $"全部 {link.Takes.Length} 段" : link.Takes[0].Name;
        motion.Children.Add(Hint($"{link.Source.Relative}    ·    {clips}\n目标    {link.Target.Relative}" +
            (link.Controller == null ? "" : "\n控制器    " + link.Controller.Relative) +
            (link.AlignArms ? "\n已校正 T / A 姿势" : "")));
        motion.Children.Add(Pair(Command("立即同步", () => _ = SyncLink(root)),
            Command(direct ? "解除引用" : "取消链接", () =>
            {
                if (!Discard(direct ? "移除模型默认的动作引用？已放入场景的角色会保留现有引用。" :
                    "确定停止自动更新吗？将保留当前 GLB、原始文件及已放入场景的控制器设置。")) return;
                link.Disconnect(root);
                ShowMotion();
                Tell("已取消链接，保留现有模型及动作。");
            })));
    }

    Task SyncLink(string root) => Work("正在检查来源和骨架设置…", async () =>
    {
        var link = MotionLink.ForModel(root, target.FileName) ?? throw new IOException("此模型已取消链接。");
        bool updated = await Task.Run(() => link.Refresh(root));
        if (updated) Notify(hosted ? "rigSettings" : "saved");
        Tell(updated ? "已同步共享动作，请重新打开模型查看。" : "共享动作已是最新版本。");
    });

    void ShowLinkOptions(RigAsset input)
    {
        if (target.Project is not { } root || input.Project != root)
        {
            motion.Children.Add(Hint("将两份资源放在同一项目的 Assets 下即可链接共享动作。"));
            return;
        }
        motion.Children.Add(Heading("共享动作库"));
        void PickController()
        {
            var picker = new OpenFileDialog
            {
                Filter = "动画控制器|*.cgstate", Title = "选择与来源动作对应的控制器",
                InitialDirectory = Path.Combine(root, "Assets"), CheckFileExists = true
            };
            if (!Modal(() => picker.ShowDialog(this) == true)) return;
            sharedController = ProjectDatabase.Inside(Path.Combine(root, "Assets"), picker.FileName);
            ShowMotion();
        }
        if (sharedController == null) motion.Children.Add(Command("选择控制器（可选）…", PickController));
        else
        {
            motion.Children.Add(Hint(Path.GetFileName(sharedController)));
            motion.Children.Add(Pair(Command("更换控制器", PickController),
                Command("移除", () => { sharedController = null; ShowMotion(); })));
        }
        var current = Command("链接当前", () => ChooseLink(false));
        current.IsEnabled = sharedController == null;
        if (MotionLink.ForModel(root,target.FileName) is not { Direct: null })
        {
            var single = Command("引用当前", () => _ = SetReference(false));
            motion.Children.Add(feetToggle);
            single.IsEnabled = sharedController == null;
            motion.Children.Add(Pair(single, Command("引用全部", () => _ = SetReference(true), true)));
            motion.Children.Add(Hint("直接从来源播放，保留原始模型。将目标模型拖进场景即可，无需另存 GLB。"));
        }
        motion.Children.Add(Pair(current, Command("链接全部", () => ChooseLink(true))));
        motion.Children.Add(Hint("保存双方 Rig，并生成仅含所选来源动作的 GLB。来源变化时自动同步。链接全部可共用控制器，拖入场景时自动应用。"));
    }

    Task SetReference(bool all) => Work("正在验证直接引用的骨架和动作…", async () =>
    {
        var input = source ?? throw new InvalidOperationException("请先选择动作来源。");
        var previous = MotionLink.ForModel(target.Project, target.FileName);
        if (previous != null && !Discard("替换当前目标的默认动作引用？源动作和模型文件保持不变。")) return;
        float factor = TranslationScale();
        string name = clipName.Text.Trim();
        bool align = armToggle.IsChecked == true;
        bool plant = feetToggle.IsChecked == true;
        foreach (var asset in new[] { target, input })
            if (changed.Contains(asset) || !asset.Rig.Configured) SaveSettings(asset);
        var result = await Task.Run(() => MotionLink.Reference(target, input, selected, all, name, rootMotion,
            factor, sharedController, align, previous, plant));
        ShowMotion();
        Tell($"已引用 {result.Takes.Length} 段动作。将「{target.Name}」拖入场景即可使用。");
        Notify(hosted ? "rigSettings" : "saved");
    });

    void ChooseLink(bool all)
    {
        if (!previewButton.IsEnabled) throw new InvalidDataException(matchStatus.Text);
        var dialog = new SaveFileDialog
        {
            Filter = "GLB 模型|*.glb", AddExtension = true, InitialDirectory = Path.GetDirectoryName(target.FileName),
            FileName = target.Name + "-共享-" + source!.Name + ".glb", OverwritePrompt = false, Title = "生成共享动作模型"
        };
        if (Modal(() => dialog.ShowDialog(this) == true)) _ = ExportLink(dialog.FileName, all);
    }

    Task ExportLink(string path, bool all) => Work("正在生成共享动作模型…", async () =>
    {
        var input = source ?? throw new InvalidOperationException("请先选择动作来源。");
        float factor = TranslationScale();
        string name = clipName.Text.Trim();
        if (!all && name.Length == 0) throw new InvalidDataException("请输入新动作名称。");
        string output = ProjectDatabase.Inside(Path.Combine(target.Project!, "Assets"), path);
        if (Path.Exists(output)) throw new IOException("请为共享动作模型选择新的文件名。");
        foreach (var asset in new[] { target, input })
            if (changed.Contains(asset) || !asset.Rig.Configured) SaveSettings(asset);
        bool align = armToggle.IsChecked == true;
        await Task.Run(() => MotionLink.Create(target, input, selected, all, name, rootMotion, factor, sharedController, output, align));
        Tell("已链接动作库 · " + output);
        Notify(hosted ? $"rigResult:0:{output}" : "rigSaved:" + output);
    });
}
