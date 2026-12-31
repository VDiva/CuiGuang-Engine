namespace UnityEngine.Video;

/// <summary>A project video reference. The host opens the file when playback starts.</summary>
public sealed class VideoClip : Object
{
    internal VideoClip(string assetPath) => AssetPath = assetPath;
    public string AssetPath { get; }
    public string name => Path.GetFileNameWithoutExtension(AssetPath);
}
