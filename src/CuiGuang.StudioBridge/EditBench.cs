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
        foreach (var (size, selection) in new[] { (100,1), (1000,1), (5000,1), (10000,1), (5000,2), (5000,100) })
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
            var change = selection == 1 ? JsonSerializer.SerializeToElement(new { id, value = layer+1 })
                : JsonSerializer.SerializeToElement(new { id, ids = selected, value = layer+1 });
            var undo = JsonSerializer.SerializeToElement(new { op = "undo" });
            var times = new double[count];
            long allocated = 0, bytes = 0;
            for (int i = -warmup; i < count; i++)
            {
                doc.Change("layer",change,camera);
                var edit = doc.TryTakeIncrementalIds("layer",change) ?? throw new InvalidDataException("Missing layer delta.");
                _ = EncodeReply(doc.NodeUpdatedMessage(edit.Updated,selectionIds:edit.Selection),10);
                if (doc.Scene.Objects[id].Layer != layer+1) throw new InvalidDataException("Layer edit failed.");
                doc.History(false);
                var delta = doc.TryTakeIncrementalIds("undo",undo) ?? throw new InvalidDataException("Missing undo delta.");
                if (!delta.Updated.SequenceEqual(selected) ||
                    selection > 1 && (delta.Selection == null || !delta.Selection.SequenceEqual(selected)) ||
                    selected.Any(index => doc.Scene.Objects[index].Layer != layer))
                    throw new InvalidDataException("Undo did not restore the expected layer.");
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                string reply = EncodeReply(doc.NodeUpdatedMessage(delta.Updated,selectionIds:delta.Selection,
                    resetSelection:true),10);
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (i < 0) continue;
                times[i] = elapsed;
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;
                bytes += Encoding.UTF8.GetByteCount(reply);
            }
            Array.Sort(times);
            string label = selection == 1 ? "Undo" : "Undo"+selection;
            Console.WriteLine(FormattableString.Invariant(
                $"{label} {size} p50={times[count/2-1]:F4} p95={times[(int)Math.Ceiling(.95*count)-1]:F4} ms B/op={allocated/count} utf8={bytes/count}"));
        }
        return 0;
    }
}
