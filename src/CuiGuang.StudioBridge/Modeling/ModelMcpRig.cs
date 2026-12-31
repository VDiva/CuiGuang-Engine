using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    // The workbench dispatcher owns the document, the selection and the playback
    // timer. Validate arguments before touching any of them, including selection.
    void McpRig(string tool, Program.McpInput a)
    {
        int Integer(string key, int min, int max)
        {
            int value = a.Number(key);
            if (value < min || value > max) throw new InvalidDataException($"参数 {key} 应为 {min} 至 {max} 的整数。");
            return value;
        }
        int Bone()
        {
            if (model.Bones.Count == 0) throw new InvalidOperationException("请先建立骨架。");
            return Integer("bone", 0, model.Bones.Count - 1);
        }
        string BoneName(int id)
        {
            bool Used(string value) => model.Bones.Where((_, i) => i != id)
                .Any(b => b.Name.Equals(value, StringComparison.OrdinalIgnoreCase));
            if (a.Has("name"))
            {
                string name = a.Text("name", 96).Trim();
                if (Used(name)) throw new InvalidDataException("请使用尚未占用的骨骼名称。");
                return name;
            }
            if (id < model.Bones.Count) return model.Bones[id].Name;
            int n = id + 1;
            while (Used($"Bone.{n:000}")) n++;
            return $"Bone.{n:000}";
        }

        switch (tool)
        {
            case "model_bone_add":
            case "model_bone_edit":
            {
                bool add = tool == "model_bone_add";
                a.Only(add ? "parent" : "bone", "head", "tail", "name");
                if (add && model.Bones.Count >= ModelDocument.MaxBones)
                    throw new InvalidOperationException("最多支持 256 根骨骼。");
                if (!add && !a.Has("head") && !a.Has("tail") && !a.Has("name"))
                    throw new InvalidDataException("请提供 name、head 或 tail。");
                int id = add ? model.Bones.Count : Bone();
                int parent = add ? Integer("parent", -1, id - 1) : model.Bones[id].Parent;
                var head = add || a.Has("head") ? a.Vec("head") : model.Bones[id].Head;
                var tail = add || a.Has("tail") ? a.Vec("tail") : model.Bones[id].Tail;
                if (Vector3.DistanceSquared(head, tail) < 1e-12f)
                    throw new InvalidDataException("骨骼首尾不能重合。");
                var bone = new ModelBone(BoneName(id), parent, head, tail);
                Edit(() =>
                {
                    if (add) model.AddBone(parent, head, tail);
                    model.Bones[id] = bone;
                    view.Bone = id;
                }, add ? "已添加骨骼。" : "已修改绑定姿态。");
                if (stage != Stage.Rig) SetStage(Stage.Rig);
                return;
            }
            case "model_bind":
            {
                if (model.FaceCount == 0) throw new InvalidOperationException("请先创建网格。");
                string mode = a.Text("mode");
                switch (mode)
                {
                    case "quick":
                        a.Only("mode");
                        QuickRig(); // QuickRig already records the two bones and weights as one edit.
                        break;
                    case "auto":
                        a.Only("mode");
                        if (model.Bones.Count == 0) throw new InvalidOperationException("请先建立骨架。");
                        Edit(model.AutoWeights, "已按骨段距离分配权重。");
                        break;
                    case "rigid":
                    case "part":
                        if (mode == "part") a.Only("mode", "bone", "face");
                        else a.Only("mode", "bone");
                        int bone = Bone();
                        int face = mode == "part" ? Integer("face", 0, model.FaceCount - 1) : -1;
                        Edit(() =>
                        {
                            if (face < 0) model.BindRigid(bone);
                            else model.BindPart(face, bone);
                            view.Bone = bone;
                        }, face < 0 ? "已绑定全部顶点。" : "已绑定指定部件。");
                        break;
                    default: throw new InvalidDataException("mode 须为 quick、auto、rigid 或 part。");
                }
                if (stage != Stage.Weight) SetStage(Stage.Weight);
                return;
            }
            case "model_weight":
            {
                a.Only("bone", "center", "points", "radius", "strength");
                int bone = Bone();
                if (model.Bones.Count < 2) throw new InvalidOperationException("绘制权重至少需要两根骨骼。");
                var points = McpStrokePoints(a);
                if (!a.Has("radius") || !a.Has("strength")) throw new InvalidDataException("请提供 radius 和 strength。");
                float r = a.Float("radius", 0, 1e-5f, 1e6f);
                float strength = a.Float("strength", 0, -1, 1);
                if (strength == 0) throw new InvalidDataException("权重增量不能为零。");
                Edit(() =>
                {
                    var old = model.Weights.ToArray();
                    foreach (var center in points) model.PaintWeight(bone, center, r, strength);
                    if (old.SequenceEqual(model.Weights))
                        throw new InvalidOperationException("笔刷没有改变权重，请检查中心、半径和当前权重。");
                    view.Bone = bone;
                }, "已绘制骨骼权重。");
                radius = r;
                SetStage(Stage.Weight);
                return;
            }
            case "model_keyframe":
            {
                int target = Integer("frame", 0, ModelDocument.MaxFrame);
                switch (a.Text("action"))
                {
                    case "set":
                        a.Only("action", "frame", "bone", "rotation");
                        if (model.Bones.Count == 0) throw new InvalidOperationException("请先建立骨架。");
                        if (model.Keys.Count >= ModelDocument.MaxKeys && !model.Keys.ContainsKey(target))
                            throw new InvalidOperationException("已达到关键帧数量上限。");
                        int bone = a.Has("bone") ? Bone() : -1;
                        bool rotate = a.Has("rotation");
                        if (rotate && bone < 0) throw new InvalidDataException("设置 rotation 时必须指定 bone。");
                        // An explicit rotation edits one joint of the target pose. Without
                        // one, copy the current playhead pose, including interpolated frames.
                        var pose = model.Sample(rotate ? target : frame);
                        if (rotate)
                        {
                            var angles = a.Vec("rotation") * Rad;
                            pose[bone] = Quaternion.CreateFromYawPitchRoll(angles.Y, angles.X, angles.Z);
                        }
                        Edit(() =>
                        {
                            model.SetKey(target, pose);
                            if (bone >= 0) view.Bone = bone;
                            frame = target;
                        }, $"已记录第 {target} 帧。");
                        break;
                    case "delete":
                        a.Only("action", "frame");
                        if (!model.Keys.ContainsKey(target)) throw new InvalidOperationException("指定帧没有关键帧。");
                        Edit(() => { model.Keys.Remove(target); frame = target; }, $"已删除第 {target} 帧。");
                        break;
                    default: throw new InvalidDataException("action 须为 set 或 delete。");
                }
                if (stage != Stage.Pose) SetStage(Stage.Pose);
                return;
            }
            case "model_animation":
                switch (a.Text("action"))
                {
                    case "seek":
                        a.Only("action", "frame");
                        Scrub(Integer("frame", 0, endFrame));
                        return;
                    case "play":
                        a.Only("action", "frame");
                        if (model.Keys.Count == 0) throw new InvalidOperationException("请先为骨骼插入关键帧。");
                        if (a.Has("frame")) Scrub(Integer("frame", 0, endFrame));
                        if (!Playing) TogglePlay();
                        return;
                    case "pause":
                        a.Only("action");
                        Stop();
                        return;
                    case "settings":
                        a.Only("action", "fps", "endFrame", "frame");
                        if (!a.Has("fps") && !a.Has("endFrame"))
                            throw new InvalidDataException("请提供 fps 或 endFrame。");
                        int fps = a.Has("fps") ? Integer("fps", 1, 240) : model.Fps;
                        int last = a.Has("endFrame") ? Integer("endFrame", 1, ModelDocument.MaxFrame) : endFrame;
                        if (last < model.Keys.Keys.LastOrDefault()) throw new InvalidDataException("结束帧需要包含全部关键帧。");
                        int next = a.Has("frame") ? Integer("frame", 0, last) : Math.Min(frame, last);
                        Edit(() => { model.Fps = fps; endFrame = last; frame = next; }, "已更新动画时间范围。");
                        if (stage != Stage.Pose) SetStage(Stage.Pose);
                        return;
                    default: throw new InvalidDataException("action 须为 seek、play、pause 或 settings。");
                }
            default: throw new InvalidDataException("未知的骨架或动画工具。");
        }
    }
}
