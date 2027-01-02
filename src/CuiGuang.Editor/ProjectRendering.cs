using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using CuiGuang.Rendering;

namespace CuiGuang.Editor;

internal static class ProjectRendering
{
    // For exact, synchronous snapshots only. Interactive viewports still poll
    // TryReadLatest against a non-blocking bitmap lock.
    internal static unsafe void RenderSnapshot(Renderer device, Scene scene, RenderFrame frame, WriteableBitmap target)
    {
        if (target.PixelWidth != frame.Width || target.PixelHeight != frame.Height || target.Format != PixelFormats.Bgra32)
            throw new ArgumentException("Expected a matching BGRA32 target.", nameof(target));
        target.Lock();
        try
        {
            int stride = target.BackBufferStride;
            var pixels = new Span<byte>(target.BackBuffer.ToPointer(), checked(stride * target.PixelHeight));
            device.RenderInto(scene, frame, pixels, stride);
            target.AddDirtyRect(new Int32Rect(0, 0, frame.Width, frame.Height));
        }
        finally { target.Unlock(); }
    }

    internal static ComboBox PresetPicker(RenderPipelinePreset preset) => new()
    {
        ItemsSource = new[] { "内置渲染管线", "URP 通用渲染管线", "HDRP 高清渲染管线", "二次元渲染管线" },
        SelectedIndex = (int)preset
    };

    // Both editors refresh on project and settings changes. A malformed Player.json
    // must leave the viewport usable so the user can repair it in project settings.
    internal static ProjectSettings? LoadSettings(string? root)
    {
        if (string.IsNullOrEmpty(root)) return null;
        try { return ProjectSettings.Load(root); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            CuiGuang.Debug.Log("无法读取项目设置，使用默认渲染管线和物理层。 " + ex.Message);
            return null;
        }
    }
}
