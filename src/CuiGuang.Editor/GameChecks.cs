using System.IO;
using System.Numerics;
using System.Windows.Controls;
using System.Windows.Input;
using CuiGuang.Core;

namespace CuiGuang.Editor;

partial class Studio
{
    async Task<string> CheckGame(string dir, Action<string> capture)
    {
        void Require(bool ok, string test) { if (!ok) throw new InvalidOperationException("Game check: " + test + "\n" + string.Join("\n",logs.TakeLast(6))); }
        var testRoot = Directory.CreateDirectory(Path.Combine(dir,"trial-"+Guid.NewGuid().ToString("N"))).FullName;
        var db = ProjectDatabase.Create(Path.Combine(testRoot,"LumenTrial"));
        project = db; ProjectChanged();
        trusted = true; // freshly created, isolated test project only
        string path = db.Destination(db.Folder("Scripts"),"Spark.cs");
        const string sample = """
            using CuiGuang;
            using CuiGuang.Core;
            using System.Numerics;
            using System.Collections;

            public sealed class Spark : Behaviour
            {
                public float Brightness = 1.9f;
                public Vector3 JumpColor = new(1f,.62f,.16f);
                Vector3 original;
                void Awake() => original = new(gameObject.Tint.X,gameObject.Tint.Y,gameObject.Tint.Z);
                void Start() { Debug.Log("Spark started"); StartCoroutine(Ready()); }
                IEnumerator Ready() { yield return new WaitForSeconds(.05f); Debug.Log("Ready"); }
                void Update()
                {
                    var jumping = GetComponent<RigidBodyComponent>() is {Grounded:false};
                    gameObject.Tint = new Vector4(jumping ? JumpColor : original,1);
                    if (GetComponent<PointLightComponent>() is { } lamp)
                        lamp.Intensity = Brightness + .2f * MathF.Sin(Time.time*4);
                }
                void OnTriggerEnter(GameObject other) => Debug.Log("Collected " + other.Name);
                void OnDestroy() => Debug.Log("Spark stopped");
            }
            public sealed class TrialPlugin : IGamePlugin
            {
                public void OnLoad(Scene scene) => Debug.Log("Trial plugin loaded");
                public void OnFrame(float deltaTime) { }
                public void OnUnload() => Debug.Log("Trial plugin unloaded");
            }
            """;
        File.WriteAllText(path,sample);
        Require(await CompileScripts(),"C# compilation");
        Require(scripts!.Has("Spark") && scripts.Plugins.Contains("TrialPlugin"),"resolved scripts");
        Require(ComponentEntries(selected).Single(entry => entry.Matches("sPaRk")).Label == "Spark","script component search");
        Require(ComponentEntries(selected).Single(entry => entry.Matches("脚本/Spark")).Label == "Spark","script menu path search");
        var data = GameDemo.Create();
        // A short, procedurally generated glass impact tests copying an audio dependency.
        var effect = db.Destination(db.Folder("Audio"),"Spark.wav");
        using (var wav = new BinaryWriter(File.Create(effect)))
        {
            const int samples=11907, rate=44100;
            wav.Write("RIFF"u8); wav.Write(36+2*samples); wav.Write("WAVEfmt "u8);
            wav.Write(16); wav.Write((short)1); wav.Write((short)1); wav.Write(rate); wav.Write(rate*2); wav.Write((short)2); wav.Write((short)16);
            wav.Write("data"u8); wav.Write(samples*2);
            var random = new Random(42);
            for (int i=0;i<samples;i++)
            {
                double t=i/(double)rate;
                double sampleValue = Math.Sin(6620*t)*Math.Exp(-21*t) + .35*Math.Sin(16945*t)*Math.Exp(-38*t) +
                    (random.NextDouble()-.5)*Math.Exp(-210*t);
                wav.Write((short)(sampleValue*Math.Min(1,t*700)*8800));
            }
        }
        foreach (var pickup in data.Objects.Where(o=>o.Get<PickupComponent>()!=null))
            pickup.Add(new AudioSourceComponent { File=Path.GetRelativePath(db.Root,effect), Volume=.4f, PlayOnStart=false });
        var actor = data.Objects.Single(x=>x.Name=="玩家");
        var spec = actor.Add(new ScriptComponent { ClassName="Spark", AssetPath=db.At(path)!.Id });
        spec.Fields["Brightness"]="2.5";
        Require(scripts.Inspect(spec).Any(f=>f.Name=="Brightness" && (float)f.Value==2.5f),"public fields");
        var file = db.Destination(db.Folder("Scenes"),"拾光试炼.cgs");
        SceneFile.Save(data,file); db.Refresh(); db.RememberScene(file);
        ReplaceScene(SceneFile.Load(file),file);
        Select(scene.Objects.Single(x=>x.Name=="玩家"));
        Width=1500; Height=930;
        var previous = preferences;
        preferences = preferences with { ClearOnPlay = true };
        Log("clear-on-play marker");
        try { TogglePlay(); }
        finally { preferences = previous; }
        Require(!logs.Any(line => line.EndsWith("clear-on-play marker")) && logs.Any(line => line.EndsWith("Spark started")),
            "clear console before startup logs");
        var initial=session!;
        Require(playing && initial.Goal==6,"play");
        void EditBrightness(string value)
        {
            var row = inspector.Children.OfType<StackPanel>().SelectMany(section => section.Children.OfType<DockPanel>())
                .Single(row => row.Children[0] is TextBlock { Text: "Brightness" });
            var input = (TextBox)row.Children[^1];
            input.Text = value;
            input.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, input, null)
                { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
        }
        var preview = selected.Get<ScriptComponent>()!;
        var instance = initial.Scripts.Lookup(preview);
        PausePreview();
        ShowObject(selected);
        EditBrightness("4");
        Require(paused && !selected.ActiveInHierarchy && initial.Scripts.TryReadField(preview, "Brightness", out var raw)
            && raw == "4", "inspect a hidden object while paused");
        ShowObject(selected);
        PausePreview();
        EditBrightness("3");
        for (int i=0;i<15;i++) { CuiGuang.Input.Sample([]); initial.Step(1/60f); }
        Require(selected.ActiveInHierarchy && selected.Get<PointLightComponent>()!.Intensity is > 2.75f and < 3.25f &&
            initial.Scripts.Lookup(preview) == instance, "edit a running script without restarting it");
        Require(!dirty && past.Count == 0 && beforePlay!.Objects[beforeSelection].Get<ScriptComponent>()!.Fields["Brightness"] == "2.5",
            "runtime inspector leaves the scene and undo history intact");
        Require(logs.Any(line=>line.EndsWith("Ready")) && logs.Any(line=>line.EndsWith("Trial plugin loaded")),"coroutine and plugin");
        var lastGood=scripts;
        File.WriteAllText(path,sample+"\nthis is invalid C#");
        Require(!await CompileScripts() && scripts==lastGood && session==initial,"retain valid code on error");
        File.WriteAllText(path,sample.Replace("Spark started","Spark reloaded"));
        Require(await CompileScripts() && scripts!=lastGood && logs.Any(x=>x.EndsWith("Spark reloaded")),"live reload");
        ShowPane(Pane.Game);
        await Task.Delay(550);
        capture("trial");
        Require(gameBitmap!=null && ReferenceEquals(session,initial),"game frame");
        initial.PlayAudio = _ => { };
        for (int i=0;i<47;i++) { CuiGuang.Input.Sample(["W"]); initial.Step(1/60f); }
        Require(initial.Score==1 && logs.Any(line=>line.Contains("Collected")),"W movement and pickup");
        var player=initial.Find("玩家")!;
        CuiGuang.Input.Sample(["Space"]); initial.Step(1/60f);
        Require(player.Get<RigidBodyComponent>()!.Velocity.Y>0,"jump");
        // Keep unattended checks silent while testing the callback dispatch.
        int audioCount=0;
        initial.PlayAudio = _ => audioCount++;
        foreach (var target in scene.Objects.Where(x=>x.Enabled && x.Get<PickupComponent>()!=null).ToArray())
        {
            player.Position=target.Position;
            player.Get<RigidBodyComponent>()!.Velocity=default;
            CuiGuang.Input.Sample([]); initial.Step(1/60f);
        }
        Require(audioCount == 5 && initial.Won && initial.CompletionTime!=null && initial.Score==6,"victory");
        CuiGuang.Input.Sample(["R"]); initial.Step(1/60f);
        Require(initial.RestartRequested,"restart");
        Advance(1/60f);
        Require(session!=initial && session!.Score==0,"fresh session");
        TogglePlay();
        Require(!playing && selected.Position==actor.Position && logs.Any(x=>x.EndsWith("Trial plugin unloaded")),"restore and cleanup");
        File.WriteAllText(path,sample);
        Require(await CompileScripts(),"final example code");
        if (args.Contains("--package"))
        {
            var before = scripts;
            trusted = false;
            string output = await BuildGameAsync(testRoot, "");
            Require(!trusted && scripts == before && !building, "isolated build keeps editor script state");
            Require(File.Exists(Path.Combine(output,"Assets","Audio","Spark.wav")),"audio package");
            File.WriteAllText(Path.Combine(dir,"demo.txt"),output);
        }
        return "\nProject compiler, script fields, lifecycle, plug-in, error recovery, live reload, movement, jump, collection, victory and restart passed.";
    }
}
