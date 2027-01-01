using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.Runtime;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckPlayInspector(string output)
    {
        var doc = new StudioDocument();
        doc.CreateProject(Path.Combine(output,"PlayInspector"),"3d");
        string file = Path.Combine(Directory.CreateDirectory(Path.Combine(doc.ProjectRoot,"Assets","Scripts")).FullName,"InspectorProbe.cs");
        File.WriteAllText(file,"""
            public sealed class InspectorProbe : Behaviour
            {
                [Range(0,10)] public int Factor = 1;
                public Vector3 Offset;
                public GameObject Target;
                public int Disabled;
                void Awake() => Offset = new Vector3(3,4,5);
                void OnDisable() => Disabled++;
                void Update() => gameObject.Position += new Vector3(Factor,0,0);
            }
            """);
        var result = GameCompiler.Compile([file]);
        using var scripts = new ScriptLibrary(result.Assembly ?? throw new InvalidDataException(result.Issues[0].Message));
        var removed = new GameObject("Probe");
        var source = new GameObject("Probe");
        source.Add(new ScriptComponent { ClassName="InspectorProbe" });
        source.Add(new RotateComponent());
        var child = new GameObject("Child") { Parent = source };
        child.Add(new RotateComponent());
        doc.Scene.Objects.AddRange([removed,source,child]);
        int id = doc.Selected = doc.Scene.Objects.IndexOf(source);
        using var session = new PlaySession(doc.Scene.Clone());
        var play = new PlayInspector(session);
        session.Start(scripts,doc.ProjectRoot);
        session.Step(.02f);
        var actor = play.Require(id);
        var spec = (ScriptComponent)actor.Components[0];
        void Apply(string op,object data) => doc.ChangeDuringPlay(play,op,JsonSerializer.SerializeToElement(data));
        void Set(string name,string value) => Apply("property",new {id,index=0,name,value});
        string Read(string name) => session.Scripts.TryReadField(spec,name,out var raw) ? raw : throw new InvalidDataException(name);
        if (!session.Scene.RemoveObject(play.Initial[id-1])) throw new InvalidDataException("Remove before play selection");
        Set("Offset.Y","9");
        Set("Factor","12");
        Set("Target",$"Child   #{id+2}");
        var snapshot = JsonSerializer.SerializeToElement(doc.NodeUpdatedMessage([id],play:play));
        var fields = snapshot.GetProperty("updates")[0].GetProperty("node").GetProperty("properties")[0].GetProperty("fields");
        string Value(string key) => fields.EnumerateArray().Single(f => f.GetProperty("name").GetString() == key).GetProperty("value").GetString()!;
        if (Value("Offset.X") != "3" || Value("Offset.Y") != "9" || Value("Offset.Z") != "5" ||
            Value("Factor") != "10" || Value("Target") != $"Child   #{id+2}" || Read("Target") != ScriptLibrary.Reference(play.Initial[id+1]))
            throw new InvalidDataException("Inspector did not use the active script and stable outline IDs.");
        session.Step(.02f);
        doc.Edit(JsonSerializer.SerializeToElement(new { id,ids=new[]{id},field=1,values=new[]{0,7,0,0,0,0,1,1,1},enabled=false }),true,play);
        Apply("property",new { id,ids=new[]{id,id+1},index=1,name="DegreesPerSecond",value="72" });
        if (actor.Position != new Vector3(11,7,0) || !actor.Enabled || actor.Get<RotateComponent>()?.DegreesPerSecond != 72 ||
            play.Initial[id+1].Get<RotateComponent>()?.DegreesPerSecond != 72) throw new InvalidDataException("Live component or axis edit failed.");
        Apply("enabled",new {ids=new[]{id},value=false});
        if (Read("Disabled") != "1" || play.Initial[id+1].ActiveInHierarchy) throw new InvalidDataException("Disable subtree");
        var edits = play.Fields(id);
        if (edits.Length != 3 || !edits.Any(e => e.Name == "Factor" && e.Before == "1" && e.After == "10") ||
            edits.Any(e => e.Name == "Target" || e.Name == "Disabled"))
            throw new InvalidDataException("Pending changes should only include manual, transferable values.");
        var oldTicket = edits.Single(e => e.Name == "Factor").Ticket;
        Set("Factor","7");
        try { doc.KeepPlayEdits(play,id,[oldTicket]); throw new Exception("A stale value was accepted."); }
        catch (InvalidOperationException) { }
        // Simulate a script changing the same value after the designer finished tweaking.
        actor.Get<RotateComponent>()!.DegreesPerSecond=99;
        long[] tickets = play.Fields(id).Where(e => e.Name != "Offset.Y").Select(e=>e.Ticket).ToArray();
        if (doc.KeepPlayEdits(play,id,tickets)!=2 || source.Get<RotateComponent>()?.DegreesPerSecond!=72 ||
            source.Get<ScriptComponent>()!.Fields["Factor"]!="7" || source.Get<ScriptComponent>()!.Fields.Count!=1 ||
            source.Position!=default || play.Fields(id).Single().Name!="Offset.Y")
            throw new InvalidDataException("Play changes were not restricted to manually selected fields.");
        doc.History(false);
        source=doc.Scene.Objects[id];
        if (doc.Dirty || doc.CanUndo || source.Get<ScriptComponent>()!.Fields.Count!=0 ||
            source.Get<RotateComponent>()?.DegreesPerSecond!=30)
            throw new InvalidDataException("Keeping fields must be one undoable operation.");
        Console.WriteLine("PASS manual play changes, stale ticket rejection, simulation isolation and undo");
        Apply("enabled",new {ids=new[]{id},value=true});
        if (!play.Initial[id+1].ActiveInHierarchy) throw new InvalidDataException("Enable subtree");
        try { Apply("layer",new { id,ids=new[]{id,id-1},value=2 }); throw new Exception("Destroyed actor accepted."); }
        catch (InvalidOperationException) { }
        actor.Components.RemoveAt(0);
        try { Set("Enabled","false"); throw new Exception("Stale slot accepted."); }
        catch (InvalidOperationException) { }
        if (actor.Layer != 0 || !actor.Components[0].Enabled || source.Position != default || !source.Enabled ||
            source.Get<ScriptComponent>()!.Fields.Count != 0 || source.Get<RotateComponent>()!.DegreesPerSecond != 30 ||
            doc.Dirty || doc.CanUndo) throw new InvalidDataException("Play edits affected another object or the edit document.");
        Console.WriteLine("PASS live inspector fields, axis edit, references, activation, stale IDs and history isolation");
        CheckPlayHierarchy(doc,session,play);
        string bad=Path.Combine(output,"ManyErrors.cs");
        File.WriteAllText(bad,"class ManyErrors {\n"+string.Join("\n",Enumerable.Range(0,64).Select(i=>$"#error Issue{i}"))+"\n}");
        var diagnosticBatch=GameCompiler.Compile([bad]);
        if (diagnosticBatch.TotalErrors!=64 || diagnosticBatch.Issues.Length!=50)
            throw new InvalidDataException("Diagnostic limit hid the full error count.");
        Console.WriteLine("PASS 64 compile errors with a bounded 50-entry payload");
    }

    static void CheckPlayHierarchy(StudioDocument doc, PlaySession session, PlayInspector play)
    {
        JsonElement Update() => JsonSerializer.SerializeToElement(play.Hierarchy()
            ?? throw new InvalidDataException("Missing play hierarchy update."));
        int original = doc.Selected, first = play.Initial.Length;
        var temporary = new GameObject("Temporary");
        var root = new GameObject("Persistent UI") { Persistent = true };
        var child = new GameObject("Overlay") { Parent = root };
        session.Scene.AddObject(temporary);
        session.Scene.AddObject(root);
        session.Scene.AddObject(child);
        var added = Update();
        var parents = added.GetProperty("parents");
        if (added.GetProperty("kind").GetString() != "playHierarchy" || parents[original-1].GetInt32() != -2 ||
            parents[first+1].GetInt32() != -1 || parents[first+2].GetInt32() != first+1 ||
            !added.GetProperty("persistent").Deserialize<int[]>()!.SequenceEqual([first+1]) ||
            added.GetProperty("extra")[2].GetProperty("name").GetString() != child.Name || play.Hierarchy() != null)
            throw new InvalidDataException("Incorrect persistent roots, parent links or redundant hierarchy update.");

        play.Selected = play.Id(child);
        doc.ChangeDuringPlay(play,"layer",JsonSerializer.SerializeToElement(new { value = 7 }));
        session.Scene.RemoveObject(temporary);
        var shifted = Update();
        var edited = JsonSerializer.SerializeToElement(doc.NodeUpdatedMessage([play.Selected],play:play))
            .GetProperty("updates")[0].GetProperty("node");
        if (shifted.GetProperty("id").GetInt32() != first+1 || play.Require(play.Selected) != child ||
            shifted.GetProperty("revision").GetInt64() == added.GetProperty("revision").GetInt64() ||
            shifted.GetProperty("persistent")[0].GetInt32() != first || edited.GetProperty("parent").GetInt32() != first ||
            edited.GetProperty("layer").GetInt32() != 7)
            throw new InvalidDataException("Selected runtime child or its edit was lost when runtime IDs shifted.");

        try
        {
            doc.ChangeDuringPlay(play,"persistent",JsonSerializer.SerializeToElement(new { value = true }));
            throw new Exception("A child must not be promoted independently.");
        }
        catch (InvalidOperationException) { }
        doc.ChangeDuringPlay(play,"persistent",JsonSerializer.SerializeToElement(new { id = play.Id(root), value = false }));
        if (Update().GetProperty("persistent").GetArrayLength() != 0 || play.Hierarchy() != null)
            throw new InvalidDataException("Changing only persistence failed to refresh the hierarchy once.");
        session.Scene.RemoveTree(root);
        if (Update().GetProperty("extra").GetArrayLength() != 0 || play.Find(first) != null || play.Id(child) != -1 ||
            play.Find(play.Selected) == null || play.Touched.Any(id => id >= first) || doc.Scene.Objects.Count != first ||
            doc.Selected != original || doc.Object.Layer != 0 || doc.Dirty || doc.CanUndo)
            throw new InvalidDataException("Removing the runtime tree retained stale IDs or changed the document.");
        Console.WriteLine("PASS persistent play hierarchy, runtime selection remapping, editing and document isolation");
    }

    static void CheckPlayInput()
    {
        using var session = new PlaySession(StudioDocument.Blank());
        session.Start();
        var input = new GameInput();
        input.Key("Mouse1",true);
        input.Key("Mouse1",false);
        input.Key("Mouse2",true);
        input.Key("RightCtrl",true);
        input.Key("LeftAlt",true);
        input.Scroll(new(1,.5f));
        input.Scroll(new(0,.25f));
        input.Move(new(3,4));
        input.Move(new(-5,2));
        input.Commit("淬光");
        input.Commit("🌍\b");
        input.Sample(1024,768,true);
        if (!Input.GetMouseButtonDown(1) || !Input.GetMouseButton(2) || !Input.GetKey(KeyCode.RightControl)
            || !Input.GetKey(KeyCode.LeftAlt) || Input.MouseScrollDelta != new Vector2(1,.75f)
            || Input.MouseDelta != new Vector2(-2,6) || Input.MousePosition != new Vector2(512,384)
            || UiInput.TextInput != "淬光🌍\b")
            throw new InvalidDataException("Game input dispatch failed.");
        input.Sample(1024,768,true);
        if (!Input.GetMouseButtonUp(1) || !Input.GetMouseButton(2) || Input.MouseDelta != default ||
            Input.MouseScrollDelta != default || UiInput.TextInput != "")
            throw new InvalidDataException("Batched game input leaked to next frame.");
        input.Clear();
        input.Sample(1024,768,false);
        if (!Input.GetMouseButtonUp(2) || Input.GetKey(KeyCode.RightControl))
            throw new InvalidDataException("Focus loss did not release game input.");
        Console.WriteLine("PASS gameplay mouse taps, modifiers, scroll, relative movement and committed text");
    }

    static void CheckScriptReload(string output)
    {
        var root = Path.Combine(output, "LiveScripts");
        var folder = Directory.CreateDirectory(Path.Combine(root,"Assets","Scripts"));
        string file = Path.Combine(folder.FullName,"LiveProbe.cs");
        new ProjectSettings { ScriptingDefineSymbols="LIVE_RELOAD" }.Save(root);
        static string Source(int value) => $$"""
            #if !LIVE_RELOAD
            #error Missing project symbols during live reload
            #endif
            public sealed class LiveProbe : Behaviour
            {
                public int Factor = 1;
                void Update() => gameObject.Position += new Vector3({{value}} * Factor,0,0);
            }
            """;
        File.WriteAllText(file,Source(1));
        var scene = StudioDocument.Blank();
        var actor = new GameObject("Probe");
        actor.Add(new ScriptComponent { ClassName="LiveProbe", Fields = new() { ["Factor"]="2" } });
        scene.Objects.Add(actor);
        var original = GameCompiler.Compile([file],projectRoot:root);
        ScriptLibrary? active = new(original.Assembly ?? throw new InvalidDataException(original.Issues[0].Message));
        try
        {
            using var session = new PlaySession(scene);
            session.Start(active,root);
            session.Step(.02f);
            using var watcher = new ScriptReload(root, () => RuntimeAssets.GameScripts(root));
            ScriptReload.Build SaveAndWait(string source)
            {
                File.WriteAllText(file + ".tmp",source);
                File.Move(file + ".tmp",file,true);
                long deadline = Environment.TickCount64 + 15000;
                do
                {
                    if (watcher.Poll() is { } result) return result;
                    Thread.Sleep(20);
                } while (Environment.TickCount64 < deadline);
                throw new TimeoutException("No script reload after atomic save.");
            }
            ScriptReload.Install(session,SaveAndWait(Source(3)),ref active);
            session.Step(.02f);
            if (actor.Position.X != 8 || session.Elapsed < .039f || session.Scene != scene)
                throw new InvalidDataException("Lost scene state or serialized fields on reload.");
            var good = active;
            foreach (var source in new[] { "class Broken {", "public class Renamed : Behaviour {}" })
            {
                try
                {
                    ScriptReload.Install(session, SaveAndWait(source), ref active);
                    throw new Exception("Invalid script reload accepted.");
                }
                catch (InvalidDataException) { }
                session.Step(.02f);
            }
            if (active != good || actor.Position.X != 20) throw new InvalidDataException("Lost working scripts.");
            ScriptReload.Install(session, SaveAndWait(Source(2)), ref active);
            session.Step(.02f);
            if (actor.Position.X != 24) throw new InvalidDataException("Live scripts did not recover after error.");
            Console.WriteLine("PASS live script save, scene and field retention, invalid edits, rename and recovery");
        }
        finally { active?.Dispose(); }
    }
}
