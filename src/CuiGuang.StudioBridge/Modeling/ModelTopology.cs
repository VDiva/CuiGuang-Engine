using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelDocument
{
    public ModelWeight MixWeight(int a,int b,float t)
    {
        var left=Weights[a];var right=Weights[b];
        Span<int> ids=stackalloc int[16];Span<float> w=stackalloc float[16];
        w.Clear();
        for(int i=0;i<left.Count;i++){ids[i]=left.Joint(i);w[i]=left.Weight(i)*(1-t);}
        for(int i=0;i<right.Count;i++){ids[i+8]=right.Joint(i);w[i+8]=right.Weight(i)*t;}
        return ModelWeight.From(ids,w);
    }

    // Cut the connected shell with a plane perpendicular to the picked edge.
    // Share intersection vertices across triangles and retain face winding.
    public void RingCut((int A,int B) edge,float fraction)
    {
        if(fraction is <=0 or >=1 || !float.IsFinite(fraction))throw new InvalidOperationException("请在边的两个端点之间切分。");
        int first=Indices.IndexOf(edge.A)/3;
        var n=Vertices[edge.B]-Vertices[edge.A];
        if(n.LengthSquared()<1e-12f)throw new InvalidOperationException("不能切分零长度边。");
        var anchor=Vector3.Lerp(Vertices[edge.A],Vertices[edge.B],fraction);
        float tolerance=n.Length()*1e-6f;
        n=Vector3.Normalize(n);
        var split=new Dictionary<(int,int),int>();
        int Intersection(int a,int b,float da,float db)
        {
            if(Math.Abs(da)<=tolerance)return a;
            if(Math.Abs(db)<=tolerance)return b;
            if(split.TryGetValue(Edge(a,b),out int i))return i;
            i=Vertices.Count;CheckSize(i+1,FaceCount);
            float t=da/(da-db);
            Vertices.Add(Vector3.Lerp(Vertices[a],Vertices[b],t));
            UV.Add(Vector2.Lerp(UV[a],UV[b],t));Weights.Add(MixWeight(a,b,t));
            split[Edge(a,b)]=i;return i;
        }
        var polygon=new int[5];
        var ids=new int[3];var side=new float[3];
        foreach(int face in PartFaces(first))
        {
            for(int k=0;k<3;k++)
            {
                ids[k]=Indices[face*3+k];side[k]=Vector3.Dot(Vertices[ids[k]]-anchor,n);
                if(Math.Abs(side[k])<=tolerance)side[k]=0;
            }
            if(side.Min()>=0 || side.Max()<=0)continue;
            bool replace=true;
            for(int sign=-1;sign<=1;sign+=2)
            {
                int count=0;
                for(int k=0;k<3;k++)
                {
                    int j=(k+1)%3;
                    if(sign*side[k]>=0)polygon[count++]=ids[k];
                    if(side[k]*side[j]<0)polygon[count++]=Intersection(ids[k],ids[j],side[k],side[j]);
                }
                for(int k=2;k<count;k++)
                {
                    if(replace)
                    {
                        Indices[3*face]=polygon[0];Indices[3*face+1]=polygon[k-1];Indices[3*face+2]=polygon[k];
                        replace=false;
                    }
                    else
                    {
                        CheckSize(Vertices.Count,FaceCount+1);
                        Indices.AddRange([polygon[0],polygon[k-1],polygon[k]]);
                        FaceMaterials.Add(FaceMaterials[face]);
                    }
                }
            }
        }
        if(split.Count==0)throw new InvalidOperationException("此切面没有穿过网格。");
    }

    public void Weld(int[] selection,bool center,float tolerance=.0001f)
    {
        if(selection.Length<2)throw new InvalidOperationException("至少选择两个顶点。");
        var remap=Enumerable.Range(0,Vertices.Count).ToArray();
        if(center)
        {
            int a=selection[0];
            var point=Vector3.Zero;var tex=Vector2.Zero;
            var influence=new float[Math.Max(1,Bones.Count)];
            foreach(int i in selection)
            {
                point+=Vertices[i];tex+=UV[i];remap[i]=a;
                var w=Weights[i];for(int k=0;k<w.Count;k++)influence[w.Joint(k)]+=w.Weight(k);
            }
            Vertices[a]=point/selection.Length;UV[a]=tex/selection.Length;
            Weights[a]=ModelWeight.From(Enumerable.Range(0,influence.Length).ToArray(),influence);
        }
        else
        {
            if(!float.IsFinite(tolerance) || tolerance<=0)throw new InvalidDataException("焊接间距必须大于零。");
            var grid=new Dictionary<Vector3,List<int>>();
            int merged=0;
            foreach(int i in selection)
            {
                var p=Vertices[i]/tolerance;
                var cell=new Vector3(MathF.Floor(p.X),MathF.Floor(p.Y),MathF.Floor(p.Z));
                int target=-1;
                for(int x=-1;x<=1 && target<0;x++)
                for(int y=-1;y<=1 && target<0;y++)
                for(int z=-1;z<=1 && target<0;z++)
                    if(grid.TryGetValue(cell+new Vector3(x,y,z),out var ids))
                        target=ids.FirstOrDefault(j=>Vector3.DistanceSquared(Vertices[i],Vertices[j])<=tolerance*tolerance,-1);
                if(target>=0){remap[i]=target;merged++;}
                else
                {
                    if(!grid.TryGetValue(cell,out var list))grid.Add(cell,list=[]);
                    list.Add(i);
                }
            }
            if(merged==0)throw new InvalidOperationException("所选范围内没有需要焊接的顶点。");
        }
        var remove=new List<int>();
        for(int f=0;f<FaceCount;f++)
        {
            for(int k=f*3;k<f*3+3;k++)Indices[k]=remap[Indices[k]];
            if(Cross(f).LengthSquared()<=1e-20f)remove.Add(f);
        }
        if(remove.Count==FaceCount)throw new InvalidOperationException("合并将删除所有面，请缩小选区。");
        DeleteFaces([..remove]);
    }

    public string Diagnostics()
    {
        var counts=new Dictionary<(int,int),int>();
        int bad=0,inverted=0;
        var directed=new HashSet<(int,int)>();
        for(int f=0;f<FaceCount;f++)
        {
            if(Cross(f).LengthSquared()<1e-20f)bad++;
            for(int k=0;k<3;k++)
            {
                int a=Indices[f*3+k],b=Indices[f*3+(k+1)%3];
                var edge=Edge(a,b);
                counts[edge]=counts.GetValueOrDefault(edge)+1;
                if(!directed.Add((a,b)))inverted++;
            }
        }
        var textures=Materials.SelectMany(m=>m.Textures()).Distinct().ToArray();
        int repeats=textures.Length-textures.Select(t=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(t.Data))).Distinct().Count();
        int duplicateMaterials=Materials.Count-Materials.Select(m=>m with {Name=""}).Distinct().Count();
        int unweighted=Bones.Count-Weights.SelectMany(w=>Enumerable.Range(0,w.Count).Select(w.Joint)).Distinct().Count(i=>i<Bones.Count);
        long buffer=Vertices.Count*68L+FaceCount*16L+textures.Sum(t=>t.Data.LongLength)+Clips.Sum(c=>(long)c.Keys.Count*Bones.Count*40);
        return $"网格、关键帧和压缩贴图约 {buffer/1048576d:F2} MiB\n"+
               $"重合点 {Vertices.Count-Vertices.Distinct().Count():N0}（含 UV 接缝）\n"+
               $"退化面 {bad}    开边 {counts.Values.Count(x=>x==1):N0}\n"+
               $"非流形边 {counts.Values.Count(x=>x>2)}    同向共边 {inverted}\n"+
               $"重复贴图 {repeats}    同参数材质 {duplicateMaterials}\n无直接权重的骨骼 {unweighted}";
    }
}
