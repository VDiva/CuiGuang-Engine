using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    // Deliberately exclude pipe I/O, viewport binding and the Rust UI. This
    // tracks the cost of assembling the response to one non-structural undo.
    static int BenchmarkEditReplies()
    {
        const int warmup = 4, count = 20;
        var camera = new FlyCamera();
        foreach (var (size, selection, op) in new[] {
            (100,1,"layer"), (1000,1,"layer"), (5000,1,"layer"), (10000,1,"layer"),
            (5000,2,"layer"), (5000,100,"layer"), (5000,100,"reset"), (5000,100,"enabled"),
            (5000,100,"property") })
        {
            var doc = new StudioDocument();
            doc.Open("",true);
            var cube = World.Primitive("立方体");
            cube.Add(new MeshRendererComponent());
            while (doc.Scene.Objects.Count < size)
            {
                int i = doc.Scene.Objects.Count;
                var item = cube.Clone();
                item.Name = "Cube" + i;
                item.Position = new(i % 64,0,i / 64);
                doc.Scene.AddObject(item);
            }
            int id = size-1, layer = doc.Scene.Objects[id].Layer;
            var selected = Enumerable.Range(size-selection,selection).Reverse().ToArray();
            if (selection > 1) doc.Selected = id;
            var change = op == "property" ? JsonSerializer.SerializeToElement(new {
                    id, ids = selected, index = cube.Components.Count - 1, name = "CastShadows", value = "False" })
                : op == "enabled" ? JsonSerializer.SerializeToElement(new { id, ids = selected, value = false })
                : selection == 1 ? JsonSerializer.SerializeToElement(new { id, value = layer+1 })
                : JsonSerializer.SerializeToElement(new { id, ids = selected, value = layer+1 });
            var undo = JsonSerializer.SerializeToElement(new { op = "undo" });
            var times = new double[count];
            long allocated = 0, bytes = 0;
            for (int i = -warmup; i < count; i++)
            {
                doc.Change(op,change,camera);
                var edit = doc.TryTakeIncrementalIds(op,change) ?? throw new InvalidDataException("Missing edit delta.");
                _ = EncodeReply(doc.EditReply(edit,op,acceptLayers:true,acceptStates:true,acceptFlags:true),10);
                if (selected.Any(index => op switch {
                    "property" => ((MeshRendererComponent)doc.Scene.Objects[index].Components[^1]).CastShadows,
                    "enabled" => doc.Scene.Objects[index].Enabled,
                    "reset" => doc.Scene.Objects[index].Position != default,
                    _ => doc.Scene.Objects[index].Layer != layer+1
                })) throw new InvalidDataException("Failed edit: " + op);
                doc.History(false);
                var delta = doc.TryTakeIncrementalIds("undo",undo) ?? throw new InvalidDataException("Missing undo delta.");
                if (!delta.Updated.Take(selection).SequenceEqual(selected) ||
                    selection > 1 && (delta.Selection == null || !delta.Selection.SequenceEqual(selected)) ||
                    selected.Any(index => doc.Scene.Objects[index].Layer != layer || !doc.Scene.Objects[index].Enabled ||
                        !((MeshRendererComponent)doc.Scene.Objects[index].Components[^1]).CastShadows ||
                        doc.Scene.Objects[index].Position != new System.Numerics.Vector3(index % 64,0,index / 64)))
                    throw new InvalidDataException("Undo did not restore the expected state.");
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                string reply = EncodeReply(doc.EditReply(delta,"undo",acceptLayers:true,acceptStates:true,acceptFlags:true),10);
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (i < 0) continue;
                times[i] = elapsed;
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;
                bytes += Encoding.UTF8.GetByteCount(reply);
            }
            Array.Sort(times);
            string label = op switch {
                "reset" => "Reset100", "enabled" => "Enable100", "property" => "Flag100",
                _ => selection == 1 ? "Undo" : "Undo"+selection
            };
            Console.WriteLine(FormattableString.Invariant(
                $"{label} {size} p50={times[count/2-1]:F4} p95={times[(int)Math.Ceiling(.95*count)-1]:F4} ms B/op={allocated/count} utf8={bytes/count}"));
        }
        return 0;
    }
}
