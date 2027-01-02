using CuiGuang.Core;
using CuiGuang.Runtime;

// A legacy project can still own the short name. Its copy must not shadow the
// engine's qualified component, and only one behaviour may run per attachment.
public sealed class LiveFlowBrush : CuiGuang.Behaviour
{
    void OnEnable() => gameObject.Name = "Project brush";
}

static class PackageChecks
{
    public static void Run()
    {
        var root = Directory.CreateTempSubdirectory("cuiguang-liveflow-");
        try
        {
            var assets = root.CreateSubdirectory("Assets");
            var scene = World.CreateEditorScene(empty: true);
            GameObject Attach(string name)
            {
                var obj = new GameObject(name);
                obj.Add(new ScriptComponent { ClassName = name });
                scene.AddObject(obj);
                return obj;
            }

            var field = Attach("CuiGuang.LiveFlowPreset");
            var brush = Attach("LiveFlowBrush");
            var drift = Attach("CuiGuang.LiveFlowDrift");
            int initialCount = scene.Objects.Count;
            var fields = field.Get<ScriptComponent>()!.Fields;
            fields["Readback"] = "true";
            fields["Channel"] = brush.Get<ScriptComponent>()!.Fields["Channel"] = "3";
            drift.Get<ScriptComponent>()!.Fields["FieldOwner"] = ScriptLibrary.Reference(field);

            // Export a scene without a project assembly or any source files.
            SceneFile.SaveBinary(scene, Path.Combine(assets.FullName, "Flow.cgs"));
            RuntimeAssets.ValidateScripts(scene, root.FullName, null);
            var output = root.CreateSubdirectory("Player").FullName;
            GameFiles.Build(scene, root.FullName, output, null);
            using var mount = GameFiles.Mount(output);
            Require(mount != null && !GameFiles.Exists(Path.Combine(output, "Scripts.dll")), "Unexpected assembly in export");
            var packed = SceneFile.Load(Path.Combine(output, "Game.cgs"));
            using (var player = new PlaySession(packed))
            {
                player.Start(null, output);
                GameObject Find(GameObject source) => packed.Objects.Single(o => o.Name == source.Name);
                Require(Find(drift).GetComponent<CuiGuang.LiveFlowDrift>()?.FieldOwner == Find(field) &&
                    Find(brush).GetComponent<CuiGuang.LiveFlowBrush>() != null && Find(field).Children.Count == 4,
                    "Built-in scripts or references missing from script-free export");
            }
            using var play = new PlaySession(scene);
            play.Start(null, root.FullName);
            var first = field.Children[0];
            var before = first.WorldPosition;
            play.Step(1f / 30);
            Require(first.WorldPosition != before && drift.WorldPosition == default,
                "Expected moving jet and stationary drift before readback");
            field.Enabled = brush.Enabled = false;
            play.Step(1f / 30);
            Require(scene.Objects.Count == initialCount && field.Get<FluidFieldComponent>() == null &&
                brush.Get<FluidEmitterComponent>() == null, "Leaked objects on disable");
            field.Enabled = brush.Enabled = true;
            play.Step(1f / 30);
            Require(scene.Objects.Count == initialCount + 4 && field.Children.Count == 4, "Failed to restart preset");

            foreach (var mode in Enum.GetValues<FluidDisplay>())
            {
                fields["Preset"] = mode.ToString();
                play.Scripts.Bind(scene, null);
                var surface = field.Get<FluidFieldComponent>();
                Require(surface is { Readback: true, Channel: 3 } && surface.Display == mode &&
                    surface.Vertical == (mode is not (FluidDisplay.Water or FluidDisplay.Tracks)) &&
                    surface.TrailsOnly == (mode == FluidDisplay.Tracks) &&
                    scene.Objects.Count == initialCount + (mode == FluidDisplay.Tracks ? 3 : 4) &&
                    field.Children.All(child => child.Get<FluidEmitterComponent>()?.Channel == 3) &&
                    brush.Get<FluidEmitterComponent>()?.Channel == 3, "Incorrect preset after reload " + mode);
            }
            play.Scripts.Stop();
            Require(RuntimeAssets.GameScripts(root.FullName).Length == 0 && !Directory.Exists(Path.Combine(assets.FullName, "Plugins")),
                "An engine behaviour installed files in the project");
            using var scripts = new ScriptLibrary(File.ReadAllBytes(typeof(PackageChecks).Assembly.Location));
            var qualified = Attach("CuiGuang.LiveFlowBrush");
            play.Scripts.Bind(scene, scripts);
            Require(brush.Name == "Project brush" && brush.Get<FluidEmitterComponent>() == null &&
                qualified.GetComponents<FluidEmitterComponent>().Length == 1 && field.Children.Count == 4,
                "Project overrides and engine behaviours did not coexist");
            play.Scripts.Stop();
            scene.RemoveObject(qualified);
            var nativeField = field.Add(new FluidFieldComponent());
            var nativeBrush = brush.Add(new FluidEmitterComponent());
            play.Scripts.Bind(scene, null);
            play.Scripts.Stop();
            Require(scene.Objects.Count == initialCount && field.GetComponents<FluidFieldComponent>().Single() == nativeField &&
                brush.GetComponents<FluidEmitterComponent>().Single() == nativeBrush, "Replaced a native component");
            Console.WriteLine("PASS built-in LiveFlow, script-free export, references, presets, restart and project overrides");
        }
        finally { root.Delete(recursive: true); }

        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
    }
}
