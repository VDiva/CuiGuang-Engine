using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.PlayKit;

/// <summary>Follow the actual maze with game input, including trigger and collision handling.</summary>
public static class ExpeditionChecks
{
    public static void CampaignRoute(Campaign campaign, int hz)
    {
        var state = new ProgressState();
        foreach (var chapter in campaign.Levels)
        {
            using var game = new Expedition(chapter, chapter.Assemble(), state);
            var plan = game.Map!;
            game.Game.Start();
            var input = new HashSet<string> { "E" };
            void Frame(string? direction)
            {
                if (direction != null) input.Add(direction);
                game.Step(1f / hz, input);
                if (direction != null) input.Remove(direction);
            }
            void Require(bool valid)
            {
                if (!valid) throw new InvalidOperationException($"{chapter.Name} · {hz} Hz · 通关失败，房间 {game.Room}");
            }
            foreach (int target in new[] { plan.Key, plan.End })
            {
                var route = game.Route();
                Require(route.Length > 1 && route[^1] == target);
                foreach (int n in route.Skip(1))
                {
                    for (int step = 0; step < hz * 2 && !game.Finished; step++)
                    {
                        Vector3 d = plan.At(n) - game.Hero!.WorldPosition;
                        if (Math.Max(Math.Abs(d.X), Math.Abs(d.Z)) < .125f) break;
                        Frame(Math.Abs(d.X) > Math.Abs(d.Z) ? (d.X > 0 ? "D" : "A") : (d.Z > 0 ? "S" : "W"));
                    }
                    Require(game.Room == n);
                }
            }
            for (int i = 0; i < hz * 3 && !game.Finished; i++) Frame(null);
            Require(game.Finished && game.Room == plan.End && game.Open && game.BossHealth == 0 && state.Deaths == 0);
        }
    }

    public static void Run()
    {
        var chapter = Chapter.Generate(2, 0, 4, 4);
        var plan = chapter.Plan!;
        var state = new ProgressState();
        using var game = new Expedition(chapter, chapter.Assemble(), state);
        game.Game.Start();
        HashSet<string> held = [];
        void Check(bool ok, string reason)
        {
            if (!ok)
                throw new InvalidOperationException($"关卡测试失败 · {reason} · 房间 {game.Room} · 位置 {game.Hero!.WorldPosition}");
        }
        void Frame(string? direction = null, bool attack = false)
        {
            held.Clear();
            if (direction != null) held.Add(direction);
            if (attack) held.Add("E");
            game.Step(Time.fixedDeltaTime, held);
        }

        // The bobbing key must never trip its own door by touching the floor.
        for (int i = 0; i < 720; i++)
        {
            Frame();
            Check(!game.Open && game.Game.Score == 0, $"原地等待第 {i+1} 帧门提前开启");
        }
        game.Teleport(plan.Camp);
        Check(game.Room == 0, "未激活营地禁止传送");
        game.Destination = plan.End;
        Check(game.Route().Length == 0, "未开锁时不可规划至出口");

        void Walk(int goal)
        {
            game.Destination = goal;
            var path = game.Route();
            Check(path.Length > 0 && path[^1] == goal, $"找不到到达 {goal} 的路线");
            foreach (int next in path.Skip(1))
            {
                var target = plan.At(next);
                for (int frame = 0; frame < 90; frame++)
                {
                    Vector3 d = target - game.Hero!.WorldPosition;
                    if (game.Finished || (Math.Abs(d.X) < .085f && Math.Abs(d.Z) < .085f)) break;
                    string key = Math.Abs(d.X) > Math.Abs(d.Z) ? d.X > 0 ? "D" : "A" : d.Z > 0 ? "S" : "W";
                    Frame(key, attack: true);
                }
                Check(game.Room == next, $"走向 {next} 受阻");
            }
        }

        Walk(plan.Key);
        Check(game.Open && game.Game.Score == 1 && !game.Find("星钥").Enabled, "拾取星钥并开启星门");
        Walk(plan.Camp);
        Check(game.Beacons.Contains(plan.Camp), "营地未激活");
        Walk(plan.Trap);
        Check(state.Health < 5, "陷阱伤害");
        for (int i = 0; i < 480 && state.Deaths == 0; i++) Frame();
        Check(state.Deaths == 1 && state.Health == 5 && game.Room == plan.Camp && game.Open, "死亡后在营地复活并保留门状态");
        game.Teleport(0);
        Check(game.Room == 0, "返回入口");
        game.Teleport(plan.Camp);
        Check(game.Room == plan.Camp && game.Hero!.Get<RigidBodyComponent>()!.Velocity == Vector3.Zero, "营地传送清除速度");
        Walk(plan.Chest);
        Check(state.Treasure == 1 && !game.Find("宝箱").Enabled, "宝箱奖励");
        Walk(plan.End);
        for (int i = 0; i < 150 && !game.Finished; i++) Frame(attack: true);
        Check(game.Finished && game.BossHealth == 0 && !game.Find("镇守者").Enabled, "击败镇守者并抵达传送阵");
        Check(state.Treasure == 1 && state.Deaths == 1 && game.Game.Score == 1, "胜利时奖励和死亡次数");
    }
}
