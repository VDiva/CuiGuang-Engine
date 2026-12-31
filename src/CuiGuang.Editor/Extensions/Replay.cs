using System.IO;
using System.Windows;
using CuiGuang.Core;
using CuiGuang.Gameplay;
using CuiGuang.Runtime;
using Microsoft.Win32;

namespace CuiGuang.Editor;

partial class Studio
{
    InputTape? recording, playback, lastTape;
    int playbackIndex;
    readonly List<int> capturedClicks = [];
    DirectoryInfo? playbackFolder;
    string? playbackSaves => playbackFolder?.FullName;
    const string ReplayFilter = "淬光输入回放 (*.cgr)|*.cgr";

    async void StartTape(bool readFile, string? source = null)
    {
        if (playing) { Log("录制和回放从场景起点开始，请先停止运行"); return; }
        try
        {
            InputTape? tape = null;
            if (readFile)
            {
                var dialog = new OpenFileDialog { Filter=ReplayFilter };
                if (source == null && dialog.ShowDialog(this) != true) return;
                tape = InputTape.Load(source ?? dialog.FileName);
                if (MessageBox.Show(this,$"将执行「{tape.Name}」的 {tape.Frames.Count} 帧游戏输入。项目脚本可能写入存档或访问外部服务，请仅回放可信文件。","输入回放",
                    MessageBoxButton.OKCancel,MessageBoxImage.Information,MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            }
            if (project != null)
            {
                project.Refresh();
                if ((compilationFailed || !ProjectScripts().SequenceEqual(compiledIndex)) && !await CompileScripts()) return;
                if (playing || closingWorkspace) return;
            }
            BeginTape(tape);
        }
        catch (Exception ex) { Report(ex); }
    }

    void BeginTape(InputTape? fromFile)
    {
        if (fromFile != null && fromFile.SceneId != InputTape.Fingerprint(scene))
            throw new InvalidDataException("场景与录制时不同，请先打开原始场景");
        capturedClicks.Clear();
        playbackIndex = 0;
        if (fromFile == null) recording = InputTape.Begin(scene);
        else
        {
            playback = fromFile;
            playbackFolder = Directory.CreateTempSubdirectory("CuiGuang-Replay-");
        }
        gameSurface.ClickFilter = i =>
        {
            if (playback != null) return false;
            if (recording != null) capturedClicks.Add(i);
            return true;
        };
        TogglePlay();
        if (!playing) { EndTape(); return; }
        Log(fromFile == null ? "录制中  ·  Esc 结束，再用「扩展 → 保存上次录制」保存" : $"回放中  ·  {fromFile.Frames.Count} 帧，Esc 退出");
    }

    void EndTape()
    {
        if (recording is { Frames.Count:>0 } saved)
        {
            lastTape = saved;
            Log($"已录制 {saved.Frames.Count} 帧  ·  扩展 → 保存上次录制");
        }
        recording = playback = null;
        capturedClicks.Clear();
        gameSurface.ClickFilter = null;
        try { playbackFolder?.Delete(true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log(e.Message); }
        playbackFolder = null;
    }
    void SaveTape()
    {
        if (lastTape == null) { Log("请先录制游戏操作并按 Esc 结束"); return; }
        var dialog = new SaveFileDialog { Filter=ReplayFilter, DefaultExt=".cgr",FileName="回放.cgr" };
        if (dialog.ShowDialog(this) != true) return;
        try { lastTape.Save(dialog.FileName); Log("已保存输入回放  ·  " + dialog.FileName); }
        catch (Exception ex) { Report(ex); }
    }

    void SampleGame(ref float dt)
    {
        if (playback != null)
        {
            var frame = playback.Frames[playbackIndex++];
            frame.Apply(gameSurface.ActivateButton);
            dt = frame.Delta;
        }
        else
        {
            gameSurface.SampleInput(gameView && Window.GetWindow(gameScreen)?.IsActive == true);
            recording?.Capture(dt,capturedClicks);
            capturedClicks.Clear();
            if (recording?.Frames.Count == InputTape.Limit) EndTape();
        }
    }
}
