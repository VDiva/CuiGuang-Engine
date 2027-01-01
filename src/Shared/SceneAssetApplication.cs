using System.IO;
using CuiGuang.Core;
using CuiGuang.PlayKit.Animation;
using ModelRoot = SharpGLTF.Schema2.ModelRoot;

namespace CuiGuang.Editor;

internal static class SceneAssetApplication
{
    public static GameObject Apply(Scene scene, ProjectAsset file, GameObject target)
    {
        switch (file.Extension)
        {
            case ".cgvolume":
                var root = SceneFile.InferProjectRoot(file.Path) ?? throw new InvalidDataException("请打开后处理配置所在的项目。");
                var previous = target.Components.OfType<PostProcessVolumeComponent>().FirstOrDefault();
                var volume = previous == null ? new PostProcessVolumeComponent() : (PostProcessVolumeComponent)previous.Clone();
                volume.ProfilePath = Path.GetRelativePath(root,file.Path).Replace('\\','/');
                volume.RefreshProfile(root);
                if (previous == null) target.Add(volume);
                else previous.CopyLook(volume);
                break;
            case ".cgworld": return WorldAsset.Load(file.Path).Apply(scene, target);
            case ".cgtimeline":
                var animation = TimelineAsset.Load(file.Path);
                animation.Prepare(scene, target)();
                if (animation.Subject == null && animation.Camera == null)
                    return scene.Objects.Single(o=>o.Name==animation.Bindings[0].Name);
                if (animation.Subject == null) return World.FindMainCamera(scene) ?? throw new InvalidDataException("场景缺少摄像机。");
                break;
            case ".cgui": HudAsset.Load(file.Path).Apply(target); break;
            case ".cgrig2d": Skeleton2DComponent.Attach(target, file); break;
            case ".cganim": ApplyMotion(file, target); break;
            case ".cgbp" or ".cgclip" or ".cgstate" or ".cgbt" or ".cgbb" or ".cgdialogue" or ".cgquest" or ".cgskill" or ".cgtable":
                return ApplyLogicAsset(file, target);
            default: throw new InvalidDataException("此资源不能直接挂载到对象。");
        }
        return target;
    }

    public static void Link(GameObject owner, ProjectAsset file)
    {
        if (file.Extension is ".cgclip" or ".cgstate" or ".cganim")
            foreach (var key in new[] { ".cgclip", ".cgstate", ".cganim" }) owner.AssetLinks.Remove(key);
        if (file.Extension is not (".cgmat" or ".cgmi")) owner.AssetLinks[file.Extension] = file.Id;
    }

    public static void Detach(GameObject owner, Component component)
    {
        string[] keys = component switch
        {
            VisualLogicComponent => [".cgbp"],
            LogicAssetsComponent => [".cgbt", ".cgbb", ".cgdialogue", ".cgquest", ".cgskill", ".cgtable"],
            AnimatorComponent => [".cgclip", ".cgstate", ".cganim"],
            TimelineComponent => [".cgtimeline"],
            HudComponent => [".cgui"],
            Stage2DComponent => [".cg2d"],
            Skeleton2DComponent => [".cgrig2d"],
            PostProcessVolumeComponent => [".cgvolume"],
            ParticlesComponent => [".cgfx"],
            _ => []
        };
        foreach (var key in keys) owner.AssetLinks.Remove(key);
    }

    public static void Assign(LogicAssetsComponent config, LogicAsset data)
    {
        switch (data)
        {
            case BehaviorAsset value: config.Behavior = value; break;
            case BlackboardAsset value: config.Blackboard = value; break;
            case DialogueAsset value: config.Dialogue = value; break;
            case QuestAsset value: config.Quest = value; break;
            case SkillAsset value: config.Skill = value; break;
            case TableAsset value: config.Table = value; break;
        }
    }

    public static LogicAsset NewLogicAsset(string extension, AnimatorComponent? source)
    {
        var data = LogicAsset.Create(extension);
        if (data is ClipAsset clip && source != null)
        {
            clip.Clip = source.Clip;
            clip.Loop = source.Loop;
            clip.Speed = source.Speed;
            clip.FadeSeconds = source.FadeSeconds;
            if (clip is StateMachineAsset state) state.CopyControllerFrom(source);
        }
        return data;
    }

