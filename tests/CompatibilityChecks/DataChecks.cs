using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.Runtime;
using U = UnityEngine;

static class DataChecks
{
    public static void Run(string folder,List<string> logs)
    {
        string root=Path.Combine(folder,"Data");
        string resources=Directory.CreateDirectory(Path.Combine(root,"Assets","Resources","Items")).FullName;
        string source=Path.Combine(root,"Assets","Inventory.cs");
        File.WriteAllText(source,"""
            using System.Collections.Generic;
            using UnityEngine;
            [System.Serializable] public class Loot
            {
                [SerializeField] int amount;
                public GameObject owner;
                public int Count => amount;
            }
            [CreateAssetMenu(menuName="道具/配置")] public class ItemDef : ScriptableObject
            {
                public int damage;
                public int[] costs;
                public int loaded;
                void OnEnable() { loaded=damage+1; }
            }
            public class Inventory : MonoBehaviour
            {
                [SerializeField] List<Loot> loot;
                [SerializeField] ItemDef item;
                public Vector2 origin;
                public Transform[] points;
                void Awake()
                {
                    var template=Resources.Load<ItemDef>("Items/Sword");
                    if(item==template && template.loaded==43 && item.costs[1]==9 && template.name=="Sword" &&
                        loot.Count==1 && loot[0].Count==5 && loot[0].owner==gameObject &&
                        points[0].gameObject==gameObject && origin.y==17 && Resources.LoadAll<ItemDef>("Items").Length==1 &&
                        JsonUtility.FromJson<Loot>(JsonUtility.ToJson(loot[0])).Count==5 &&
                        ScriptableObject.CreateInstance<ItemDef>().loaded==1) Debug.Log("Inventory OK");
                }
            }
            """);
        File.WriteAllText(Path.Combine(resources,"Sword.asset"),"""{"type":"ItemDef","fields":{"damage":42,"costs":[2,9]}}""");
        var c=GameCompiler.Compile([source]);
        if(c.Assembly==null) throw new Exception(string.Join("\n",c.Issues.Select(x=>x.Message)));
        using var library=new ScriptLibrary(c.Assembly);
        var scene=new Scene();
        var actor=new GameObject("Hero");
        scene.Objects.Add(actor);
        var spec=actor.Add(new ScriptComponent{ClassName="Inventory"});
        spec.Fields["item"]="@a:Items/Sword";
        spec.Fields["loot"]="[{\"amount\":5,\"owner\":\""+ScriptLibrary.Reference(actor)+"\"}]";
        spec.Fields["origin"]="{\"x\":2,\"y\":17}";
        spec.Fields["points"]="[\""+ScriptLibrary.Reference(actor,true)+"\"]";
        scene.DuplicateTree(actor);
        string stage=Directory.CreateDirectory(Path.Combine(folder,"exported-data")).FullName;
        RuntimeAssets.Export(scene,root,stage);
        foreach(string path in new[]{root,stage})
        {
            int before=logs.Count(x=>x=="Inventory OK");
            using var game=new PlaySession(scene.Clone());
            game.Start(library,path);
            if(logs.Count(x=>x=="Inventory OK")-before!=2) throw new Exception("List, clone or asset binding failed at "+path);
        }
        Console.WriteLine("PASS  nested private fields, List, array remap, JsonUtility, ScriptableObject assets and export");
        QueryChecks.Run();
    }
}
