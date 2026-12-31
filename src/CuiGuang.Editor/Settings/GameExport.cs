using System.IO;
using CuiGuang.Core;
using CuiGuang.Updates;

namespace CuiGuang.Editor;

internal static class GameExport
{
    // Building must neither replace the live script library nor opt the project into hot reload.
    public static Task<string> BuildAsync(string folder, Scene snapshot, string? root, string[] sources,
        Action<GameCompiler.Issue[]> diagnostics) => Task.Run(async () =>
    {
        var scripts = Compile(snapshot,sources,diagnostics);
        return GameBuilder.WriteGame(folder, snapshot, await GameBuilder.FindPlayer(), scripts, root);
    });

    public static Task<PublishedUpdate> ExportDeltaAsync(string folder, Scene snapshot, string root, string[] sources,
        Action<GameCompiler.Issue[]> diagnostics, string baseline) => Task.Run(() =>
    {
        var destination = GameBuilder.PrepareOutput(folder,snapshot,root);
        var scripts = Compile(snapshot,sources,diagnostics);
        return UpdatePublisher.PublishDelta(root,destination,baseline,snapshot,scripts);
    });

    static byte[]? Compile(Scene snapshot,string[] sources,Action<GameCompiler.Issue[]> diagnostics)
    {
        var result = GameCompiler.Compile(sources,forExport:true);
        if (result.Issues.Length != 0) diagnostics(result.Issues);
        if (sources.Length > 0 && result.Assembly == null)
            throw new InvalidDataException("脚本编译失败，请检查控制台。\n" + result.Issues.FirstOrDefault()?.Message);
        using var compiled = result.Assembly == null ? null : new ScriptLibrary(result.Assembly);
        var missing = snapshot.Objects.SelectMany(o => o.Components.OfType<ScriptComponent>())
            .Where(c => c.Enabled && compiled?.Has(c.ClassName) != true)
            .Select(c => c.ClassName).Distinct().ToArray();
        if (missing.Length > 0)
            throw new InvalidDataException("请打开对应项目并检查脚本  ·  " + string.Join("、", missing));
        return result.Assembly;
    }
}
