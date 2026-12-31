using CuiGuang.Core.Audio;
using CuiGuang.Gameplay;

namespace CuiGuang.Core;

/// <summary>Comma-separated alternatives, e.g. E,LeftShift+F,JoystickButton2. An empty touch label hides the button.</summary>
public sealed record InputAction(string Name, string Keys, string Touch = "");

public sealed record InputProfile
{
    public bool VirtualStick { get; init; } = true;
    public InputAction[] Actions { get; init; } = [];

    public static InputAction[] Defaults() =>
    [
        new("MoveLeft", "A,LeftArrow"), new("MoveRight", "D,RightArrow"),
        new("MoveForward", "W,UpArrow"), new("MoveBack", "S,DownArrow"),
        new("Jump", "Space,JoystickButton0", "跳"),
        new("Fire1", "Mouse0,LeftControl,JoystickButton2,JoystickButton15"),
        new("Fire2", "Mouse1,LeftAlt,JoystickButton3,JoystickButton14"),
        new("Submit", "Return,Space,JoystickButton0"), new("Cancel", "Escape,JoystickButton1")
    ];

    public InputAction[] Resolve()
    {
        if (Actions == null || Actions.Length > 128)
            throw new InvalidDataException("输入方案最多支持 128 项动作。");
        var resolved = Defaults().ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Actions)
        {
            if (entry == null || !ValidName(entry.Name) || !seen.Add(entry.Name) ||
                entry.Touch == null || entry.Touch.Length > 8 || entry.Touch.Any(char.IsControl))
                throw new InvalidDataException("请填写唯一的动作名，动作名不能含空格，触屏文字限 8 字符。");
            ActionBinding.Validate(entry.Keys);
            resolved[entry.Name] = entry;
        }
        if (resolved.Values.Count(a => !string.IsNullOrWhiteSpace(a.Touch)) > 12)
            throw new InvalidDataException("触屏按钮最多显示 12 个，请清空多余按钮的触屏文字。");
        return resolved.Values.ToArray();
    }

    internal static bool ValidName(string? name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 64 &&
        !name.Any(c => char.IsControl(c) || char.IsWhiteSpace(c));

    public bool Equals(InputProfile? other) => other != null && VirtualStick == other.VirtualStick &&
        Actions.SequenceEqual(other.Actions);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(VirtualStick);
        foreach (var entry in Actions) hash.Add(entry);
        return hash.ToHashCode();
    }
}

public sealed record AudioMix(float Master = 1, float Music = .8f, float Effects = 1, float Voice = 1)
{
    internal void Validate()
    {
        static bool Valid(float value) => value is >= 0 and <= 1;
        if (!Valid(Master) || !Valid(Music) || !Valid(Effects) || !Valid(Voice))
            throw new InvalidDataException("主音量、音乐、音效、语音音量均应在 0 到 1 之间。");
    }

    public float Gain(AudioBus bus) => Master * (bus switch
    {
        AudioBus.Master => 1, AudioBus.Music => Music, AudioBus.Voice => Voice, _ => Effects
    });
}

public sealed partial class PlaySession
{
    string saveDirectory = "";
    /// <summary>Default game-specific save location after Start. Test and replay hosts may supply a private directory.</summary>
    public string SaveDirectory
    {
        get => saveDirectory;
        init => saveDirectory = Path.GetFullPath(value);
    }
    public AudioMix Mixer { get; private set; } = new();
    internal ActionBindings? Controls { get; private set; }

    public void SetAudioMix(AudioMix mix)
    {
        ArgumentNullException.ThrowIfNull(mix);
        mix.Validate();
        Mixer = mix;
    }

    void LoadPlayerOptions(string? projectRoot)
    {
        // Use the published app ID across updates. Without one, isolate unrelated projects by directory.
        string id = Settings.ApplicationIdentifier;
        if (id.Length == 0 && !OperatingSystem.IsBrowser())
        {
            var identity = projectRoot == null ? Scene.Name : Path.GetFullPath(projectRoot);
            id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity)))[..24];
        }
        if (saveDirectory.Length == 0)
            saveDirectory = OperatingSystem.IsBrowser() ? "/saves" :
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CuiGuang", "Games", id, "Saves");
        Mixer = Settings.AudioMix;
        Controls = new(Settings.Input, Path.Combine(SaveDirectory, "Controls"));
    }
}

