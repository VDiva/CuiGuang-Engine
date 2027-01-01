using System.Numerics;
using CuiGuang;
using CuiGuang.Core;

static partial class SpatialBench
{
    static void CheckTerrainRows()
    {
        static void Verify(TilemapComponent map)
        {
            var expected = new List<(Vector2,Vector2)>();
            for (int y = 0; y < map.Height; y++)
            {
                int left = -1;
                for (int x = 0; x <= map.Width; x++)
                {
                    if (x < map.Width && map.GetTile(x,y,map.SolidLayer) >= 0)
                    {
                        if (left < 0) left = x;
                    }
                    else if (left >= 0)
                    {
                        expected.Add((new((left+x)*.5f,y+.5f),new(x-left,1)));
                        left = -1;
                    }
                }
            }
            Require(map.SolidRuns().SequenceEqual(expected), "Incremental solid rows changed tile order or dimensions");
        }

        var source = Columns(new GameObject("columns"),32);
        source.Layers = 2;
        var old = source.SolidRuns();
        int version = source.Version, revision = source.CollisionRevision;
        source.SetTile(0,0,7);
        source.SetTile(1,0,2,1);
        Require(source.Version != version && ReferenceEquals(source.SolidRuns(),old) && revision == source.CollisionRevision,
            "Art edits must refresh visuals and preserve occupied runs");
        var clone = (TilemapComponent)source.Clone();
        clone.SetTile(0,0,-1);
        Verify(clone);
        Verify(source);
        Require(clone.TerrainCollider != source.TerrainCollider && old.Length == 512 &&
            old[0].Center == new Vector2(.5f,.5f), "Tile clone shared collision state");

        var random = new Random(251);
        for (int round = 0; round < 64; round++)
        {
            for (int i = 0; i <= round%6; i++)
                source.SetTile(random.Next(source.Width),random.Next(source.Height),random.Next(-1,2),random.Next(2));
            if (round%9 == 0) source.SolidLayer ^= 1;
            if (round == 24) source.Resize(41,28,2);
            if (round == 45) source.Clear();
            Verify(source);
        }
        Require(old[0].Center == new Vector2(.5f,.5f), "Edited a previously published tile snapshot");
    }

    static void CheckTerrainReuse()
    {
        var scene = new Scene();
        var floor = new GameObject("floor");
        Columns(floor,32);
        scene.AddObject(floor);
        var actor = new GameObject("box") { Position = new(.5f,32.5f,0) };
        var body = actor.Add(new Rigidbody2DComponent());
        actor.Add(new Collider2DComponent());
        scene.AddObject(actor);
        int entered = 0, exited = 0;
        using var play = new PlaySession(scene);
        play.ContactEntered2D += (a,_,_) => { if (a == actor) entered++; };
        play.ContactExited2D += (a,_,_) => { if (a == actor) exited++; };
        play.Start();
        for (int i = 0; i < 9; i++)
        {
            actor.Enabled = i%2 == 0;
            play.Step(Time.fixedDeltaTime);
            Require(!actor.Enabled || body.Grounded, "Re-enabled actor missed contact");
        }
        Require(play.Physics2D.TileOrderBuilds == 1 && entered == 5 && exited == 4,
            "Temporary inactivity dropped reusable terrain or contact phases");

        // An exit handler can move a distant body into the map before the
        // next substep. The swept bounds shortcut must not suppress re-entry.
        void Teleport(GameObject a, GameObject other, bool trigger)
        {
            if (a != actor) return;
            actor.Position = new(.5f,32.45f,0);
            body.Velocity = default;
        }
        play.ContactExited2D += Teleport;
        actor.Position = new(1024,32,0);
        body.Velocity = new(75,0);
        play.Step(Time.fixedDeltaTime);
        Require(body.Grounded && exited == 5 && entered == 6,"Lost substep contact after exit callback");
        play.ContactExited2D -= Teleport;
        actor.Enabled = false;
        play.Step(Time.fixedDeltaTime);
        actor.Enabled = true;
        actor.Position = new(.5f,33.2f,0);
        body.Velocity = new(0,-75);
        play.Step(Time.fixedDeltaTime);
        Require(body.Grounded && actor.Position.Y >= 32.49f,"Fast body crossed tile boundary");
    }

    static void CheckFocus()
    {
        var scene = new Scene();
        var controls = new GameObject("input");
        var events = controls.Add(new UiControllerComponent { Kind = UiControllerKind.EventSystem });
        var module = controls.Add(new UiControllerComponent { Kind = UiControllerKind.StandaloneInputModule, Enabled = false });
        scene.AddObject(controls);
        var clicks = new List<string>();
        GameObject Button(string name)
        {
            var owner = new GameObject(name);
            owner.Add(new HudComponent { Kind = HudKind.Button, OnlyOnWin = true });
            var button = owner.Add(new HudComponent { Kind = HudKind.Button, Click = GameAction.AddScore });
            button.Clicked += () => clicks.Add(name);
            scene.AddObject(owner);
            return owner;
        }
        var first = Button("first");
        var middle = Button("middle");
        var group = middle.Add(new UiControllerComponent { Kind = UiControllerKind.CanvasGroup, Interactable = false });
        var slider = new GameObject("slider");
        var widget = new UiWidget { Kind = UiKind.Slider, Value = 4, WholeNumbers = true, Max = 10 };
        slider.Add(new HudComponent { Kind = HudKind.Progress, Widget = widget });
        scene.AddObject(slider);
        var last = Button("last");
        using var game = new PlaySession(scene);
        game.Start();
        last.ScriptId = events.FirstSelected = "last";
        void Press(params string[] keys)
        {
            Input.Sample([],default,[]);
            Input.Sample(keys,default,[]);
            UiInput.Navigation(game);
        }
        try
        {
            Press("Enter");
            Require(clicks.Count == 0,"Disabled input module handled submission");
            module.Enabled = true;
            Press("Enter");
            Press("Tab","Enter");
            Press("Left","Enter");
            Require(clicks.SequenceEqual(["last","first","last"]),"Initial control or wrapping changed");
            Press("Tab");
            Press("Tab");
            Press("Right");
            Require(widget.Value == 5,"Slider focus or arrow increment changed");
            Press("Left");
            Press("Tab","Enter");
            Require(widget.Value == 4 && clicks.Count == 4 && clicks[^1] == "last","Slider consumed Tab");
            last.Enabled = false;
            Press("Enter");
            group.Interactable = true;
            Press("Tab","Enter");
            middle.Enabled = false;
            Press("Down","Enter");
            Require(clicks.Skip(4).SequenceEqual(["first","middle","first"]),"Disabled focus or CanvasGroup not rechecked");
            scene.RemoveObject(first);
            Press("Right");
            Require(widget.Value == 4,"Missing focus should select the first valid widget");
            Press("Right");
            Require(widget.Value == 5,"Removed focus did not recover");
        }
        finally { Input.Sample([],default,[]); }
    }
}
