using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Gameplay;

/// <summary>Creates a self-contained original adventure scene for the editor and player.</summary>
public static class AdventureDemo
{
    public static void Register() => ComponentRegistry.Register<AdventureComponent>("adventure");

    internal const string Hero = "巡夜人", Guardian = "赤面兽", Keeper = "提灯翁", Blade = "青霜剑", Crown = "长明冠";
    internal const int FlashCount = 4;
    internal static string Shard(int i) => $"灯芯 · {i + 1}";
    internal static string Flash(int i) => $"剑影 · {i + 1}";
    internal static readonly Vector3[] Patrol = [new(-3, 0, -1.8f), new(3, 0, -1.8f)];

    public static Scene Create()
    {
        Register();
        var scene = World.Create(false);
        scene.Name = "守灯人";
        scene.Objects.RemoveAt(2);
        var camera = scene.Objects[0];
        camera.Position = new(0, 9.5f, 9.2f);
        camera.Rotation = new(-46, 0, 0);
        var sun = scene.Objects[1];
        sun.Rotation = new(42, -34, 0);
        sun.Add(new EnvironmentComponent { Bloom = 1.05f, Ambient = 1.12f, Saturation = 1.12f, FogDensity = .35f });

        var cube = World.Primitive("立方体").Meshes[0];
        var ball = World.Primitive("球体").Meshes[0];
        GameObject Group(string name, Vector3 point = default, GameObject? parent = null)
        {
            var node = new GameObject(name) { Parent = parent, Position = point };
            scene.Objects.Add(node);
            return node;
        }
        GameObject Part(GameObject group, string name, Vector3 position, Vector3 size, uint color,
            bool sphere = false, float emission = 0, float tilt = 0)
        {
            var o = Group(name, position, group);
            o.Source = sphere ? "球体" : "立方体";
            o.Meshes.Add(sphere ? ball : cube);
            o.Tint = new((color >> 16) / 255f, ((color >> 8) & 255) / 255f, (color & 255) / 255f, 1);
            o.Scale = size;
            o.Rotation = new(0, 0, tilt);
            if (emission > 0) o.MaterialSlots[0] = new MaterialSlot { Emission = emission };
            return o;
        }

        const uint Ink = 0x17263D, Brass = 0xDA8F37, Flame = 0xFFB62F, Ice = 0x4DF6EC;
        var floor = Group("星台");
        Part(floor, "玄岩", new(0, -.46f, 0), new(12.6f, .73f, 8.6f), Ink);
        Part(floor, "嵌金", new(0, -.09f, 0), new(12.26f, .11f, 8.26f), Brass);
        for (int z = -4; z < 4; z++)
            for (int x = -6; x < 6; x++)
                Part(floor, "青砖", new(x + .5f, -.046f, z + .5f), new(.985f, .09f, .985f),
                    (x + z) % 2 == 0 ? 0x263F53u : 0x2D4C61u);
        for (int i = 0; i < 36; i++)
        {
            float a = MathF.Tau * i / 36;
            Part(floor, "星轨", new(MathF.Sin(a) * 1.72f, .01f, MathF.Cos(a) * 1.72f),
                new(i % 3 == 0 ? .23f : .095f, .018f, .055f), Brass).Rotation = new(0, a / GameObject.Rad, 0);
        }

        // The front rail stays low to keep both characters visible from the fixed camera.
        foreach (int side in new[] { -1, 1 })
        {
            Part(floor, "护栏", new(5.9f * side, .16f, 0), new(.16f, .23f, 8), Ink);
            Part(floor, "护栏", new(0, .16f, 3.9f * side), new(12, .23f, .16f), Ink);
            foreach (float z in new[] { -3.87f, 0, 3.87f })
            {
                var lamp = Group("宫灯", new(side * 5.86f, 0, z), floor);
                Part(lamp, "灯座", new(0, .27f, 0), new(.42f, .54f, .42f), 0x943426);
                Part(lamp, "灯盏", new(0, .74f, 0), new(.38f, .44f, .38f), Flame, emission: 2);
                Part(lamp, "灯檐", new(0, 1, 0), new(.61f, .11f, .61f), Ink);
                Part(lamp, "宝顶", new(0, 1.13f, 0), new(.19f), Brass, true);
            }
            var tree = Group("绯云树", new(5.3f * side, 0, -4.48f));
            Part(tree, "树干", new(0, 1.23f, 0), new(.27f, 2.7f, .27f), 0x572E2C, tilt: 12 * side);
            Part(tree, "枝杈", new(.25f * side, 1.6f, 0), new(.17f, 1.7f, .17f), 0x572E2C, tilt: -54 * side);
            Part(tree, "树冠", new(-.62f * side, 2.52f, 0), new(2.45f, 1.42f, 2), 0xBA3756, true);
            Part(tree, "绯云", new(.84f * side, 2.2f, 0), new(2.54f, 1.13f, 2), 0xF48473, true);
            Part(tree, "绯云", new(0, 3.1f, 0), new(2.44f, .9f, 2), 0xFC978B, true);
            Part(tree, "灯穗", new(-1.18f * side, 1.62f, 0), new(.35f, .64f, .35f), Flame, true, 1.6f);
            Part(floor, "山门", new(side * 2.4f, 1.18f, -4), new(.25f, 2.36f, .25f), 0xAB3928);
            Part(floor, "铜套", new(side * 2.4f, .35f, -4), new(.36f, .7f, .36f), Brass);
        }
        Part(floor, "门楣", new(0, 2.24f, -4), new(5.8f, .32f, .34f), 0xAB3928);
        Part(floor, "金檐", new(0, 2.44f, -4), new(6.38f, .1f, .93f), Brass);
        Part(floor, "黛瓦", new(0, 2.58f, -4), new(6.12f, .19f, .83f), Ink);
        Part(floor, "屋脊", new(0, 2.76f, -4), new(5.56f, .2f, .4f), Ink);

        var hero = Group(Hero, new(0, 0, 2.35f));
        Part(hero, "斗篷", new(0, .44f, 0), new(.66f, .76f, .6f), 0x127CA5, true);
        Part(hero, "兜帽", new(0, .95f, 0), new(.91f, .85f, .87f), 0x32DEDE, true, .18f);
        Part(hero, "面罩", new(0, .98f, .31f), new(.72f, .43f, .3f), Ink, true);
        Part(hero, "围巾", new(0, .64f, 0), new(.77f, .17f, .72f), 0xEE593A, true);
        var blade = Group(Blade, new(.46f, .57f, .1f), hero);
        Part(blade, "剑柄", default, new(.36f, .09f, .11f), Brass);
        Part(blade, "剑身", new(0, .43f, 0), new(.105f, .84f, .1f), Ice, emission: 1.8f);
        blade.Rotation = new(0, 0, -27);
        blade.Enabled = false;
        var crown = Group(Crown, new(0, 1.44f, 0), hero);
        crown.Enabled = false;
        Part(crown, "冠冕", default, new(.52f, .12f, .42f), Flame, emission: 1);

        var keeper = Group(Keeper, new(-1.55f, 0, 2.35f));
        Part(keeper, "金袍", new(0, .5f, 0), new(.74f, 1, .64f), 0xB46526, true);
        Part(keeper, "面庞", new(0, 1.02f, 0), new(.68f), 0xF2D4A1, true);
        Part(keeper, "长须", new(0, .78f, .24f), new(.54f, .67f, .29f), 0xFFF1DF, true);
        Part(keeper, "斗笠", new(0, 1.26f, 0), new(1.17f, .24f, 1), 0xE47D25, true);
        Part(keeper, "帽顶", new(0, 1.41f, 0), new(.6f, .3f, .59f), 0xE99B35, true);
        Part(keeper, "提灯", new(-.55f, .83f, 0), new(.4f, .55f, .4f), Flame, true, 2.4f);
        keeper.Add(new PointLightComponent { Intensity = 3, Range = 2.3f, Color = new(1, .45f, .07f) });

        var guard = Group(Guardian, new(0, 0, -1.8f));
        Part(guard, "焰甲", new(0, .68f, 0), new(1.24f, 1.25f, 1.14f), 0xD13628, true);
        Part(guard, "铁面", new(0, .81f, .34f), new(1.06f, .87f, .63f), 0x371C33, true);
        foreach (int side in new[] { -1, 1 })
        {
            Part(guard, "金角", new(.46f * side, 1.29f, 0), new(.25f, .86f, .28f), Brass, tilt: -32 * side);
            Part(guard, "怒目", new(.22f * side, .97f, .63f), new(.28f, .1f, .08f), 0xFF682C, emission: 3, tilt: 26 * side);
            Part(guard, "獠牙", new(.18f * side, .54f, .59f), new(.12f, .29f, .14f), 0xF9E6B6);
            Part(hero, "眼眸", new(.14f * side, 1, .457f), new(.08f, .13f, .05f), Ice, true, 1.3f);
            Part(hero, "靴", new(.21f * side, .13f, .08f), new(.27f, .25f, .4f), Ink, true);
            Part(crown, "冠角", new(.19f * side, .12f, 0), new(.1f, .26f, .24f), Flame, emission: 1, tilt: -14 * side);
            Part(keeper, "眉眼", new(.13f * side, 1.08f, .3f), new(.07f, .08f, .06f), Ink, true);
        }
        for (int i = 0; i < 3; i++)
        {
            var shard = Group(Shard(i), new((i - 1) * 4, .57f, i == 1 ? 0 : -1));
            shard.Add(new RotateComponent { DegreesPerSecond = 75 });
            shard.Add(new BobComponent { Height = .13f, Speed = 3 });
            Part(shard, "辉光", default, new(.45f), Flame, emission: 1.95f, tilt: 45);
            Part(shard, "焰心", default, new(.23f, .98f, .23f), 0xFFE993, true, 2.3f);
            shard.Add(new PointLightComponent { Intensity = 2.7f, Range = 1.6f, Color = new(1, .5f, .07f) });
        }
        var effects = Group("剑光");
        for (int i = 0; i < FlashCount; i++)
            Part(effects, Flash(i), default, Vector3.One, 0xFFFFFF, emission: 1.8f).Enabled = false;
        var rules = new GameObject("守灯人 · 玩法");
        rules.Add(new AdventureComponent());
        rules.Add(new HudComponent { Text = "守灯人", X = 2, Y = 3, FontSize = 18, Color = "#8AFFF0" });
        rules.Add(new HudComponent { Text = "E  与提灯翁交谈", X = 2, Y = 14, FontSize = 18, Color = "#FFE2A0" });
        rules.Add(new HudComponent { Text = "WASD  移动", X = 2, Y = 85, FontSize = 16, Color = "#DBEEFF" });
        scene.Objects.Add(rules);
        return scene;
    }
}

public sealed partial class AdventureComponent : GameComponent
{
    public override Component Clone() => new AdventureComponent { Enabled = Enabled };
}
