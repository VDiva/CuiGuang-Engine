using System.IO;
using System.IO.Compression;
using System.Text.Json;
using CuiGuang.Config;

namespace CuiGuang.Tables;

public sealed partial class TablesPanel
{
    public sealed class CheckConfig : ITableSet
    {
        public required int Health { get; init; }
        public void Validate() { if (Health <= 0) throw new FormatException("生命值须为正。"); }
    }

    public static void SelfTest(string tempDir)
    {
        static void Require(bool condition, string test)
        {
            if (!condition) throw new InvalidOperationException("数据表测试失败 · " + test);
        }
        static void Reject(Action action, string test)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("数据表应当拒绝 · " + test);
        }

        var dir = Directory.CreateDirectory(Path.Combine(tempDir, "tables-" + Guid.NewGuid().ToString("N"))).FullName;
        var path = Path.Combine(dir, "Test.csv");
        Formats.Save(path, "Id:int,说明:string,Bonus:float,Test:bool\r\n17,\"一,二\"\"三\r\n四\",0.5,1\r\n", bom: true);
        var input = Formats.Load(path).Single();
        Require((string)input.Data.Rows[0][1] == "一,二\"三\r\n四", "CSV 多行与转义");
        var copy = Sheet.FromRows("Test", Formats.Csv(input.Csv()));
        Require(!copy.Compare(input).Any(), "CSV 往返");
        copy.Data.Rows[0][2] = "1.25";
        copy.Data.Rows.Add("2", "二", "0", "false");
        Require(copy.Compare(input).Count() == 2 && input.Compare(copy).Any(x => x.Contains("删除")), "主键对比");
        Require((float)Catalog.Validate([copy])["Test"][0]["Bonus"] == 1.25f, "数值类型");
        Reject(() => Formats.Csv("a,\"b").ToList(), "未闭合 CSV");
        Reject(() => new Sheet("Bad", ["id","ID"]), "同名字段");
        Reject(() => new Sheet("Bad", ["id","data{}:int"]), "不合法的字段名");
        try { Formats.Save(path, "overwrite"); throw new InvalidOperationException("不应覆盖已有文件"); } catch (IOException) { }

        var workbook = Path.Combine(dir, "Sample.xlsx");
        using (var zip = ZipFile.Open(workbook, ZipArchiveMode.Create))
        {
            void PutEntry(string file, string xml)
            {
                using var stream = new StreamWriter(zip.CreateEntry(file).Open());
                stream.Write(xml);
            }
            const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            PutEntry("xl/workbook.xml", $"""<workbook xmlns="{ns}" xmlns:r="{rel}"><sheets><sheet name="One" r:id="rId1"/><sheet name="Two" r:id="rId2"/></sheets></workbook>""");
            PutEntry("xl/_rels/workbook.xml.rels", $"""<Relationships><Relationship Id="rId1" Type="{rel}/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="{rel}/worksheet" Target="/xl/worksheets/sheet2.xml"/></Relationships>""");
            PutEntry("xl/sharedStrings.xml", $"""<sst xmlns="{ns}"><si><t>Id:int</t></si><si><r><t>数量</t></r><r><t>:int</t></r></si></sst>""");
            foreach (int number in new[]{1,2})
                PutEntry($"xl/worksheets/sheet{number}.xml", $"""
                    <worksheet xmlns="{ns}"><sheetData>
                      <row><c r="A1" t="s"><v>0</v></c><c r="B1" t="inlineStr"><is><t>Name</t></is></c><c r="C1" t="s"><v>1</v></c></row>
                      <row><c r="A2"><v>123</v></c><c r="C2"><f>1+1</f><v>2</v></c></row>
                    </sheetData></worksheet>
                    """);
        }
        var loaded = Formats.Load(workbook);
        Require(loaded.Count == 2 && (int)Catalog.Validate(loaded)["Two"][0]["数量"] == 2 && loaded[0].Rows().Single()[1] == "", "多表、跳列和公式缓存值");
        Require(FrameworkSheet.Read(workbook)[1].Rows.Single()[2] == "2", "单行字段类型表头转换");
        var native = Path.Combine(dir, "Native.xlsx");
        Workbook.Save([Sheet.FromRows("Words", [["Key:string"], ["string"], ["Value"]])], native);
        Require(FrameworkSheet.Read(native).Single().Rows.Length == 2, "单行表头后的类型名称保留为数据");

