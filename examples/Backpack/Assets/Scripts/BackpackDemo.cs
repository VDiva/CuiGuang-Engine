using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Runtime;
using System.Linq;

// Copy Assets into a project. The script host discovers IGamePlugin automatically.
public sealed class BackpackDemo : IGamePlugin
{
    public void OnLoad(Scene world) => _ = UiManager.OpenUi<BackpackWindow>();

    public void OnFrame(float dt)
    {
        if (!Input.GetKeyDown("B")) return;
        if (UiManager.IsShowUi<ItemDetails>()) UiManager.Back();
        else if (UiManager.IsShowUi<BackpackWindow>()) UiManager.HideUi<BackpackWindow>();
        else _ = UiManager.OpenUi<BackpackWindow>();
    }

    public void OnUnload()
    {
        UiManager.RemoveUi<ItemDetails>();
        UiManager.RemoveUi<BackpackWindow>();
    }
}

[UiMode(UiLayer.Normal, "Assets/Backpack.cgui")]
public sealed class BackpackWindow : UiActor
{
    string item = "";

    public override void Start()
    {
        gameObject.Get<HudComponent>()!.Clicked += () => _ = UiManager.OpenUi<ItemDetails>([item]);
    }

    public override void Open(object[] objects)
    {
        item = Resources.Load<string>("Assets/StartingItem.txt")?.Trim() ?? "未知物品";
        gameObject.Get<HudComponent>()!.Text = $"{item}      查看详情  ›";
    }

    public override void OnClose() => UiManager.HideUi<ItemDetails>();
}

[UiMode(UiLayer.Popup, "Assets/ItemDetails.prefab", Modal = true, AutoDestroyDelaySeconds = 10)]
public sealed class ItemDetails : UiActor
{
    HudComponent title = null!;

    public override void Start()
    {
        var view = gameObject.Children.Single(node => node.Name == "View");
        title = view.Children.Single(node => node.Name == "Item").Get<HudComponent>()!;
        view.Children.Single(node => node.Name == "Back").Get<HudComponent>()!.Clicked += CloseUi;
    }

    public override void Open(object[] objects) => title.Text = objects.FirstOrDefault()?.ToString() ?? "物品详情";
}
