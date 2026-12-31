using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckStructuredFields(string output)
    {
        var doc=new StudioDocument();
        doc.CreateProject(Path.Combine(output,"Collections"));
        string file=Path.Combine(doc.ProjectRoot,"Assets","Scripts","ItemList.cs");
        void Asset(string name,string contents="""{"type":"Item","fields":{"damage":9}}""")
        {
            string path=Path.Combine(doc.ProjectRoot,"Assets",name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,contents);
        }
        Asset("Resources/Sword.asset");
        Asset("Items/Axe.v2.asset");
        Asset("One/Resources/Twin.asset");
        Asset("Two/Resources/Twin.asset");
        Asset("Resources/Shield.asset");
        Asset("Inventory/Shield.asset");
        Asset("Resources/Items/Spear.asset");
        Asset("Items/Spear.asset");
        Asset("Items/Editor/Dev.asset");
        Asset(".hidden/Secret.asset");
        Asset("Items/Other.asset","""{"type":"Other","fields":{}}""");
        Asset("Items/Broken.asset","""{"type":"Item"}""");
        File.WriteAllText(file,"""
            using System.Collections.Generic;
            using UnityEngine;
            [System.Serializable] public class Loot
            {
                [SerializeField] int amount=2;
                public Transform owner;
            }
            public class Item : ScriptableObject { public int damage; }
            public class ItemList : MonoBehaviour
            {
                public List<Loot> drops=new List<Loot>();
                public int[] levels={1,3,5};
                public Item item;
            }
            """);
        void Change(string op,object data)=>doc.Change(op,JsonSerializer.SerializeToElement(data),new FlyCamera());
        Change("create",new {shape="empty"});
        Change("attachScript",new {path=file});
        void Edit(string name,string value)=>Change("property",new {index=0,name,value});
        Edit("drops.Size","2");Edit("drops[1].amount","12");Edit("levels[1]","4");Edit("item","Sword");
        var spec=doc.Object.Get<ScriptComponent>()!;
        using var parsed=JsonDocument.Parse(spec.Fields["drops"]);
        if(parsed.RootElement[0].GetProperty("amount").GetInt32()!=2 || parsed.RootElement[1].GetProperty("amount").GetInt32()!=12 ||
            spec.Fields["item"]!="@a:Sword" || spec.Fields["levels"]!="[1,4,5]") throw new InvalidDataException("collection fields");
        doc.History(false);
        if(doc.Object.Get<ScriptComponent>()!.Fields.ContainsKey("item")) throw new InvalidDataException("undo asset change");
        JsonElement Snapshot()=>JsonSerializer.SerializeToElement(doc.Message("changed","test"));
        var options=Snapshot().GetProperty("references").GetProperty("asset:ScriptableObject:Item").Deserialize<string[]>()!;
        const string axe="Assets/Items/Axe.v2.asset";
        if (!options.ToHashSet().SetEquals(["（无）","Sword",axe,"Assets/One/Resources/Twin.asset","Assets/Two/Resources/Twin.asset",
            "Assets/Resources/Shield.asset","Assets/Inventory/Shield.asset","Assets/Resources/Items/Spear.asset","Assets/Items/Spear.asset"]) ||
            options.Length!=9) throw new InvalidDataException("ScriptableObject paths, duplicates or excluded files");
        Edit("item",axe);
        var field=Snapshot().GetProperty("nodes")[doc.Selected].GetProperty("properties")[0]
            .GetProperty("fields").EnumerateArray().Single(p=>p.GetProperty("name").GetString()=="item");
        if (doc.Object.Get<ScriptComponent>()!.Fields["item"]!="@a:"+axe || field.GetProperty("value").GetString()!=axe)
            throw new InvalidDataException("explicit asset selection");
        try { Edit("item","Twin"); throw new Exception("ambiguous asset accepted"); }
        catch (InvalidDataException) { }
        Console.WriteLine("PASS array, nested List inspector edits, Resources aliases, explicit ScriptableObject paths and undo");
    }
}
