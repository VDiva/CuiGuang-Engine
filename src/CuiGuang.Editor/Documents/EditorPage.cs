using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

internal sealed class EditorPage(FrameworkElement content, Func<bool> dirty, Action<string> save,
    Action? dispose = null, Action? undo = null, Action? redo = null) : IDisposable
{
    public FrameworkElement Content { get; } = content;
    public bool Dirty() => dirty();
    public void Save(string resolvedPath) => save(resolvedPath);
    public Action? Undo { get; } = undo;
    public Action? Redo { get; } = redo;
    public Action<int>? GoToLine { get; init; }
    public bool ReadOnly { get; init; }
    public void Dispose() => dispose?.Invoke();
}