    public static GameObject ApplyLogicAsset(ProjectAsset item, GameObject target)
    {
        var data = LogicAsset.Load(item.Path);
        if (data is BlueprintAsset graph) ApplyRules(target, graph.Compile());
        else if (data is ClipAsset clip)
        {
            var animator = target.Components.OfType<AnimatorComponent>().FirstOrDefault() ?? new AnimatorComponent();
            clip.Apply(animator);
            animator.Enabled = true;
            if (!target.Components.Contains(animator)) target.Add(animator);
        }
        else
        {
            var config = target.Components.OfType<LogicAssetsComponent>().FirstOrDefault() ?? target.Add(new LogicAssetsComponent());
            config.Enabled = true;
            Assign(config, data);
        }
        return target;
    }

    public static void ApplyRules(GameObject owner, IReadOnlyList<VisualLogicComponent> rules)
    {
        // Keep unrelated components, including their relative execution order.
        int next = 0;
        for (int i = 0; i < owner.Components.Count; ++i)
        {
            if (owner.Components[i] is not VisualLogicComponent) continue;
            if (next < rules.Count) owner.Components[i] = rules[next++];
            else owner.Components.RemoveAt(i--);
        }
        while (next < rules.Count) owner.Components.Add(rules[next++]);
    }

    static (byte[] Glb, int Clip) ReadMotion(string path)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return AnimationPanel.ReadPlayback(path);
        // The procedural rig samples a WPF Viewport3D. The native Studio bridge
        // runs on an MTA thread, so transfer only immutable GLB data back to it.
        var done = new TaskCompletionSource<(byte[],int)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try { done.SetResult(AnimationPanel.ReadPlayback(path)); }
            catch (Exception error) { done.SetException(error); }
            finally { System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown(); }
        }) { IsBackground = true, Name = "Animation bake" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return done.Task.GetAwaiter().GetResult();
    }

    public static void ApplyMotion(ProjectAsset item, GameObject target)
    {
        var (bytes, clip) = ReadMotion(item.Path);
        // Parse the embedded GLB in memory before using the engine importer. This rejects
        // external references and uses exactly the same mesh order as a regular model import.
        var model = ModelRoot.ParseGLB(new ArraySegment<byte>(bytes));
        if ((uint)clip >= model.LogicalAnimations.Count) throw new InvalidDataException("找不到所选动画片段。");
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".glb");
        GameObject imported;
        try
        {
            model.SaveGLB(path);
            imported = ModelLoader.Load(path, out _);
            var (center, radius) = imported.Bounds();
            if (!float.IsFinite(radius) || radius <= 0 || !float.IsFinite(center.Length())) throw new InvalidDataException("模型尺寸无效。");
            imported.Scale = new(1 / radius);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
        bool empty = target.Meshes.Count == 0;
        bool ownModel = target.AssetLinks.GetValueOrDefault(item.Extension) == item.Id && target.AssetId == "";
        if (!empty && !ownModel && (imported.Meshes.Count != target.Meshes.Count ||
            imported.Meshes.Where((mesh, index) => mesh.Vertices.Length != target.Meshes[index].Vertices.Length ||
                !mesh.Indices.AsSpan().SequenceEqual(target.Meshes[index].Indices)).Any()))
            throw new InvalidOperationException("动画与目标模型不匹配。请拖到空白处创建角色，或选择对应的 GLB 模型。");

        if (empty || ownModel)
        {
            target.Meshes.Clear();
            target.Meshes.AddRange(imported.Meshes);
            target.Source = imported.Source;
            if (target.MaterialId == "") target.MaterialSlots = imported.MaterialSlots;
            if (empty) target.Scale = imported.Scale;
        }
        var animator = target.Components.OfType<AnimatorComponent>().FirstOrDefault()
            ?? target.Add(new AnimatorComponent());
        animator.Data = imported.Get<AnimatorComponent>()!.Data;
        animator.ReadClips(model);
        animator.Enabled = true;
        animator.Clip = clip;
    }
}
