using System.Numerics;
using System.Runtime.CompilerServices;

namespace CuiGuang.StudioBridge.Modeling;

// All arrays in this graph are snapshots. Editing a look allocates only new
// records and small slot arrays. History and presets share garment geometry.
internal sealed record WardrobeShape(float Height=0, float Legs=0, float Shoulders=0, float Chest=0,
    float Waist=0, float Hips=0, float Head=0, float Width=0, float Jaw=0, float Eyes=0,
    float EyeSize=0, float Nose=0, float Mouth=0, float Chin=0, bool Back=false, float FaceBase=.8f)
{
    public void Validate()
    {
        float[] controls=[Height,Legs,Shoulders,Chest,Waist,Hips,Head,Width,Jaw,Eyes,EyeSize,Nose,Mouth,Chin];
        if(!(FaceBase is >=0 and <=.96f) || controls.Any(v=>!(v>=-1 && v<=1)))
            throw new InvalidDataException("体型或面部参数超出范围。");
    }
}

internal sealed record WardrobePiece(string Id,string Name,string Slot,Vector3[] Positions,Vector2[] UV,
    ModelWeight[] Weights,int[] Indices,int[] FaceMaterials,ModelMaterial[] Materials,string[] Bones,string Binding)
{
    static readonly ConditionalWeakTable<WardrobePiece,object> validated=new();
    internal void Validate()=>validated.GetValue(this,p=>
    {
        if(string.IsNullOrWhiteSpace(p.Name) || string.IsNullOrWhiteSpace(p.Slot) ||
           string.IsNullOrWhiteSpace(p.Id) || p.Bones.Length>ModelDocument.MaxBones ||
           p.Bones.Any(string.IsNullOrWhiteSpace) || p.Indices.Length<3)
            throw new InvalidDataException("衣橱部件名称、骨架或几何数据无效。");
        var mesh=new ModelDocument
        {
            Vertices=[..p.Positions], UV=[..p.UV], Weights=[..p.Weights], Indices=[..p.Indices],
            FaceMaterials=[..p.FaceMaterials], Materials=[..p.Materials],
            Bones=[..p.Bones.Select(n=>new ModelBone(n,-1,default,Vector3.UnitY))]
        };
        mesh.Validate();
        return new object();
    });
}
internal sealed record WardrobeWear(string Id,bool Visible=true,float Scale=1,Vector3 Move=default,
    Vector3 Angles=default,float Gap=0,Vector4? Tint=null,int[]? Hidden=null,long Stamp=0,Vector3[]? Push=null);
internal sealed record WardrobeLook(WardrobeShape Shape,WardrobeWear[] Slots);
internal sealed record WardrobePreset(string Name,WardrobeLook Look);

internal sealed record ModelWardrobe(WardrobePiece[] Items,WardrobeLook Look,WardrobePreset[] Presets)
{
    internal static readonly ModelWardrobe Empty=new([],new(new(),[]),[]);
    internal WardrobePiece Item(string id)=>Items.First(i=>i.Id==id);
    internal WardrobeWear? Worn(string slot)=>Look.Slots.FirstOrDefault(s=>s.Visible && Item(s.Id).Slot==slot);
    internal ModelWardrobe Add(WardrobePiece piece)=>
        (this with {Items=[..Items,piece]}).Set(new(piece.Id));
    internal ModelWardrobe Set(WardrobeWear wear)
    {
        var item=Item(wear.Id);
        // Keep each piece's mesh order stable when editing masks, color or fit.
        var slots=Look.Slots.Select(s=>s.Id==wear.Id ? wear :
            wear.Visible && Item(s.Id).Slot==item.Slot ? s with {Visible=false} : s).ToArray();
        if(!slots.Any(s=>s.Id==wear.Id))slots=[..slots,wear];
        return this with {Look=Look with {Slots=slots}};
    }
    internal ModelWardrobe Equip(string id)=>Set((Look.Slots.FirstOrDefault(s=>s.Id==id)??new(id)) with {Visible=true});
    internal ModelWardrobe Remove(string id)
    {
        if(Presets.Any(p=>p.Look.Slots.Any(s=>s.Id==id)))
            throw new InvalidOperationException("有预设仍在使用此部件，请先删除或更新相应预设。");
        return this with {Items=[..Items.Where(i=>i.Id!=id)],Look=Look with {Slots=[..Look.Slots.Where(s=>s.Id!=id)]}};
    }
    internal ModelWardrobe SavePreset(string name)
    {
        name=name.Trim();
        if(name.Length is 0 or >64)throw new InvalidDataException("请输入 1 至 64 个字符的预设名。");
        var active=Look with {Slots=[..Look.Slots.Where(s=>s.Visible)]};
        return this with {Presets=[..Presets.Where(p=>p.Name!=name),new(name,active)]};
    }

