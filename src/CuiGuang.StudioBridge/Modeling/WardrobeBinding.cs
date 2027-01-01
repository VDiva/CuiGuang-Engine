using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelRig
{
    // Keep clothing aliases in sync with the human animation mapping.
    internal static string WardrobeKey(string name)
    {
        string token=Token(name);
        return definitions.FirstOrDefault(r=>r.Names.Contains(token))?.Key ?? token;
    }
}

internal enum WardrobeMode { Shared,SharedInPlace,Transfer,FitSlot,Rigid,RigidInPlace }

internal static class WardrobeBinding
{
    internal static readonly string[] Slots=["上装","下装","外套","连衣裙","鞋","发型","头饰","眼镜","背饰","左手","右手","配件"];
    internal static readonly string[] Modes=["共享骨架 · 对齐骨骼","共享骨架 · 保持原位","从身体传递权重","适配插槽并传递","刚性挂点 · 吸附骨骼","刚性挂点 · 保持原位"];

    static int[] Match(IEnumerable<string> names, ModelDocument body)
    {
        var exact=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        var aliases=new Dictionary<string,int>();
        for(int i=0;i<body.Bones.Count;i++)
        {
            string name=body.Bones[i].Name,key=ModelRig.WardrobeKey(name);
            if(!exact.TryAdd(name,i))exact[name]=-1;
            if(!aliases.TryAdd(key,i))aliases[key]=-1;
        }
        return [..names.Select(name=>exact.TryGetValue(name,out int match) ? match :
            aliases.GetValueOrDefault(ModelRig.WardrobeKey(name),-1))];
    }

    static ModelWeight Remap(ModelWeight weight,int[] map)
    {
        Span<int> ids=stackalloc int[8];Span<float> amounts=stackalloc float[8];
        for(int i=0;i<weight.Count;i++)
        {
            ids[i]=map[weight.Joint(i)];
            amounts[i]=weight.Weight(i);
        }
        return ModelWeight.From(ids[..weight.Count],amounts[..weight.Count]);
    }

    internal static ModelWeight[] Resolve(ModelDocument body,WardrobePiece piece)
    {
        if(piece.Bones.SequenceEqual(body.Bones.Select(b=>b.Name)))return piece.Weights;
        if(piece.Bones.Length>0)
        {
            var map=Match(piece.Bones,body);
            if(piece.Weights.All(w=>Mapped(w,map)))
                return [..piece.Weights.Select(w=>Remap(w,map))];
        }
        throw new InvalidOperationException(piece.Name+" 绑定的骨架已变化，请重新绑定或卸下。");
    }

    static bool Mapped(ModelWeight weight,int[] map)
    {
        for(int i=0;i<weight.Count;i++)if(map[weight.Joint(i)]<0)return false;
        return true;
    }

