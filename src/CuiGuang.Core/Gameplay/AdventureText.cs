namespace CuiGuang.Gameplay;

sealed partial class AdventureRun
{
    static TextCatalog BuildText()
    {
        var texts = new TextCatalog("zh", new Dictionary<string, string>
        {
            ["status"] = "守灯人    生命 {0}    攻击 {1}    药茶 ×{2}    {3}    剑气 {4:0.0}s    增益 {5}s",
            ["sword"] = "已佩剑", ["unarmed"] = "未佩剑",
            ["controls"] = "WASD 移动    E 交谈    J 按住攻击    K 装卸剑    H 喝药茶\nO 切换存档 {0}/3    U 保存    I 读取    B 读自动档    L English",
            ["begin"] = "走到金袍提灯翁身边，按 E 交谈",
            ["offer"] = "提灯翁    帮我找回三枚灯芯，击败赤面兽，好吗？",
            ["yes"] = "Y 好", ["no"] = "N 稍后", ["ok"] = "E 结束对话",
            ["later"] = "提灯翁    待你准备好了，再来找我。",
            ["reward"] = "提灯翁    长明灯已亮，收下这顶长明冠和两杯药茶吧！",
            ["accepted"] = "按 K 佩剑，靠近赤面兽后按住 J 攻击",
            ["hint"] = "拾取金色灯芯可提升攻击力，持续 7 秒",
            ["active"] = "灯芯 {0}/3    赤面兽 {1}/92  ·  {2}    拾取灯芯可增强攻击",
            ["Patrol"] = "巡逻", ["Chase"] = "追击", ["Attack"] = "攻击", ["fallen"] = "已击败",
            ["ready"] = "回到金袍提灯翁身边，按 E 领取奖励",
            ["won"] = "长明灯重燃    已获长明冠和药茶 ×2    R 再玩一次",
            ["dead"] = "灯火熄灭    R 重新开始    I 读取存档",
            ["healed"] = "喝下药茶，恢复生命", ["noHeal"] = "生命已满或药茶不足", ["full"] = "背包空间不足",
            ["saved"] = "进度已保存", ["loaded"] = "进度已读取", ["backup"] = "已从备份恢复",
            ["empty"] = "此槽位没有可用存档", ["error"] = "无法读写存档，详情见控制台"
        });
        texts.Set("en", new Dictionary<string, string>
        {
            ["status"] = "Keeper    HP {0}    ATK {1}    Tea ×{2}    {3}    Slash {4:0.0}s    Buff {5}s",
            ["sword"] = "Sword", ["unarmed"] = "Unarmed",
            ["controls"] = "WASD Move    E Talk    Hold J Attack    K Equip / remove    H Drink tea\nO Slot {0}/3    U Save    I Load    B Checkpoint    L 中文",
            ["begin"] = "Stand by the keeper in gold and press E to talk",
            ["offer"] = "Keeper    Will you gather three sparks and defeat the red beast?",
            ["yes"] = "Y Yes", ["no"] = "N Later", ["ok"] = "E Leave",
            ["later"] = "Keeper    Come back when you are ready.",
            ["reward"] = "Keeper    The flame lives! Take this crown and two cups of tea.",
            ["accepted"] = "K equips the sword. Hold J near the beast to strike.",
            ["hint"] = "Each golden spark boosts attack for 7 seconds.",
            ["active"] = "Sparks {0}/3    Beast {1}/92  ·  {2}    Sparks raise attack",
            ["Patrol"] = "Patrolling", ["Chase"] = "Chasing", ["Attack"] = "Attacking", ["fallen"] = "Defeated",
            ["ready"] = "Return to the keeper in gold and press E to claim your reward",
            ["won"] = "Flame restored    Crown and tea ×2 received    R Play again",
            ["dead"] = "Flame lost    R Restart    I Load",
            ["healed"] = "Tea restored health", ["noHeal"] = "Full health or no tea left", ["full"] = "Bag full",
            ["saved"] = "Progress saved", ["loaded"] = "Progress loaded", ["backup"] = "Restored backup",
            ["empty"] = "No valid save in this slot", ["error"] = "Save error. Check the console."
        });
        return texts;
    }

    void UpdateText()
    {
        var player = progress.Player;
        hud[0].Text = text.Format("status", player.Health, player.Attack, progress.Bag.Count("tea"),
            text[blade.Enabled ? "sword" : "unarmed"], player.Cooldown(Slash.Id), MathF.Ceiling(player.BuffTime("spark")));
        hud[1].Text = dialogue.Current != null
            ? text[dialogue.Current.TextKey] + "    " + string.Join("    ", dialogue.Choices.Select(o => text[o.TextKey]))
            : displayTime > 0 ? text[notice]
            : !player.Alive ? text["dead"]
            : progress.Mission.Stage switch
            {
                QuestStage.Offered => text["begin"],
                QuestStage.Active => text.Format("active", progress.Mission.Progress("shard"), progress.Enemy.Health,
                    text[progress.Enemy.Alive ? progress.Brain.Mode.ToString() : "fallen"]),
                QuestStage.Ready => text["ready"],
                _ => text["won"]
            };
        hud[2].Text = text.Format("controls", slot);
    }
}
