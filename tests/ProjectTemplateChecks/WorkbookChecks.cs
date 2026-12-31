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
        string output = Path.Combine(db.AssetRoot, "Auto", "autoXlsx");
        string ui = Path.Combine(db.AssetRoot, "Auto", "AutoScript");
        Directory.Delete(folder);
        Directory.Delete(output);
        Directory.Delete(ui);
        db = ProjectDatabase.Open(db.Root);
        Check(new[] {folder, output, ui}.All(path => db.At(path) is {IsFolder:true}),
            "older project recreates Xlsx, Auto/autoXlsx and Auto/AutoScript on open");
        string Code(string name) => Path.Combine(output, $"Xlsx_{name}_Query.cs");
        string Data(string name) => Path.Combine(output, $"XlsxAsset_{name}.cgtable");
        string manifest = Path.Combine(output, ".cuiguang-xlsx.json");
        var file = ResourceFiles.Create(db, folder, "Test", ".xlsx", null);
        var typed = FrameworkSheet.Read(file).Single();
        Check(typed.Descriptions.Length > 0 && typed.Names[0] == "Key" && typed.Rows[0][0] == "Test" &&
            db.At(Code("Test")) != null && db.At(Data("Test")) != null && File.Exists(manifest),
            "context menu creates editable workbook and groups both outputs with their manifest");
        CheckMigration(db, Code("Test"), Data("Test"), manifest);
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
                    var sheet = CuiGuang.Runtime.Tool.LoadXlsxAsset<XlsxAsset_Test>("XlsxAsset_Test");
                    if (row.Count == 10 && row.Enabled && row.Rate == 1.5f && row == pair &&
                        ReferenceEquals(Xlsx_Test_Query.data, sheet.Rows)) Debug.Log("TableProbe.OK");
                }
                public void OnFrame(float dt) {}
                public void OnUnload() {}
            }
            """);
        var build = GameCompiler.Compile([Code("Test"), probe]);
        if (build.Assembly == null) throw new InvalidDataException(string.Join("\n",build.Issues.Select(x => x.Message)));
        const string oldAddress = "Assets/Tables/XlsxAsset_Test.cgtable";
        const string newAddress = "Assets/Auto/autoXlsx/XlsxAsset_Test.cgtable";
        using (var preview = new PlaySession(World.Create(false)))
        {
            preview.Start(null,db.Root);
            var table = CuiGuang.Runtime.Resources.Load<TableAsset>(newAddress);
            Check(table != null && ReferenceEquals(table, CuiGuang.Runtime.Resources.Load<TableAsset>(oldAddress)) &&
                ReferenceEquals(table, CuiGuang.Runtime.Resources.Load<TableAsset>("Assets/FrameWork/Asset/Xlsx/XlsxAsset_Test")),
                "explicit legacy table addresses still resolve after migration");
        }
        string export = Path.Combine(temp, "ExportedTables");
        // A manually authored table with the same short name must not replace the generated worksheet.
        new TableAsset().Save(Path.Combine(db.AssetRoot,"XlsxAsset_Test.cgtable"));
        new TableAsset { Rows = [] }.Save(Path.Combine(db.Root,oldAddress));
        CuiGuang.Runtime.RuntimeAssets.ExportAssets(db.Root,export);
        Check(File.Exists(Path.Combine(export, newAddress)) &&
            !Directory.EnumerateFiles(export, ".cuiguang-xlsx.json", SearchOption.AllDirectories).Any(),
            "export includes the generated table at its new address and omits the editor manifest");
        var log = new List<string>();
        var prior = CuiGuang.Debug.Sink;
        try
        {
            CuiGuang.Debug.Sink = log.Add;
            using var lib = new ScriptLibrary(build.Assembly);
            using (var player = new PlaySession(World.Create(false))) player.Start(lib,export);
            Check(log.Contains("TableProbe.OK") && !Directory.EnumerateFiles(export,"*.xlsx",SearchOption.AllDirectories).Any(),
                "native one-key and compound queries in exported game without source workbook");
            log.Clear();
            using var preview = new PlaySession(World.Create(false));
            preview.Start(lib, db.Root);
            Check(log.Contains("TableProbe.OK"), "reuse of compiled scripts rebinds table rows to the new session");
            Check(CuiGuang.Runtime.Resources.Load<TableAsset>(oldAddress)?.Rows.Count == 0,
                "a physical table at the former address wins over its alias");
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

    static void CheckMigration(ProjectDatabase db, string code, string data, string manifest)
    {
        string codeId = db.At(code)!.Id, dataId = db.At(data)!.Id;
        foreach (var (scripts, tables) in new[] { ("Generated/Tables", "Tables"), ("FrameWork/Scripts/Xlsx", "FrameWork/Asset/Xlsx") })
        {
            string oldScripts = Directory.CreateDirectory(Path.Combine(db.AssetRoot, scripts)).FullName;
            string oldTables = Directory.CreateDirectory(Path.Combine(db.AssetRoot, tables)).FullName;
            string oldCode = Path.Combine(oldScripts, Path.GetFileName(code));
            string oldData = Path.Combine(oldTables, Path.GetFileName(data));
            string oldManifest = Path.Combine(oldScripts, Path.GetFileName(manifest));
            File.Move(code, oldCode);
            File.Move(code + ".meta", oldCode + ".meta");
            File.Move(data, oldData);
            File.Move(data + ".meta", oldData + ".meta");
            File.Copy(manifest,oldManifest);
            try { ProjectTables.Sync(db.Root); throw new Exception("accepted multiple manifests"); }
            catch (InvalidDataException) { Check(File.Exists(oldCode) && !File.Exists(code), "overlapping manifests leave outputs intact"); }
            File.Delete(oldManifest);
            File.Move(manifest, oldManifest + ".tmp");
            try { ProjectTables.Sync(db.Root); throw new Exception("duplicated untracked legacy script"); }
            catch (InvalidDataException) { Check(!File.Exists(code), "missing legacy manifest never duplicates the old query"); }
            File.Move(oldManifest + ".tmp", oldManifest);
            string original = File.ReadAllText(oldData);
            File.AppendAllText(oldData, "edited");
            try { ProjectTables.Sync(db.Root); throw new Exception("migrated hand-edited output"); }
            catch (InvalidDataException)
            {
                Check(File.Exists(oldCode) && File.Exists(oldManifest) && !File.Exists(code) &&
                    File.ReadAllText(oldData) == original + "edited", "migration preserves hand edits and avoids duplicate queries");
            }
            File.WriteAllText(oldData, original);
            if (OperatingSystem.IsWindows())
            {
                using var locked = File.Open(oldData, FileMode.Open, FileAccess.Read, FileShare.Read);
                try { ProjectTables.Sync(db.Root); throw new Exception("moved locked file"); }
                catch (IOException)
                {
                    Check(File.Exists(oldManifest) && File.Exists(oldCode) && File.Exists(oldCode + ".meta") &&
                        File.Exists(oldData + ".meta") && !File.Exists(code), "locked file rolls back all migration moves");
                }
            }
            ProjectTables.Sync(db.Root);
            db.Refresh();
            Check(db.At(code)?.Id == codeId && db.At(data)?.Id == dataId && File.Exists(manifest) &&
                !File.Exists(oldManifest) && !File.Exists(oldCode) && !File.Exists(oldData),
                $"migration from {scripts} preserves asset IDs and retires old outputs");
        }
    }
}
