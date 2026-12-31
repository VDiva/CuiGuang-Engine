using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.Runtime;
using CuiGuang;

static class DataChecks
{
    public static void Run(string folder,List<string> logs)
    {
        string root=Path.Combine(folder,"Data");
        string resources=Directory.CreateDirectory(Path.Combine(root,"Assets","Resources","Items")).FullName;
        string weapons=Directory.CreateDirectory(Path.Combine(root,"Assets","Inventory","Weapons")).FullName;
        string source=Path.Combine(root,"Assets","Inventory.cs");
        File.WriteAllText(source,"""
            using System.Collections.Generic;
            using CuiGuang.Runtime;
            [System.Serializable] public class Loot
            {
                [Serialize] int amount;
                public GameObject owner;
                public int Count => amount;
            }
            [AssetMenu(MenuName="道具/配置")] public class ItemDef : DataAsset
            {
                public int damage;
                public int[] costs;
                public int loaded;
                void OnEnable() { loaded=damage+1; }
            }
            public class Inventory : Behaviour
            {
                [Serialize] List<Loot> loot;
                [Serialize] ItemDef item;
                [Serialize] ItemDef secondary;
                public Vector2 origin;
                public Transform[] points;
                public GameObject selected;
                [Serialize] float factor;
                void Awake()
                {
                    var template=Resources.Load<ItemDef>("Items/Sword");
                    if(item==template && template.loaded==43 && item.costs[1]==9 && template.name=="Sword" &&
                        loot.Count==1 && loot[0].Count==5 && loot[0].owner==gameObject &&
                        points[0].Owner==gameObject && origin.Y==17 && Resources.LoadAll<ItemDef>("Items").Length==1 &&
                        JsonUtility.FromJson<Loot>(JsonUtility.ToJson(loot[0])).Count==5 &&
                        DataAsset.CreateInstance<ItemDef>().loaded==1) Debug.Log("Inventory OK");
                    const string id="941fa51c25094202aaf889e99536b6d4";
                    var axe=Resources.Load<ItemDef>(@"Assets\Inventory\Weapons\Axe");
                    if (axe!=null && axe==secondary && axe.name=="Axe" && axe.loaded==19 && axe.costs[0]==6 &&
                        axe==Resources.Load<ItemDef>("Inventory/Weapons/Axe.asset") &&
                        axe==Resources.Load<ItemDef>("Axe") && axe==Resources.Load<ItemDef>(id) &&
                        Resources.LoadAll<ItemDef>("Inventory/Weapons").Length==1 &&
                        Resources.LoadAll<ItemDef>("").Length==2) Debug.Log("Global item OK");
                    factor = 2;
                    origin.X = 42;
                }
                void Update()
                {
                    if (selected != null && loot[0].owner == selected && item == secondary)
                        gameObject.Position = new Vector3(loot[0].Count * factor, origin.X, origin.Y);
                }
            }
            """);
        File.WriteAllText(Path.Combine(resources,"Sword.asset"),"""{"type":"ItemDef","fields":{"damage":42,"costs":[2,9]}}""");
        File.WriteAllText(Path.Combine(weapons,"Axe.asset"),"""{"type":"ItemDef","fields":{"damage":18,"costs":[6,10]}}""");
        File.WriteAllText(Path.Combine(weapons,"Axe.asset.meta"),"""{"Guid":"941fa51c25094202aaf889e99536b6d4"}""");
        var c=GameCompiler.Compile([source]);
        if(c.Assembly==null) throw new Exception(string.Join("\n",c.Issues.Select(x=>x.Message)));
        using var library=new ScriptLibrary(c.Assembly);
        var scene=new Scene();
        var actor=new GameObject("Hero");
        scene.Objects.Add(actor);
        var spec=actor.Add(new ScriptComponent{ClassName="Inventory"});
        spec.Fields["item"]="@a:Items/Sword";
        spec.Fields["secondary"]="@a:Assets/Inventory/Weapons/Axe.asset";
        spec.Fields["loot"]="[{\"amount\":5,\"owner\":\""+ScriptLibrary.Reference(actor)+"\"}]";
        spec.Fields["origin"]="{\"x\":2,\"y\":17}";
        spec.Fields["points"]="[\""+ScriptLibrary.Reference(actor,true)+"\"]";
        scene.DuplicateTree(actor);
        string stage=Directory.CreateDirectory(Path.Combine(folder,"exported-data")).FullName;
        RuntimeAssets.Export(scene,root,stage);
        foreach(string path in new[]{root,stage})
        {
            int before=logs.Count;
            using var game=new PlaySession(scene.Clone());
            game.Start(library,path);
            foreach(string message in new[]{"Inventory OK","Global item OK"})
                if(logs.Skip(before).Count(x=>x==message)!=2)
                    throw new Exception($"Missing '{message}' for both cloned inventories at {path}: {string.Join(", ",logs.Skip(before))}");
            CheckLiveFields(game);
        }
        Console.WriteLine("PASS  nested private fields, List, array remap, JsonUtility, DataAsset assets, live field edits and export");
        QueryChecks.Run();
    }

    static void CheckLiveFields(PlaySession game)
    {
        var scripts = game.Scripts;
        var actor = game.Scene.Objects[0];
        var spec = actor.Get<ScriptComponent>()!;
        var instance = actor.GetComponent<Behaviour>();
        var target = ScriptLibrary.Reference(game.Scene.Objects[1]);
        if (!scripts.TryReadField(spec, "factor", out var factor) || factor != "2" || spec.Fields.ContainsKey("factor"))
            throw new Exception("Reading a live field must preserve serialized defaults");
        scripts.ApplyField(spec, "factor", "3");
        scripts.ApplyField(spec, "selected", target);
        scripts.ApplyField(spec, "item", spec.Fields["secondary"]);
        var loot = "[{\"amount\":7,\"owner\":\"" + target + "\"}]";
        scripts.ApplyField(spec, "loot", loot);
        try
        {
            scripts.ApplyField(spec, "loot", loot.Replace(target, "@g:missing"));
            throw new Exception("Missing nested reference was accepted");
        }
        catch (InvalidDataException) { }
        game.Step(.02f);
        if (actor.GetComponent<Behaviour>() != instance || actor.Position != new System.Numerics.Vector3(21, 42, 17) ||
            spec.Fields["loot"] != loot || spec.Fields["factor"] != "3" || game.Scene.Objects[1].Position != default)
            throw new Exception("Live edits must retain the instance, unrelated fields and other objects");

        var unbound = new ScriptComponent();
        scripts.ApplyField(unbound, "factor", "4");
        if (unbound.Fields["factor"] != "4" || scripts.TryReadField(unbound, "factor", out _))
            throw new Exception("Unbound scripts should only update their serialized values");
    }
}
