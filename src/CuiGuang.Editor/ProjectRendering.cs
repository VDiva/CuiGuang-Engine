using System.IO;
using System.Windows.Controls;
using CuiGuang.Core;

namespace CuiGuang.Editor;

internal static class ProjectRendering
{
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
