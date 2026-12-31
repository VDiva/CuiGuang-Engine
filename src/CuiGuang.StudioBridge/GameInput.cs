using System.Numerics;
using System.Text;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

// A mouse press and release may arrive in the same pipe batch, before the
// simulation has taken a sample. Keep presses for one tick like NativeWindow.
internal sealed class GameInput
{
    readonly HashSet<string> held = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> pressed = new(StringComparer.OrdinalIgnoreCase);
    readonly StringBuilder text = new();
    Vector2 wheel, movement;
    bool wasLocked;

    public void Key(string key, bool down)
    {
        if (down)
        {
            if (held.Add(key)) pressed.Add(key);
        }
        else held.Remove(key);
    }

    public void Commit(string value) => text.Append(value);
    public void Scroll(Vector2 delta) => wheel += delta;
    public void Move(Vector2 delta) => movement += delta;

    public void Clear()
    {
        held.Clear();
        pressed.Clear();
        text.Clear();
        wheel = movement = default;
        wasLocked = false;
    }

    public void Sample(int width, int height, bool locked)
    {
        pressed.UnionWith(held);
        if (pressed.Contains("Return")) pressed.Add("Enter");
        var mouse = locked ? new Vector2(width / 2, height / 2) : Input.MousePosition;
        Input.PointerScrolled(wheel);
        Input.Sample(pressed, mouse);
        // Do not treat a warp to/from the viewport centre as user input.
        if (locked || wasLocked) Input.AddMouseDelta((locked ? movement : default) - Input.MouseDelta);
        wasLocked = locked;
        UiInput.TextInput = text.ToString();
        pressed.Clear();
        text.Clear();
        wheel = movement = default;
    }
}