        var template = Path.Combine(dir, "Test.xlsx");
        FrameworkSheet.CreateTemplate(template);
        var test = FrameworkSheet.Read(template).Single();
        Require(test.Names[0] == "Key" && test.Rows.Single()[0] == "Test" && test.Descriptions[0] == "主键", "配置表模板");
        var sheetPanel = new TablesPanel(template);
        Require(!sheetPanel.ReadOnlyAsset && sheetPanel.current!.Data.Rows.Count == 1, "三行表头不作为数据");
        sheetPanel.schema.Text += ",Level:long,Cost:double,Pos:Vector2,Scale:Vector3,Tags:string[],Steps:int[],Weights:float[]";
        sheetPanel.Apply();
        sheetPanel.UndoAsset();
        Require(sheetPanel.current!.Descriptions![0] == "主键" && sheetPanel.current.Schema.Length == 5, "模板撤销后保留说明");
        sheetPanel.RedoAsset();
        var data = sheetPanel.current!.Data;
        data.Rows[0]["Level"] = "9000000000";
        data.Rows[0]["Cost"] = "0.125";
        data.Rows[0]["Pos"] = "1, 2";
        data.Rows[0]["Tags"] = "A, B";
        data.Rows[0]["Steps"] = "3, 4";
        data.Rows[0]["Weights"] = "0.2,0.8";
        data.Rows.Add("Test");
        sheetPanel.Check();
        sheetPanel.SaveAsset(template);
        using (var editing = new FileStream(template, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            test = FrameworkSheet.Read(template).Single();
        Require(test.Rows.Length == 2 && test.Types[7] == "Vector2" &&
            test.Rows[0].Skip(5).SequenceEqual(["9000000000", "0.125", "1,2", "0,0,0", "A, B", "3,4", "0.2,0.8"]) &&
            test.Rows[1][2] == "0" && test.Descriptions[5] == "Level", "Unity 类型、空值、重复主键、保存与文件共享");
        Require(!new TablesPanel(template).ReadOnlyAsset, "模板增改字段后可再次编辑");
        var invalid = Path.Combine(dir, "Invalid.xlsx");
        var monster = new Sheet("Monster", ["Id:string", "Point:Vector3"], ["Key:主键", "坐标:说明"]);
        monster.Data.Rows.Add("Boss", "1,2");
        Workbook.Save([monster], invalid);
        try { FrameworkSheet.Read(invalid); throw new InvalidOperationException("应拒绝错误的向量长度"); }
        catch (InvalidDataException e) { Require(e.Message.Contains("Monster 第 4 行、第 2 列"), "转换错误定位"); }
        monster.Data.Rows[0][1] = "1,2,3";
        Workbook.Save([monster], invalid, true);
        Require(FrameworkSheet.Read(invalid).Single().Descriptions[0] == "Key:主键", "说明中可含冒号");
        Reject(() => new Sheet("Bad", ["Key:string", "X:Foo<int>"], []), "模板类型白名单");

        var sample = Catalog.Sample().ToList();
        var saved = Path.Combine(dir, "Saved.xlsx");
        Workbook.Save([..sample, input], saved);
        var restored = Formats.Load(saved);
        Require(restored.Count == 3 && !restored[0].Compare(sample[0]).Any() && !restored[2].Compare(input).Any(), "Excel 保存再读");
        string json = Export.Json(sample), source = Export.Source(sample);
        Formats.Save(Path.Combine(dir, "GameData.json"), json);
        Formats.Save(Path.Combine(dir, "GameData.g.cs"), source);
        Require(source.Contains("class Row_Enemies") && source.Contains("class HotConfig") && source.Contains("keys_Items.Contains"), "生成 C#");
        Require(JsonSerializer.Deserialize<JsonElement>(json).GetProperty("Items")[2].GetProperty("Tradable").GetBoolean() == false, "游戏 JSON");
        var result = Balance.Forecast(Catalog.Validate(sample), 120, 26, 6, 10, 2);
        Require(result.Contains("4 回合胜出") && result.Contains("+90") && result.Contains("落败"), "战斗与金币");
        var row = sample[0].Data.Rows[0];
        row["Hp"] = "x"; Reject(() => Catalog.Validate(sample), "错误类型");
        row["Hp"] = "80"; row["Drop"] = "missing"; Reject(() => Catalog.Validate(sample), "悬空引用");
        row["Drop"] = "fur"; row["Id"] = "golem"; Reject(() => Catalog.Validate(sample), "主键重复");

        string hot = Path.Combine(dir, "Hot.json");
        var config = new HotConfig<CheckConfig>(hot);
        Formats.Save(hot, """{"Health":80}""");
        Require(config.Poll() && config.Current!.Health == 80 && !config.Poll(), "首次加载与无变化");
        foreach (var bad in new[] { "{", "{}", """{"Health":-1}""", """{"Health":42,"Extra":1}""" })
        {
            Formats.Save(hot, bad, true);
            Require(!config.Poll() && config.Current!.Health == 80 && config.Error != null, "无效配置回退");
        }
        Formats.Save(hot, """{"Health":90}""", true);
        Require(config.Poll() && config.Current!.Health == 90 && config.Error == null, "热更");
        var panel = new TablesPanel();
        panel.Check();
        Require(panel.grid.Columns.Count == 7 && panel.title.Text == "校验通过" && panel.unsaved.Count == 0, "编辑器载入");
        panel.NewSheet(); panel.schema.Text = "Id:int,Title:string,HP:int"; panel.Apply();
        Require(panel.current!.Schema.Length == 3 && panel.current.Schema[2].Name == "HP", "编辑表头");
        Require(panel.sheets.Count == 1, "新表移除未修改的示例");
        panel.current.Data.Rows.Add("3", "云", "4");
        panel.NewSheet();
        Require(panel.sheets.Count == 2 && panel.sheets[0].Rows().Count() == 1 && panel.unsaved.SetEquals(panel.sheets), "切表保留编辑结果与未保存状态");

        var original = File.ReadAllBytes(workbook);
        var preview = new TablesPanel(workbook);
        Require(preview.ReadOnlyAsset && preview.grid.IsReadOnly && !preview.AssetDirty(), "外部 Excel 只读");
        Reject(() => preview.SaveAsset(workbook), "禁止覆盖有公式的原始工作簿");
        Require(File.ReadAllBytes(workbook).SequenceEqual(original), "原始工作簿保持不变");
        var imported = Path.Combine(dir, "Imported.xlsx");
        preview.SaveAsset(imported);
        var asset = new TablesPanel(imported);
        Require(!asset.ReadOnlyAsset && asset.sheets.Count == 2, "另存后的值工作簿可编辑");
        asset.current!.Data.Rows[0]["数量"] = "12";
        Require(asset.AssetDirty(), "跟踪工作簿单元格编辑");
        asset.UndoAsset();
        Require(!asset.AssetDirty() && asset.current!.Rows().Single()[2] == "2", "撤销工作簿");
        asset.RedoAsset();
        asset.SaveAsset(imported);
        Require(!asset.AssetDirty() && Formats.Load(imported)[0].Rows().Single()[2] == "12", "重做和保存工作簿");
        using (var zip = ZipFile.Open(imported, ZipArchiveMode.Update)) zip.CreateEntry("xl/styles.xml");
        Reject(() => asset.SaveAsset(imported), "预览后加入的样式文件不能丢失");
        var plain = Path.Combine(dir, "Plain.csv");
        Formats.Save(plain, "首列,Name with space\r\n\r\n001,\"A,B\"\r\n");
        var csv = new TablesPanel(plain);
        Require(!csv.ReadOnlyAsset && csv.rawCsv && csv.current!.Data.Rows.Count == 3, "任意表头与空行");
        csv.current!.Data.Rows[2][1] = "A,\"B\"\r\nC";
        csv.SaveAsset(plain);
        var rows = Formats.Csv(File.ReadAllText(plain), preserveBlankRows: true).ToArray();
        Require(rows.Length == 3 && rows[0][1] == "Name with space" && rows[2][0] == "001" &&
            rows[2][1] == "A,\"B\"\r\nC", "普通 CSV 编辑并回读");
    }
}

