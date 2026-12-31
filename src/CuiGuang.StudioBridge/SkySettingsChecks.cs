using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckSkySettings(string output)
    {
        static void Require(bool ok, string label)
        {
            if (!ok) throw new InvalidDataException("Sky: " + label);
        }
        static void Reject(Action change)
        {
            try { change(); }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException) { return; }
            throw new InvalidDataException("Invalid sky edit accepted.");
        }
        var doc = new StudioDocument();
        var camera = new FlyCamera();
        doc.Open("", true);
        int id = doc.Scene.Objects.IndexOf(doc.Sun);
        int index = doc.Sun.Components.Count;
        int view = doc.Scene.Objects.IndexOf(doc.MainCamera);
        EnvironmentComponent Sky() => doc.Sun.GetComponent<EnvironmentComponent>()!;
        void Change(string op, object fields) => doc.Change(op, JsonSerializer.SerializeToElement(fields), camera);
        void Settings() => Change("skySettings", new {});
        JsonElement Field(string name) => JsonSerializer.SerializeToElement(doc.NodeUpdatedMessage([id]))
            .GetProperty("updates")[0].GetProperty("node").GetProperty("properties")[index]
            .GetProperty("fields").EnumerateArray().Single(row => row.GetProperty("name").GetString() == name);

        doc.Sun.Enabled = false;
        Reject(Settings);
        doc.Scene.Objects[id].Enabled = true;
        Require(!doc.Dirty && !doc.CanUndo, "missing primary light");
        Settings();
        Settings();
        Require(doc.Selected == id && Sky() is { Enabled:true, Panorama:null } && doc.Dirty, "attach and select");
        doc.History(false);
        Require(!doc.Dirty && !doc.CanUndo && doc.Selected == view && Sky() == null, "one undo to restore selection and remove environment");
        doc.History(true);
        var row = Field("Panorama");
        Require(row.GetProperty("type").GetString() == "panorama" && row.GetProperty("value").GetString() == "" &&
            row.GetProperty("primaryLight").GetBoolean() && !row.GetProperty("solidBackground").GetBoolean() &&
            !row.GetProperty("driveSun").GetBoolean() && Field("SkyRotation").GetProperty("range").GetProperty("min").GetSingle() == -180 &&
            Field("SkyBrightness").GetProperty("caption").GetString() == "天空亮度" &&
            Field("Exposure").GetProperty("header").GetString() == "后处理", "inspector metadata");
        var background = JsonSerializer.SerializeToElement(new {id=view, index=0, name="SolidBackground", value="True"});
        doc.Change("property", background, camera);
        Require(doc.TryTakeIncrementalIds("property", background) is {} delta && delta.Updated.Contains(id) &&
            Field("Panorama").GetProperty("solidBackground").GetBoolean(), "refresh warning on camera edit");
        doc.History(false);
        Change("addComponent", new { id=view, type="Climate" });
        Change("property", new { id=view, index=1, name="DriveSun", value="True" });
        Require(Field("Panorama").GetProperty("driveSun").GetBoolean(), "day/night drives sky");
        doc.History(false);
        doc.History(false);
        Change("property", new {id,index,name="SkyBrightness",value="7"});
        Change("property", new {id,index,name="SkyRotation",value="-36"});
        Require(Sky().SkyBrightness == 4 && Sky().SkyRotation == -36, "slider ranges");

        string png = Path.Combine(output, "天空.PNG");
        var encoder = new PngBitmapEncoder();
        byte[] bgra = [11,20,30,255, 30,20,11,255];
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null, bgra, 8)));
        using (var file = File.Create(png)) encoder.Save(file);
        Change("panorama", new {id,index,path=png});
        Require(Sky().Panorama is { Name:"天空.PNG", Width:2, Height:1, Radiance:false } ldr &&
            ldr.Bgra.SequenceEqual(bgra) && Field("Panorama").GetProperty("tooltip").GetString()!.Contains("天空.PNG · 2 × 1"),
            "PNG import and compact inspector");
        string hdr = Path.Combine(output, "sky.hdr");
        File.WriteAllBytes(hdr, [.. "#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 1 +X 2\n"u8, 128,0,0,130, 0,128,0,129]);
        Change("panorama", new {id,index,path=hdr});
        File.Delete(hdr);
        string scene = Path.Combine(output, "Sky.cgs");
        doc.Save(scene, false);
        doc.Open(scene);
        Settings();
        Require(Sky().Panorama is { Name:"sky.hdr", Radiance:true, Bgra:[0,0,128,130,0,128,0,129] } &&
            Sky().SkyRotation == -36 && Sky().SkyBrightness == 4 && !doc.Dirty && !doc.CanUndo, "embedded HDR round trip");
        Reject(() => Change("panorama", new {id,index}));
        Reject(() => Change("panorama", new {id,index,path=(string?)null}));
        Reject(() => Change("panorama", new {id,index,path="",paths=new[]{png}}));
        Reject(() => Change("panorama", new {id,index,path="",ids=new[]{id,view}}));
        Reject(() => Change("panorama", new {id,index=0,path=png}));
        Reject(() => Change("panorama", new {id,index,paths=new[]{png}}));
        string broken = Path.Combine(output, "broken.png");
        File.WriteAllText(broken, "invalid");
        Reject(() => Change("panorama", new {id,index,path=broken}));
        Require(!doc.Dirty && !doc.CanUndo && Sky().Panorama?.Radiance == true, "invalid inputs preserve saved sky and history");
        Change("panorama", new {id,index,path=""});
        Change("panorama", new {id,index,path=""});
        Require(Sky().Panorama == null && Sky().SkyRotation == -36, "restore procedural sky");
        doc.History(false);
        Require(!doc.Dirty && Sky().Panorama?.Radiance == true, "undo clear once");
        Sky().Enabled = false;
        Settings();
        Require(!Sky().Enabled && !doc.Dirty && doc.CanRedo, "preserve disabled settings and redo stack");
        Sky().Enabled = true;
        doc.History(true);
        Require(Sky().Panorama == null, "redo clear");
        var other = doc.MainCamera.Add(new EnvironmentComponent { Panorama = new("old", 1, 1, new byte[4]) });
        Reject(() => Change("panorama", new {id=view,index=1,path=png}));
        Change("panorama", new {id=view,index=1,path=""});
        Require(other.Panorama == null, "non-primary light can remove stale maps only");
        string[] paths = ["px", "nx", "py", "ny", "pz", "nz"];
        for (int i = 0; i < paths.Length; i++)
        {
            paths[i] = Path.Combine(output, paths[i] + ".hdr");
            File.WriteAllBytes(paths[i], [.. "#?RGBE\nFORMAT=32-bit_rle_rgbe\n\n-Y 1 +X 1\n"u8, 100,120,140,129]);
        }
        Change("panorama", new {id,index,paths});
        Require(doc.Selected == id && Sky().Panorama is { Radiance:true, Width:8, Height:4 }, "six-face import");
        doc.History(false);
        Require(Sky().Panorama == null && doc.Selected == view, "undo six faces in one step");
        doc.CreateProject(Path.Combine(output, "SkyPreset"), "3d", RenderPipelinePreset.HDRP);
        Settings();
        Require(Sky() is { GlobalIllumination: .85f, Reflections: .3f, Bloom: 1.12f },
            "opening sky settings preserves pipeline defaults");
        Console.WriteLine("PASS sky settings, PNG/HDR and six-face import, atomic edits, undo and scene round trip");
    }
}