    public void Validate()
    {
        if(Items.Length>128 || Presets.Length>64 || Items.Select(i=>i.Id).Distinct().Count()!=Items.Length ||
            Presets.Select(p=>p.Name).Distinct().Count()!=Presets.Length || Presets.Any(p=>string.IsNullOrWhiteSpace(p.Name)))
            throw new InvalidDataException("衣橱最多支持 128 件部件和 64 个不同名称的预设。");
        foreach(var item in Items)item.Validate();
        foreach(var look in Presets.Select(p=>p.Look).Append(Look))
        {
            look.Shape.Validate();
            var seen=new HashSet<string>();var shown=new HashSet<string>();
            foreach(var s in look.Slots)
            {
                var piece=Items.FirstOrDefault(i=>i.Id==s.Id);
                if(piece==null || !seen.Add(s.Id) || s.Visible && !shown.Add(piece.Slot) ||
                    !(s.Scale is >=.001f and <=1000) || !float.IsFinite(s.Move.LengthSquared()+s.Angles.LengthSquared()) ||
                    !(s.Gap is >=-1 and <=1) || s.Tint is {} tint && !float.IsFinite(tint.LengthSquared()) ||
                    s.Hidden?.Any(f=>(uint)f>=ModelDocument.MaxFaces)==true ||
                    s.Push is {} push && (push.Length!=piece.Positions.Length || push.Any(v=>!float.IsFinite(v.LengthSquared()))))
                    throw new InvalidDataException("角色预设包含无效部件、重复插槽或错误的调整值。");
            }
        }
    }
}

internal sealed partial class ModelDocument
{
    public ModelWardrobe? Wardrobe {get;set;}

    // Preview owns its geometry but can share the original read-only clip
    // tracks. Do not clone the entire action library for each slider tick.
    internal ModelDocument WardrobeSource(ModelWardrobe? wardrobe,Vector3[]? expression=null)
    {
        var copy=(ModelDocument)MemberwiseClone();
        copy.Wardrobe=wardrobe;
        if(expression!=null)copy.Vertices=[..expression];
        return copy;
    }
    ModelDocument PreviewGeometry()
    {
        var copy=WardrobeSource(null);
        copy.Vertices=[..Vertices];copy.UV=[..UV];copy.Indices=[..Indices];
        copy.Materials=[..Materials];copy.FaceMaterials=[..FaceMaterials];
        copy.Bones=[..Bones];copy.Weights=[..Weights];copy.Physics=Physics.Copy();
        return copy;
    }

    internal long WardrobeStamp()
    {
        long hash=Vertices.Count;
        foreach(int index in Indices)hash=unchecked(hash*1000003+index+1);
        return hash;
    }

    // Preserve face IDs in the editing view. Export physically removes the
    // covered triangles, using the exact same mask for every expression target.
    internal ModelDocument ComposeWardrobe(bool export=false,bool reveal=false)
    {
        if(Wardrobe is not {} wardrobe)return this;
        wardrobe.Validate();
        var result=export?Clone():PreviewGeometry();
        result.Wardrobe=null;
        if(Vertices.Count==0 && wardrobe.Look.Slots.Any(s=>s.Visible))
            throw new InvalidDataException("请先恢复身体网格或卸下衣物。");
        if(Vertices.Count==0)return result;
        var fit=new WardrobeFit(this,wardrobe.Look.Shape);
        if(wardrobe.Look.Shape!=new WardrobeShape())
        {
            for(int i=0;i<Vertices.Count;i++)result.Vertices[i]=fit.Warp(Vertices[i],true);
            for(int i=0;i<Bones.Count;i++)result.Bones[i]=Bones[i] with
                {Head=fit.Warp(Bones[i].Head),Tail=fit.Warp(Bones[i].Tail)};
        }
        var hidden=new HashSet<int>();
        long? stamp=null;
        foreach(var wear in wardrobe.Look.Slots.Where(s=>s.Visible))
        {
            var piece=wardrobe.Item(wear.Id);
            int offset=result.Vertices.Count, material=result.Materials.Count;
            CheckSize(offset+piece.Positions.Length,result.FaceCount+piece.Indices.Length/3);
            if(!reveal && wear.Hidden is {Length:>0})
            {
                if(wear.Stamp!=(stamp??=WardrobeStamp()) || wear.Hidden.Any(f=>(uint)f>=FaceCount))
                    throw new InvalidOperationException(piece.Name+" 的身体拓扑已变化，请清除或重建遮挡。");
                hidden.UnionWith(wear.Hidden);
            }
            foreach(var m in piece.Materials)
                result.AddMaterial(wear.Tint is {} color ? m.ApplyEdits(m with {BaseColor=color}):m);
            result.Vertices.AddRange(fit.Dress(piece,wear));
            result.UV.AddRange(piece.UV);
            result.Weights.AddRange(WardrobeBinding.Resolve(this,piece));
            result.Indices.AddRange(piece.Indices.Select(i=>i+offset));
            result.FaceMaterials.AddRange(piece.FaceMaterials.Select(i=>i+material));
        }
        if(hidden.Count>0)
        {
            if(export)
            {
                result.DeleteFaces([..hidden]);
                result.Quads.Clear();
                result.Polygons.Clear();
                result.Mask.Clear();
            }
            else foreach(int f in hidden)result.Indices[f*3+1]=result.Indices[f*3+2]=result.Indices[f*3];
        }
        if(export)result.Validate();
        return result;
    }
}
