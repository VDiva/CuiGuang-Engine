using System.IO.Compression;
using System.Xml.Linq;
using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.StudioBridge;
using CuiGuang.Tables;

static class WorkbookChecks
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
    }

    static void ChangeCell(string workbook, string address, string value)
    {
        using var zip = ZipFile.Open(workbook, ZipArchiveMode.Update);
        var entry = zip.GetEntry("xl/worksheets/sheet1.xml")!;
        using var stream = entry.Open();
        var xml = XDocument.Load(stream);
        var ns = xml.Root!.Name.Namespace;
        xml.Descendants(ns + "c").Single(c => (string?)c.Attribute("r") == address)
            .Descendants(ns + "t").Single().Value = value;
        stream.SetLength(0);
        stream.Position = 0;
        xml.Save(stream);
    }

    internal static void Run(string temp)
    {
        var db = ProjectDatabase.Create(Path.Combine(temp, "表格自动导入"));
        string folder = Path.Combine(db.AssetRoot, "Xlsx");
        Directory.Delete(folder);
        db = ProjectDatabase.Open(db.Root);
        Check(db.At(folder) is {IsFolder:true}, "older project recreates Xlsx on open");
        string Code(string name) => Path.Combine(db.AssetRoot, $"FrameWork/Scripts/Xlsx/Xlsx_{name}_Query.cs");
        string Data(string name) => Path.Combine(db.AssetRoot, $"FrameWork/Asset/Xlsx/XlsxAsset_{name}.cgtable");
        var file = ResourceFiles.Create(db, folder, "Test", ".xlsx", null);
        var typed = FrameworkSheet.Read(file).Single();
        Check(typed.Descriptions.Length > 0 && typed.Names[0] == "Key" && typed.Rows[0][0] == "Test" &&
            db.At(Code("Test")) != null && db.At(Data("Test")) != null, "context menu creates editable Unity template and both outputs");
        var time = File.GetLastWriteTimeUtc(Code("Test"));
        File.WriteAllText(Path.Combine(folder, "~$Test.xlsx"), "Excel lock");
        File.WriteAllText(Path.Combine(db.AssetRoot,"Other.xlsx"), "unrelated");
        Check(ProjectTables.Sync(db.Root) == 0 && File.GetLastWriteTimeUtc(Code("Test")) == time,
            "no rewriting unchanged generated code, ignores lock files and unrelated folders");

        var probe = Path.Combine(db.AssetRoot, "Probe.cs");
        File.WriteAllText(probe, """
            using Xlsx;
            public sealed class TableProbe : IGamePlugin {
                public void OnLoad(Scene scene) {
                    var row = Xlsx_Test_Query.XlsxDataAsOneKey.ByKeyGetValue(nameof(Xlsx_Test_Key.Test));
                    var pair = Xlsx_Test_Query.XlsxDataAsTowKey.ByKeyGetValue(row.Key, row.Name);
                    var sheet = FrameWork.Tool.LoadXlsxAsset<XlsxAsset_Test>("XlsxAsset_Test");
                    if (row.Count == 10 && row.Enabled && row.Rate == 1.5f && row == pair &&
                        ReferenceEquals(Xlsx_Test_Query.data, sheet.Rows)) Debug.Log("TableProbe.OK");
                }
                public void OnFrame(float dt) {}
                public void OnUnload() {}
            }
            """);
        var build = GameCompiler.Compile([Code("Test"), probe]);
        if (build.Assembly == null) throw new InvalidDataException(string.Join("\n",build.Issues.Select(x => x.Message)));
        string export = Path.Combine(temp, "ExportedTables");
        // A manually authored table with the same short name must not replace the generated worksheet.
        new TableAsset().Save(Path.Combine(db.AssetRoot,"XlsxAsset_Test.cgtable"));
        FrameWork.FrameworkLauncher.ExportAssets(db.Root,export);
        var log = new List<string>();
        var prior = CuiGuang.Debug.Sink;
        try
        {
            CuiGuang.Debug.Sink = log.Add;
            using var lib = new ScriptLibrary(build.Assembly);
            using (var player = new PlaySession(World.Create(false))) player.Start(lib,export);
            Check(log.Contains("TableProbe.OK") && !Directory.EnumerateFiles(export,"*.xlsx",SearchOption.AllDirectories).Any(),
                "Unity one-key and compound queries in exported game without source workbook");
            log.Clear();
            using var preview = new PlaySession(World.Create(false));
            preview.Start(lib, db.Root);
            Check(log.Contains("TableProbe.OK"), "reuse of compiled scripts rebinds table rows to the new session");
        }
        finally { CuiGuang.Debug.Sink = prior; }

        var next = Path.Combine(folder, "Loot.xlsx");
        using (var signal = new AutoResetEvent(false))
        {
            string? problem = null;
            using var watcher = new WorkbookWatcher(db.Root, (count,error) =>
            {
                problem = error;
                if (count != 0 || error != null) signal.Set();
            });
            File.Copy(file, next);
            Check(signal.WaitOne(6000) && problem == null && File.Exists(Code("Loot")), "file drop generates query without a manual refresh");
            ChangeCell(next, "C4", "55");
            Check(signal.WaitOne(6000) && problem == null && ((TableAsset)LogicAsset.Load(Data("Loot"))).Lookup("Test","Count") == "55",
                "watcher refreshes changed worksheet values");
            ChangeCell(next, "C4", "oops");
            Check(signal.WaitOne(6000) && problem?.Contains("第 4 行") == true && File.Exists(Code("Loot")) &&
                ((TableAsset)LogicAsset.Load(Data("Loot"))).Lookup("Test","Count") == "55", "invalid data keeps last successful import");
            ChangeCell(next, "C4", "56");
            File.Move(next, Path.Combine(folder,"Drop.xlsx"));
            Check(signal.WaitOne(6000) && problem == null && File.Exists(Data("Drop")) && !File.Exists(Code("Loot")) &&
                !File.Exists(Data("Loot")), "renaming a workbook retires only its generated files");
            File.Delete(Path.Combine(folder,"Drop.xlsx"));
            Check(signal.WaitOne(6000) && problem == null && !File.Exists(Code("Drop")) && File.Exists(Code("Test")),
                "deleting a workbook leaves other tables intact");
        }

        TablesPanel.CreateAsset(Path.Combine(folder,"Game.xlsx"));
        Check(ProjectTables.Sync(db.Root) == 2 && File.Exists(Code("Game_Items")) && File.Exists(Code("Game_Enemies")),
            "original single-row headers and multiple worksheets");
        File.AppendAllText(Code("Test"),"// keep hand edit");
        try { ProjectTables.Sync(db.Root); throw new Exception("overwrote modified output"); }
        catch (InvalidDataException) { Check(File.ReadAllText(Code("Test")).EndsWith("// keep hand edit"),"hand-edited output protected"); }
    }
}
