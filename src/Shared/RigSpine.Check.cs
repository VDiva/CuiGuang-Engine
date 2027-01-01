using System.IO;
using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.Editor;

internal static partial class RigSpine
{
    internal static void Check(string scratch)
    {
        static void Require(bool test, string name)
        {
            if (!test) throw Bad("往返自检未通过 · " + name);
        }
        static void Reject(Action operation, string name)
        {
            try { operation(); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException) { return; }
            throw Bad("自检应拒绝 · " + name);
        }
        var rig = new Rig2D
        {
            Bones =
            [
                new() { Name = "root", ScaleX = -1 },
                new() { Name = "arm", Parent = "root", Length = 40 },
                new() { Name = "forearm", Parent = "arm", X = 40, Length = 30 },
                new() { Name = "hand", Parent = "forearm", X = 30, Length = 10 },
                new() { Name = "target", Parent = "root", X = 55, Y = 15 },
                new() { Name = "aim", Parent = "root", X = 72, Y = 20 }
            ],
            Slots =
            [
                new() { Name = "skin", Bone = "arm", X = 35, Width = 70, Height = 18, Color = "#AABBCC" },
                new() { Name = "sleeve", Bone = "arm", Shape = "triangle", Width = 11, Height = 15 },
                new() { Name = "wrist", Bone = "hand", Shape = "ellipse", Width = 12, Height = 8, Rotation = 32 }
            ],
            Ik =
            [
                new() { Name = "reach", Bones = ["arm", "forearm"], Target = "target", BendPositive = false, Mix = .75f },
                new() { Name = "look", Bones = ["hand"], Target = "aim" }
            ],
            Clips =
            [
                new() { Name = "wave", Keys =
                [
                    new() { Bone = "target", Curve = "smooth" },
                    new() { Bone = "target", X = -5, Y = 12, ScaleY = .8f, Curve = "step", Time = .5f },
                    new() { Bone = "target", Time = 1 },
                    new() { Bone = "root", Time = .25f, Rotation = 20 },
                    new() { Bone = "root", Time = .75f, Rotation = 30 }
                ] },
                new() { Name = "hold", Loop = false, Duration = 2, Keys = [new() { Bone = "hand", Rotation = 12, Time = 1 }] }
            ]
        };
        rig.AutoBind(rig.Slots[0], ["arm", "forearm"], 4, 2);
        rig.AutoBind(rig.Slots[1], ["arm"], 2, 2);
        string root = Path.GetFullPath(Path.Combine(scratch, "Spine" + Guid.NewGuid().ToString("N")));
        string assets = Path.Combine(root, "Assets");
        Directory.CreateDirectory(assets);
        foreach (bool newer in new[] { false, true })
        {
            string json = Path.Combine(assets, newer ? "arm43.json" : "arm42.json");
            Export(rig, root, json, newer);
            string original = File.ReadAllText(json);
            using var doc = JsonDocument.Parse(original);
            Require(Has(doc.RootElement, newer ? "constraints" : "ik"), "约束版本");
            Reject(() => Export(rig, root, json), "覆盖现有 JSON");
            Require(File.ReadAllText(json) == original, "现有文件未改变");
            var round = Import(root, json, out _);
            string asset = Path.ChangeExtension(json, ".cgrig2d");
            round.Save(asset, false);
            using var input = File.OpenRead(asset);
            var loaded = Rig2D.Read(input);
            Require(loaded.Ik.Count == 2 && !loaded.Ik[0].BendPositive && loaded.Ik[1].Bones.Length == 1, "单双骨 IK");
            Require(loaded.Slots[0].Mesh!.Vertices.Any(v => v.Weights.Count == 2) &&
                    loaded.Slots[1].Mesh!.Vertices.All(v => v.Weights.Count == 1), "权重");
            Require(loaded.Slots[0].Color == "#AABBCC" && loaded.Slots[2].Width == 12 &&
                    loaded.Slots[2].Rotation == 32 && loaded.Slots.All(s => File.Exists(Path.Combine(root, s.Texture))), "PNG 与插槽");
            Require(loaded.Clips[1].Duration == 2 && loaded.Clips[1].Sample("hand", 0).Rotation == 12, "末帧");
            foreach (float time in new[] { 0, .125f, .35f, .5f, .8f, 1 })
            {
                static Vector2[] Points(Rig2D data, float t) => data.Slots[0].Mesh!.Deform(data, data.Pose(data.Clips[0], t));
                Require(Points(rig, time).Zip(Points(loaded, time)).All(p => Vector2.Distance(p.First, p.Second) < .001f), "蒙皮变形与循环");
            }
            string unsafePath = Path.Combine(assets, "unsafe.json");
            File.WriteAllText(unsafePath, original.Replace("./" + Path.GetFileNameWithoutExtension(json) + ".images/", "../../"));
            Reject(() => Import(root, unsafePath, out _), "图片目录越界");
            File.WriteAllText(unsafePath, original.Replace("\"path\":\"tex0001\"", "\"path\":\"CON\""));
            Reject(() => Import(root, unsafePath, out _), "设备名");
        }

        string split = Path.Combine(assets, "split.json");
        File.WriteAllText(split, """
        {"skeleton":{"spine":"4.3.26"},"bones":[{"name":"base"}],
         "animations":{"move":{"bones":{"base":{
          "rotate":[{"value":-10},{"time":1,"value":10}],
          "translatex":[{"value":10,"curve":[0.2,10,0.8,30]},{"time":1,"value":30}],
          "translatey":[{"time":0.5,"value":7}],
          "scale":[{},{"time":1,"x":2,"y":0.5}]}}}}}
        """);
        var clip = Import(root, split, out var warnings).Clips[0];
        var mid = clip.Sample("base", .5f);
        Require(warnings.Length > 0 && Math.Abs(mid.X - 20) < .01f && mid.Y == 7 && mid.Rotation == 0 &&
                mid.ScaleX == 1.5f && mid.ScaleY == .75f && clip.Sample("base", .4f).Y == 0, "独立贝塞尔、分轴、延迟首帧");
        // A hand-authored interchange file also catches matching mistakes in
        // our reader and writer. Use a sibling PNG directory and nested JSON.
        string nested = Directory.CreateDirectory(Path.Combine(assets, "export")).FullName;
        string sample = Path.Combine(nested, "input.json");
        File.WriteAllText(sample, """
        {"skeleton":{"spine":"4.2.40","images":"../arm42.images/"},
         "bones":[{"name":"base"},{"name":"tip","parent":"base","x":10}],
         "slots":[{"name":"a","bone":"tip","attachment":"body","color":"ffaa80ff"},
                  {"name":"b","bone":"base","attachment":"tex0002"}],
         "skins":[{"name":"default","attachments":{
          "a":{"body":{"type":"mesh","path":"tex0001","uvs":[0,0,1,0,1,1],"triangles":[0,1,2],
            "vertices":[1,0,0,1,1, 2,0,5,1,0.5,1,-5,1,0.5, 1,1,0,0,1],"hull":3}},
          "b":{"tex0002":{"x":3,"scaleX":-0.5,"width":40,"height":20}}}}],
         "animations":{"idle":{"bones":{"tip":{"rotate":[{"value":20},{"time":1,"value":40}]}}}}}
        """);
        var imported = Import(root, sample, out _);
        var bind = imported.Pose(null, 0);
        Require(imported.Slots[0].Mesh!.Deform(imported, bind)[1] == new Vector2(5, 1)
                && imported.Slots[1].Mesh!.Deform(imported, bind)[0] == new Vector2(13, 10)
                && imported.Clips[0].Sample("tip", .5f).Rotation == 30, "4.2 相对路径、镜像与局部权重");
        Export(imported, root, Path.Combine(assets, "copy.json"));
        Require(File.ReadAllBytes(Path.Combine(assets, "copy.images", "tex0001.png")).SequenceEqual(
            File.ReadAllBytes(Path.Combine(assets, "arm42.images", "tex0001.png"))), "PNG 原样复制");
        Reject(() => Export(rig, root, Path.Combine(root, "escape.json")), "导出越界");
    }
}
