using System.Text.Json;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    // Exercise only the material lookup. No device, image cache or project
    // database should be created by these checks.
    static void CheckThumbnailParents(string output)
    {
        string root = Directory.CreateDirectory(Path.Combine(output,"ThumbnailParents","A")).FullName;
        string other = Directory.CreateDirectory(Path.Combine(output,"ThumbnailParents","B")).FullName;
        static string Id() => Guid.NewGuid().ToString("N");
        static void Write(string path,string id,int padding=0)
        {
            File.WriteAllText(path,"{}");
            File.WriteAllText(path+".meta",JsonSerializer.Serialize(new { gUiD = Guid.Parse(id).ToString("D"), padding = new string('x',padding) }));
        }
        using var worker = new ThumbnailWorker();
        string absent = Path.Combine(other,"缺失.cgmat");
        if (ResourceFiles.ReadId(absent) != null) throw new InvalidDataException("Missing sidecar resolved");
        Directory.CreateDirectory(absent+".meta");
        try { _ = ResourceFiles.ReadId(absent); throw new Exception("Directory accepted as a sidecar"); }
        catch (InvalidDataException e) when (e.Message.Contains("元数据无效")) { }
        void Expect(string project,string id,string expected)
        {
            var result = worker.Parent(project,id);
            if (result != expected) throw new InvalidDataException($"Thumbnail parent {result} · expected {expected}");
        }
        void Reject(string id,string message)
        {
            try { worker.Parent(root,id); }
            catch (InvalidDataException e) when (e.Message.Contains(message)) { return; }
            throw new InvalidDataException("Thumbnail parent should reject " + id);
        }

        for (int i=0;i<5;i++) Write(Path.Combine(root,$"原件{i}.cgmat"),Id());
        var ordered = Directory.EnumerateFiles(root,"*.cgmat.meta").Select(p=>p[..^5]).ToArray();
        string first=ordered[0], last=ordered[^1], a=Id(), b=Id(), c=Id();
        Write(first,a,8192); // mixed-case key and metadata beyond the scene index limit
        Write(ordered[1],b);
        Write(ordered[2],b);
        Write(last,c);
        Expect(root,Guid.Parse(a).ToString("B"),first);
        Expect(root,b,ordered[1]); // first encounter in enumeration order
        Expect(root,c,last);
        Expect(root,b,ordered[2]); // scanning for c crossed the second occurrence
        Expect(root,a,first);

        string second = Path.Combine(other,"另一个项目.cgmat");
        Write(second,a);
        File.WriteAllText(second+".meta",JsonSerializer.Serialize(new { Guid=a }),System.Text.Encoding.Unicode);
        Expect(other,a,second);
        Expect(root,a,first);
        string replacement=Id();
        var stamp = File.GetLastWriteTimeUtc(first+".meta");
        Write(first,replacement,8192);
        File.SetLastWriteTimeUtc(first+".meta",stamp);
        Expect(root,replacement,first); // changed before the previous cursor
        Reject(a,"找不到");
        string moved = Path.Combine(Directory.CreateDirectory(Path.Combine(root,"移动")).FullName,"新位置.cgmat");
        File.Move(first,moved);
        File.Move(first+".meta",moved+".meta");
        Write(first,a);
        Expect(root,replacement,moved);
        Expect(root,a,first);

        File.WriteAllText(first+".meta","{");
        Reject(a,"元数据无效"); // corrupt cached link is reported, not silently discarded
        Write(first,a);
        Expect(root,a,first);
        File.Delete(first);
        Reject(a,"找不到"); // orphan metadata
        Write(first,a,1024*1024);
        Reject(a,"找不到");
        Write(first,a);
        Expect(root,a,first);
        Console.WriteLine("PASS thumbnail material parents, order, duplicate IDs, root switch, moves, stale and invalid metadata");
    }
}
