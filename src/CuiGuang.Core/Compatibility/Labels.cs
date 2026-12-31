namespace UnityEngine.UI
{
    // Both common label APIs use the same HUD data. Layout and font rendering
    // belong to the selected player, independent of the authoring framework.
    public class Text : Component
    {
        CuiGuang.Core.HudComponent Label => (CuiGuang.Core.HudComponent)Backing!;
        public string text { get => Label.Text; set => Label.Text = value ?? ""; }
        public int fontSize { get => (int)Label.FontSize; set => Label.FontSize = Math.Max(1, value); }
        public bool enabled { get => Label.Enabled; set => Label.Enabled = value; }
    }
}

namespace TMPro
{
    public class TMP_Text : UnityEngine.UI.Text
    {
        public new float fontSize
        {
            get => ((CuiGuang.Core.HudComponent)Backing!).FontSize;
            set => ((CuiGuang.Core.HudComponent)Backing!).FontSize = Math.Max(1, value);
        }
        public void SetText(string value) => text = value;
    }

    public sealed class TextMeshProUGUI : TMP_Text;
}
