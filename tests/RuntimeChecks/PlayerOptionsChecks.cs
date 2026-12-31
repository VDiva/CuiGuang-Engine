using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Core.Audio;
using CuiGuang.Runtime;

internal static class PlayerOptionsChecks
{
    internal static void Run(string directory, Action<bool,string> check)
    {
        var db = ProjectDatabase.Create(Path.Combine(directory, "PlayerOptions"));
        var root = db.Root;
        string saves = Path.Combine(directory,"LocalSaves");
        var settings = new ProjectSettings
        {
            Input = new() { Actions = [
                new("Grab","LeftShift+E,JoystickButton2","抓绳"),
                new("MoveLeft","J"), new("Dash","double:R"), new("Pause","hold:P")
            ] },
            AudioMix = new(.5f,0,.75f,1)
        };
        settings.Save(root);
        check(settings == ProjectSettings.Load(root),"action map and audio bus defaults round trip");
        var output = Directory.CreateDirectory(Path.Combine(directory,"PlayerOptionsExport")).FullName;
        RuntimeAssets.ExportGameData(World.Create(true),root,output,null);
        check(ProjectSettings.Load(output) == settings,"action map and mixer included in game data");
        foreach (var invalid in new ProjectSettings[]
        {
            settings with { Input = new() { Actions = [new("Jump","E"),new("jump","Space")] } },
            settings with { Input = new() { Actions = [new("Bad","NoSuchControl")] } },
            settings with { AudioMix = new(1.2f) }
        })
        {
            try { invalid.Save(root); throw new Exception("invalid options saved"); }
            catch (InvalidDataException) { check(ProjectSettings.Load(root) == settings,"invalid player option leaves project unchanged"); }
        }
        using (var play = new PlaySession(World.Create(true)) {SaveDirectory=saves})
        {
            play.Start(projectRoot:output);
            Input.Sample(["J","E"],default,[]);
            check(Input.GetAxis("Horizontal")==-1 && !Input.GetButton("Grab"),"movement override and partial chord");
            Input.Sample(["LeftShift","E"],default,[]);
            check(Input.GetButtonDown("Grab") && Input.GetButton("Grab"),"complete project chord");
            Input.Sample(["$touch/Grab"],default,[]);
            check(Input.GetButton("Grab") && !Input.GetButtonDown("Grab"),"touch takeover without duplicate press");
            Input.Sample([],default,[new(0,PadButtons.X)]);
            check(Input.GetButton("Grab") && !Input.GetButtonUp("Grab"),"gamepad alternative without spurious release");
            Input.Sample(["R"],default,[]);
            check(Input.GetButtonUp("Grab") && !Input.GetButton("Dash"),"release from any device and first tap");
            play.Step(.05f);
            Input.Sample([],default,[]);
            Input.Sample(["R","P"],default,[]);
            check(Input.GetButtonDown("Dash") && !Input.GetButton("Pause"),"double tap");
            for(int i=0;i<5;i++) { play.Step(.1f); Input.Sample(["P"],default,[]); }
            check(Input.GetButtonDown("Pause"),"timed hold");
            Input.RebindButton("Grab",KeyCode.M);
            Input.BindButton("MoveLeft",KeyCode.G);
            check(play.Mixer.Gain(AudioBus.Music)==0 && play.Mixer.Gain(AudioBus.Sfx)==.375f,"independent mixer buses");
        }
        using (var play = new PlaySession(World.Create(true)) {SaveDirectory=saves})
        {
            play.Start(projectRoot:root);
            Input.Sample(["M","G"],default,[]);
            check(Input.GetButtonDown("Grab") && Input.GetAxis("Horizontal")==0 &&
                Input.GetBinding("Grab")=="M","player rebind persists independently of a temporary binding");
            Input.ResetBinding("Grab");
        }
        using (var play = new PlaySession(World.Create(true)) {SaveDirectory=saves})
        {
            play.Start(projectRoot:root);
            check(Input.GetBinding("Grab")=="LeftShift+E,JoystickButton2","reset restores project binding on restart");
        }
    }
}
