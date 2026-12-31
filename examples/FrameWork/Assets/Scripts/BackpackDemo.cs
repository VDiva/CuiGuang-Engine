using CuiGuang;
using CuiGuang.Core;
using FrameWork;

// The script assembly discovers IGamePlugin automatically. No component needs to be attached.
public sealed class BackpackDemo : IGamePlugin
{
    public void OnLoad(Scene scene) => _ = UiManager.OpenUi<BackpackWindow>();
    public void OnFrame(float deltaTime)
    {
        if (!Input.GetKeyDown("B")) return;
        if (UiManager.IsShowUi<BackpackWindow>()) UiManager.HideUi<BackpackWindow>();
        else _ = UiManager.OpenUi<BackpackWindow>();
    }
    public void OnUnload() => UiManager.RemoveUi<BackpackWindow>();
}

[ActorInfo("Ui", "Backpack"), UiMode(Mode.Popup, AutoDestroyDelaySeconds = 10)]
public sealed class BackpackWindow : UiActor
{
    public override void Open(object[] objects)
    {
        var item = ABMrg.Load<string>("StartingItem");
        try { GetGameObject().Raw.Get<HudComponent>()!.Text = "背包    " + item.Trim() + "    [B] 收起"; }
        finally { ABMrg.ReleaseAsset<string>("StartingItem"); }
    }
}
