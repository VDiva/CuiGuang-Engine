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
        string db=Directory.CreateDirectory(Path.Combine(doc.ProjectRoot,"Assets","Resources")).FullName;
        File.WriteAllText(Path.Combine(db,"Sword.asset"),"""{"type":"Item","fields":{"damage":9}}""");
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
        Console.WriteLine("PASS array, nested List inspector edits, ScriptableObject selection and undo");
    }
}
