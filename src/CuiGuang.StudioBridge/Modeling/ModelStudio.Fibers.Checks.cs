using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    static void CheckFiberGeometry()
    {
        static void Verify(bool ok,string message)
        {
            if(!ok) throw new InvalidDataException("纤维造型检查失败 · "+message);
        }
        foreach(var kind in FiberPatterns)
        {
            var uv=new Vector2(-.125f,.0625f);
            float height=ModelTextile.Height(kind,uv);
            Verify(height is >=0 and <=1 && height==ModelTextile.Height(kind,uv+new Vector2(3,-2)),
                "高度场跨负 UV 平铺");
        }

        var sheet=new ModelDocument();
        sheet.AddPrimitive("plane",default);
        sheet.Mask.Add(0);
        var cloth=sheet.Clone();
        ModelTextileRelief.Apply(cloth,[0,1],TextileKind.Knit,.01f,4);
        cloth.Validate();
        Verify(cloth.Vertices.Count==289 && cloth.FaceCount==512 && cloth.Vertices[0]==sheet.Vertices[0]
            && cloth.Vertices.Max(p=>p.Y)-cloth.Vertices.Min(p=>p.Y)>.002f,"实际位移与遮罩");
        var partial=sheet.Clone();
        ModelTextileRelief.Apply(partial,[0],TextileKind.Terry,.01f,2);
        Verify(partial.Vertices[0]==sheet.Vertices[0] && partial.Vertices[2]==sheet.Vertices[2] &&
            partial.Vertices[3]==sheet.Vertices[3] && partial.Indices.Skip(3).Take(3).SequenceEqual(sheet.Indices.Skip(3)),
            "局部细分保留邻面和共边");

        // A copied UV seam is still one physical edge even on separate islands.
        var seam=new ModelDocument();
        seam.AddPrimitive("plane",default);
        seam.Separate([1]);
        for(int i=4;i<seam.UV.Count;i++) seam.UV[i]+=new Vector2(.21f,.33f);
        ModelTextileRelief.Apply(seam,[0,1],TextileKind.Yarn,.01f,2);
        Verify(seam.Vertices.Distinct().Count()==25,"跨 UV 缝保持闭合");

        sheet.Mask.Clear();
        var twin=sheet.Clone();
        ModelFiberFuzz.Add(sheet,[0,1],40,.05f,.004f,100);
        ModelFiberFuzz.Add(twin,[0,1],40,.05f,.004f,100);
        sheet.Validate();
        Verify(sheet.Vertices.Count>4 && sheet.Vertices.Any(p=>p.Y>.001f) &&
            sheet.Vertices.SequenceEqual(twin.Vertices) && sheet.Indices.SequenceEqual(twin.Indices),
            "可重复生成立体绒毛");
        try
        {
            ModelFiberFuzz.Add(sheet,[0,1],ModelDocument.MaxVertices,.05f,.004f,100);
            throw new Exception("未拒绝超限绒毛");
        }
        catch(Exception ex) when(ex is InvalidDataException or InvalidOperationException or ArgumentOutOfRangeException)
        {
            Verify(sheet.Vertices.SequenceEqual(twin.Vertices) && sheet.Indices.SequenceEqual(twin.Indices),
                "超限保留原网格");
        }
        Console.WriteLine("PASS yarn height, mask, local subdivision, UV seam and deterministic fiber geometry");
    }
}
