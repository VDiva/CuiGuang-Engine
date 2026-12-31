using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

internal static class TilePainting
{
    // The plane is local XY, including transforms inherited from the whole hierarchy.
    public static (int X,int Y)? Cell(GameObject owner, TilemapComponent map, FlyCamera camera,
        float aspect, float x, float y)
    {
        if (!Matrix4x4.Invert(owner.World,out var inverse)) return null;
        var origin = Vector3.Transform(camera.RayOrigin(x,y,aspect),inverse);
        var ray = Vector3.TransformNormal(camera.Ray(x,y,aspect),inverse);
        if (Math.Abs(ray.Z) < 1e-8f) return null;
        float distance = -origin.Z / ray.Z;
        if (distance < 0) return null;
        var hit = (origin + distance * ray) / map.TileSize;
        return hit.X >= 0 && hit.X < map.Width && hit.Y >= 0 && hit.Y < map.Height
            ? ((int)hit.X,(int)hit.Y) : null;
    }

    public static bool Paint(TilemapComponent map, int layer, int tile, string tool, bool connect,
        IReadOnlyList<(int X,int Y)?> samples)
    {
        if ((uint)layer >= map.Layers) throw new InvalidOperationException("画笔图层超出地图范围。");
        if (tool is not ("brush" or "fill" or "rect" or "erase")) throw new InvalidDataException("无效的地图笔刷。");
        if (tile < 0 || tile + (connect ? 15L : 0L) >= map.Columns * map.Rows)
            throw new InvalidDataException(connect ? "自动拼接需要从起始编号连续的 16 张图块。" : "瓦片编号超出图集。");
        int replacement = tool == "erase" ? -1 : tile;
        bool Inside(int x,int y) => (uint)x < map.Width && (uint)y < map.Height;
        var cells = new HashSet<(int X,int Y)>();
        var points = samples.OfType<(int X,int Y)>().ToArray();
        if (points.Length == 0) return false;
        var first = points[0];
        var last = points[^1];
        if (tool == "rect")
        {
            for(int y=Math.Min(first.Y,last.Y);y<=Math.Max(first.Y,last.Y);y++)
            for(int x=Math.Min(first.X,last.X);x<=Math.Max(first.X,last.X);x++)
                cells.Add((x,y));
        }
        else if (tool == "fill")
        {
            int previous = map.GetTile(first.X,first.Y,layer);
            var queue = new Queue<(int X,int Y)>();
            void Enqueue(int x,int y)
            {
                if (Inside(x,y) && map.GetTile(x,y,layer)==previous && cells.Add((x,y))) queue.Enqueue((x,y));
            }
            Enqueue(first.X,first.Y);
            while(queue.TryDequeue(out var p))
            {
                Enqueue(p.X-1,p.Y); Enqueue(p.X+1,p.Y); Enqueue(p.X,p.Y-1); Enqueue(p.X,p.Y+1);
            }
        }
        else
        {
            // Fill sampling gaps without bridging two strokes across the map boundary.
            (int X,int Y)? previous = null;
            int budget = 1_048_576;
            foreach (var next in samples)
            {
                if (next is not {} b) {previous = null; continue;}
                var a = previous ?? b;
                int steps = Math.Max(1,Math.Max(Math.Abs(a.X-b.X),Math.Abs(a.Y-b.Y)));
                if ((budget-=steps) < 0) throw new InvalidDataException("单笔路径过长，请分段绘制。");
                cells.Add(a);
                for (int i=1;i<=steps;i++) cells.Add((a.X+(int)MathF.Round((b.X-a.X)*(float)i/steps),
                    a.Y+(int)MathF.Round((b.Y-a.Y)*(float)i/steps)));
                previous = b;
            }
        }
        int version = map.Version;
        foreach(var cell in cells) map.SetTile(cell.X,cell.Y,replacement,layer);
        if (connect)
        {
            bool Same(int x,int y) => Inside(x,y) && (uint)(map.GetTile(x,y,layer)-tile) < 16;
            var affected = new HashSet<(int X,int Y)>(cells);
            foreach(var (x,y) in cells)
            {
                affected.Add((x-1,y)); affected.Add((x+1,y)); affected.Add((x,y-1)); affected.Add((x,y+1));
            }
            foreach(var (x,y) in affected)
            {
                if(!Same(x,y)) continue;
                int mask = (Same(x,y+1)?1:0) | (Same(x+1,y)?2:0) | (Same(x,y-1)?4:0) | (Same(x-1,y)?8:0);
                map.SetTile(x,y,tile+mask,layer);
            }
        }
        return map.Version != version;
    }
}

internal sealed partial class StudioDocument
{
    internal bool PaintTiles(JsonElement request, FlyCamera camera, float aspect)
    {
        int id = request.GetProperty("id").GetInt32();
        if ((uint)id >= Scene.Objects.Count || id != Selected || Scene.Objects[id].GetComponent<TilemapComponent>() is not {} map)
            throw new InvalidOperationException("请选择一个瓦片地图。");
        var path = request.GetProperty("samples");
        if (path.GetArrayLength() > 8192) throw new InvalidDataException("单笔路径过长。");
        var points = path.EnumerateArray().Select(p=>TilePainting.Cell(Scene.Objects[id],map,camera,aspect,
            p[0].GetSingle(),p[1].GetSingle())).ToList();
        var before = Capture(true);
        try
        {
            if (!TilePainting.Paint(map,request.GetProperty("layer").GetInt32(),request.GetProperty("tile").GetInt32(),
                request.GetProperty("tool").GetString() ?? "",request.GetProperty("connect").GetBoolean(),points)) return false;
            Commit(before);
            return true;
        }
        catch { Restore(before); throw; }
    }
}

static partial class Program
{
    sealed partial class Viewport
    {
        int tileOwner = -1;
        (int X,int Y)? tileCursor, tileStart;
        string tileTool = "";

        void TrackTile(JsonElement data)
        {
            tileOwner = data.GetProperty("id").GetInt32();
            tileCursor = tileStart = null;
            framePending = handlesDirty = true;
            if (width<=0 || height<=0 || tileOwner < 0 || game || session!=null || doc.Selected != tileOwner ||
                doc.Object.GetComponent<TilemapComponent>() is not {} map) return;
            (int X,int Y)? Pick(string name) =>
                data.TryGetProperty(name,out var p) && p.ValueKind==JsonValueKind.Array ?
                TilePainting.Cell(doc.Object,map,camera,(float)width/height,p[0].GetSingle(),p[1].GetSingle()) : null;
            tileCursor = Pick("point");
            tileStart = Pick("start");
            tileTool = data.TryGetProperty("tool",out var tool) ? tool.GetString() ?? "" : "";
        }
    }
}
