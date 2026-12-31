using System.Security.Cryptography;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.Runtime;

/// <summary>One sample per simulation step. Buttons are HUD indices in the original binding order.</summary>
public sealed record TapeFrame(float Delta, string[] Keys, float X, float Y, int[] Buttons)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public GamepadState[]? Gamepads { get; init; }
    public void Apply(Action<int>? click = null)
    {
        foreach (var button in Buttons) click?.Invoke(button);
        Input.Sample(Keys, new(X,Y),Gamepads);
    }
}

public sealed class InputTape
{
    public const int Limit = 216000;
    public int Version { get; init; } = 1;
    public string Name { get; init; } = "";
    public string SceneId { get; init; } = "";
    public List<TapeFrame> Frames { get; init; } = [];
    public static string Fingerprint(Scene scene)
    {
        using var digest = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null,digest,CryptoStreamMode.Write);
        SceneFile.Write(scene,stream);
        stream.FlushFinalBlock();
        return Convert.ToHexString(digest.Hash!);
    }
    public static InputTape Begin(Scene scene) => new() { Name=scene.Name, SceneId=Fingerprint(scene) };
    public void Capture(float delta, IEnumerable<int> clicks)
    {
        if (Frames.Count >= Limit) throw new InvalidOperationException("录制达到 216000 帧上限");
        var mouse = Input.MousePosition;
        Frames.Add(new(delta,Input.PressedKeys(),mouse.X,mouse.Y,clicks.ToArray()) { Gamepads=Input.CaptureGamepads() });
    }

    public void Save(string path)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = File.Create(temp))
            {
                JsonSerializer.Serialize(file,this);
                if (file.Length > 64L*1024*1024) throw new InvalidDataException("回放文件超过 64 MiB");
            }
            File.Move(temp,path,true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public static InputTape Load(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 64L*1024*1024) throw new InvalidDataException("回放文件超过 64 MiB");
        var tape = JsonSerializer.Deserialize<InputTape>(file);
        if (tape is not {Version:1, Name.Length:>0, SceneId.Length:64, Frames.Count:>0 and <=Limit} ||
            tape.Frames.Any(f => f is not {Delta:>=0 and <=1, Keys.Length:<=256, Buttons.Length:<=128} ||
                !float.IsFinite(f.X) || !float.IsFinite(f.Y) ||
                f.Gamepads is {} pads && (pads.Length>4 || pads.Any(p=>(uint)p.Slot>=4) ||
                    pads.Select(p=>p.Slot).Distinct().Count()!=pads.Length) ||
                f.Keys.Any(k=>string.IsNullOrEmpty(k) || k.Length>64) || f.Buttons.Any(x=>x<0)))
            throw new InvalidDataException("输入回放格式无效");
        return tape;
    }
}