/// <summary>Compiled once when a project is loaded or a player changes a binding.</summary>
internal sealed class ActionBinding
{
    readonly record struct Chord(string[] Keys, bool Hold, bool Double);
    readonly Chord[] chords;
    readonly double[] since, lastTap;
    readonly bool[] doubleActive;
    readonly string touch;
    public string Keys { get; }
    public bool Pressed, Down, Up;

    internal ActionBinding(string name, string keys)
    {
        Keys = keys;
        touch = "$touch/" + name;
        chords = Compile(keys);
        since = Enumerable.Repeat(double.NegativeInfinity, chords.Length).ToArray();
        lastTap = (double[])since.Clone();
        doubleActive = new bool[chords.Length];
    }

    internal static void Validate(string keys) => Compile(keys);

    static Chord[] Compile(string keys)
    {
        if (keys == null || keys.Length > 512) throw new InvalidDataException("每项动作最多可填 512 字符。");
        if (keys.Length == 0) return [];
        return keys.Split(',', StringSplitOptions.TrimEntries).Select(raw =>
        {
            bool hold = raw.StartsWith("hold:", StringComparison.OrdinalIgnoreCase);
            bool twice = raw.StartsWith("double:", StringComparison.OrdinalIgnoreCase);
            var part = hold ? raw[5..] : twice ? raw[7..] : raw;
            var buttons = part.Split('+', StringSplitOptions.TrimEntries);
            if (buttons.Length > 4) throw new InvalidDataException("组合键最多使用四个按键。");
            return new Chord(buttons.Select(Input.PhysicalName).ToArray(), hold, twice);
        }).ToArray();
    }

    internal void Update(double now)
    {
        bool next = Input.GetKey(touch);
        for (int i = 0; i < chords.Length; i++)
        {
            var chord = chords[i];
            bool active = true;
            foreach (var key in chord.Keys) if (!Input.GetKey(key)) { active = false; break; }
            if (!active)
            {
                since[i] = double.NegativeInfinity;
                doubleActive[i] = false;
                continue;
            }
            if (double.IsNegativeInfinity(since[i]))
            {
                since[i] = now;
                doubleActive[i] = now - lastTap[i] < .32;
                lastTap[i] = doubleActive[i] ? double.NegativeInfinity : now;
            }
            next |= chord.Hold ? now - since[i] >= .45 : !chord.Double || doubleActive[i];
        }
        Down = !Pressed && next;
        Up = Pressed && !next;
        Pressed = next;
    }
}

internal sealed class ActionBindings
{
    readonly Dictionary<string, ActionBinding> actions = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> project;
    readonly SaveSlots<Dictionary<string,string>> saves;
    Dictionary<string, string> overrides = new(StringComparer.OrdinalIgnoreCase);
    public ActionBinding? Find(string name) => actions.GetValueOrDefault(name);

    public ActionBindings(InputProfile profile, string directory)
    {
        project = profile.Resolve().ToDictionary(a => a.Name, a => a.Keys, StringComparer.OrdinalIgnoreCase);
        saves = new(directory, count: 1, validate: Valid);
        try
        {
            if (saves.TryLoad(1, out var saved, out _)) overrides = new(saved, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.Log("读取改键设置失败，使用项目默认值。" + ex.Message);
        }
        foreach (var (name, keys) in project) actions[name] = new(name, keys);
        foreach (var (name, keys) in overrides) actions[name] = new(name, keys);
    }

    static bool Valid(Dictionary<string,string> values)
    {
        if (values.Count > 256 || values.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != values.Count) return false;
        try
        {
            foreach (var (name, keys) in values)
            {
                if (!InputProfile.ValidName(name)) return false;
                ActionBinding.Validate(keys);
            }
            return true;
        }
        catch (InvalidDataException) { return false; }
    }

    public void Bind(string name, string? keys, bool save)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (save && !InputProfile.ValidName(name)) throw new ArgumentException("动作名无效。", nameof(name));
        string? value = keys ?? project.GetValueOrDefault(name);
        ActionBinding? binding = value == null ? null : new(name, value);
        if (save)
        {
            var next = new Dictionary<string,string>(overrides, StringComparer.OrdinalIgnoreCase);
            if (keys == null) next.Remove(name);
            else next[name] = keys;
            saves.Save(1, next);
            overrides = next;
        }
        if (binding == null) actions.Remove(name);
        else
        {
            binding.Update(Time.unscaledTime);
            actions[name] = binding;
        }
    }

    public void Sample()
    {
        foreach (var binding in actions.Values) binding.Update(Time.unscaledTime);
    }
}