    static Vector3 Align(Vector3 p,ModelBone source,ModelBone target)
    {
        var from=source.Tail-source.Head;var to=target.Tail-target.Head;
        float scale=Math.Clamp(to.Length()/from.Length(),.1f,10f);
        from=Vector3.Normalize(from);to=Vector3.Normalize(to);
        float dot=Vector3.Dot(from,to);
        Quaternion rotation=dot<-.99999f ?
            Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(from,
                Math.Abs(from.X)<.8f?Vector3.UnitX:Vector3.UnitY)),MathF.PI):
            Quaternion.Normalize(new(Vector3.Cross(from,to),1+dot));
        return target.Head+Vector3.Transform((p-source.Head)*scale,rotation);
    }

    static ModelWeight Transfer(ModelDocument body,WardrobeSurface.Hit hit)
    {
        Span<int> ids=stackalloc int[24];Span<float> amounts=stackalloc float[24];
        int n=0;
        for(int i=0;i<3;i++)
        {
            var w=body.Weights[body.Indices[hit.Face*3+i]];
            for(int j=0;j<w.Count;j++)
            {
                ids[n]=w.Joint(j);
                amounts[n++]=w.Weight(j)*Math.Clamp(hit.Barycentric[i],0,1);
            }
        }
        return ModelWeight.From(ids[..n],amounts[..n]);
    }

    internal static int SuggestedBone(ModelDocument body,string slot)
    {
        string role=slot switch
        {
            "发型" or "头饰" or "眼镜"=>"Head","左手"=>"LeftHand","右手"=>"RightHand",
            "鞋"=>"LeftFoot","下装"=>"Hips",_=>"Spine"
        };
        return Math.Max(0,body.Bones.FindIndex(b=>ModelRig.WardrobeKey(b.Name)==role));
    }

    static void Place(Vector3[] positions,ModelDocument body,string slot,int anchor)
    {
        var (min,max)=WardrobeFit.Bounds(positions);
        var (low,high)=WardrobeFit.Bounds(body.Vertices);
        var pivot=(max+min)*.5f;
        float height=Math.Max(high.Y-low.Y,1e-5f);
        var dest=(high+low)*.5f;
        float scale=1;
        if(anchor>=0)
        {
            if(anchor>=body.Bones.Count)throw new InvalidOperationException("请先选择挂点骨骼。");
            dest=body.Bones[anchor].Head;
        }
        else
        {
            var (y,size)=slot switch
            {
                "下装"=>(.30f,.48f),"鞋"=>(.05f,.1f),"发型"=>(.93f,.14f),"头饰"=>(.99f,.09f),
                "眼镜"=>(.91f,.045f),"左手" or "右手"=>(.56f,.18f),"连衣裙"=>(.52f,.55f),
                "背饰"=>(.69f,.25f),"外套"=>(.62f,.4f),_=>(.65f,.32f)
            };
            dest.Y=low.Y+y*height;
            dest.Z+=slot switch {"背饰"=>-.11f*height,"眼镜"=>.085f*height,_=>0};
            if(slot is "左手" or "右手" && body.Bones.Count>0)
                dest=body.Bones[SuggestedBone(body,slot)].Head;
            float extent=max.Y-min.Y;
            if(extent<1e-6f)extent=(max-min).Length();
            scale=size*height/Math.Max(1e-5f,extent);
        }
        for(int i=0;i<positions.Length;i++)positions[i]=dest+(positions[i]-pivot)*scale;
    }

    public static WardrobePiece Bind(ModelDocument body,ModelDocument donor,string name,string slot,WardrobeMode mode,int anchor)
    {
        if(body.FaceCount<1 || donor.FaceCount<1)throw new InvalidOperationException("身体和部件都需要有效网格。");
        donor.Validate();
        Vector3[] points=[..donor.Vertices];
        var weights=new ModelWeight[points.Length];
        bool rigid=mode is WardrobeMode.Rigid or WardrobeMode.RigidInPlace;
        if(rigid && (uint)anchor>=body.Bones.Count)throw new InvalidOperationException("请先选择挂点骨骼。");
        if(mode is WardrobeMode.FitSlot or WardrobeMode.Rigid)Place(points,body,slot,rigid?anchor:-1);
        var map=Match(donor.Bones.Select(b=>b.Name),body);
        bool shared=donor.Bones.Count>0 && mode is WardrobeMode.Shared or WardrobeMode.SharedInPlace;
        WardrobeSurface? surface=null;
        int transferred=0;
        for(int i=0;i<points.Length;i++)
        {
            if(body.Bones.Count==0 || rigid)
            {
                weights[i]=ModelWeight.Rigid(rigid?anchor:0);
                continue;
            }
            var w=donor.Weights[i];
            if(shared && Mapped(w,map))
            {
                if(mode==WardrobeMode.Shared)
                {
                    Vector3 adjusted=default;
                    for(int j=0;j<w.Count;j++)
                    {
                        int joint=w.Joint(j);
                        adjusted+=Align(points[i],donor.Bones[joint],body.Bones[map[joint]])*w.Weight(j);
                    }
                    points[i]=adjusted;
                }
                weights[i]=Remap(w,map);
            }
            else
            {
                surface??=new(body.Vertices,body.Indices);
                weights[i]=Transfer(body,surface.Nearest(points[i]));
                transferred++;
            }
        }
        string status=body.Bones.Count==0 ? "静态" : rigid ? "挂点 · "+body.Bones[anchor].Name :
            $"共享 {points.Length-transferred:N0} 点 · 传递 {transferred:N0} 点";
        return new(Guid.NewGuid().ToString("N"),name,slot,points,[..donor.UV],weights,
            [..donor.Indices],[..donor.FaceMaterials],[..donor.Materials],[..body.Bones.Select(b=>b.Name)],status);
    }

    public static WardrobePiece Shell(ModelDocument body,IEnumerable<int> selection,string slot)
    {
        int[] faces=[..selection.Where(f=>(uint)f<body.FaceCount).Distinct().Order()];
        if(faces.Length==0)throw new InvalidOperationException("请先在身体上选择要制作衣片的面。");
        var normals=body.Normals();
        var (low,high)=WardrobeFit.Bounds(body.Vertices);
        float gap=(high-low).Length()*.003f;
        var vertices=new List<int>();
        var ids=new Dictionary<int,int>();
        var indices=new List<int>();
        foreach(var f in faces)
            for(int i=0;i<3;i++)
            {
                int v=body.Indices[f*3+i];
                if(ids.TryAdd(v,vertices.Count))vertices.Add(v);
                indices.Add(ids[v]);
            }
        string name=slot+" · 贴体衣片";
        return new(Guid.NewGuid().ToString("N"),name,slot,
            [..vertices.Select(i=>body.Vertices[i]+gap*normals[i])],
            [..vertices.Select(i=>body.UV[i])],[..vertices.Select(i=>body.Weights[i])],
            [..indices],new int[faces.Length],[new(name,new(.035f,.26f,.5f,1),DoubleSided:true)],
            [..body.Bones.Select(b=>b.Name)],"沿用身体权重");
    }

    internal static WardrobePiece Rebind(ModelDocument body,WardrobePiece item,int anchor)
    {
        var donor=new ModelDocument
        {
            Vertices=[..item.Positions],UV=[..item.UV],Indices=[..item.Indices],
            FaceMaterials=[..item.FaceMaterials],Materials=[..item.Materials],
            Weights=[..Enumerable.Repeat(ModelWeight.Rigid(0),item.Positions.Length)]
        };
        return Bind(body,donor,item.Name,item.Slot,anchor>=0?WardrobeMode.RigidInPlace:WardrobeMode.Transfer,anchor)
            with {Id=item.Id};
    }
}
