using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

// The signed-distance estimate assumes outward-facing body triangles. An
// independent exact edge test still flags intersections on sparse garments.
internal sealed record WardrobeReport(int Penetrating,int[] Crossed,int[] Affected,Vector3[] Push,float Depth)
{
    internal static WardrobeReport Measure(ModelDocument body,WardrobeWear wear,int? pose=null)
    {
        var wardrobe=body.Wardrobe!;
        var piece=wardrobe.Item(wear.Id);
        var isolated=body.WardrobeSource(wardrobe with {Look=wardrobe.Look with {Slots=[wear with {Visible=true}]}});
        var model=isolated.ComposeWardrobe(reveal:true);
        Vector3[] positions=pose is int f && body.Bones.Count>0?model.Deform(model.SamplePose(f)):[..model.Vertices];
        var surface=new WardrobeSurface(positions,body.Indices);
        var hits=new bool[piece.Positions.Length];
        var offsets=new Vector3[hits.Length];
        var crosses=new List<int>();var affected=new List<int>();
        int count=0,start=body.Vertices.Count;
        float height=new WardrobeFit(body,wardrobe.Look.Shape).Height;
        float depth=0;
        for(int i=0;i<hits.Length;i++)
        {
            var p=positions[i+start];
            var hit=surface.Nearest(p);
            float penetration=Vector3.Dot(hit.Point-p,hit.Normal);
            offsets[i]=wear.Push?[i]??default;
            if(penetration<=height*.00005f || Vector3.DistanceSquared(p,hit.Point)>.0225f*height*height)continue;
            hits[i]=true;count++;
            depth=Math.Max(depth,penetration);
            offsets[i]+=hit.Normal*Math.Min(height*.06f,penetration+height*.002f);
        }
        for(int i=0;i<piece.Indices.Length;i+=3)
        {
            int a=piece.Indices[i],b=piece.Indices[i+1],c=piece.Indices[i+2];
            bool crossing=surface.Intersects(positions[start+a],positions[start+b],positions[start+c]);
            if(crossing)crosses.Add(i/3);
            if(crossing || hits[a] || hits[b] || hits[c])affected.Add(i/3);
        }
        return new(count,[..crosses],[..affected],offsets,depth);
    }

    // Estimate once on user request, then store original face IDs. Changes to
    // the pose or expressions cannot silently change vertex counts on export.
    internal static int[] Covered(ModelDocument body,WardrobeWear wear,float reach)
    {
        var wardrobe=body.Wardrobe!;
        var item=wardrobe.Item(wear.Id);
        var fit=new WardrobeFit(body,wardrobe.Look.Shape);
        var cloth=new WardrobeSurface(fit.Dress(item,wear),item.Indices);
        float radius=fit.Height*reach;
        var result=new List<int>();
        for(int f=0;f<body.FaceCount;f++)
        {
            var a=fit.Warp(body.Vertices[body.Indices[3*f]],true);
            var b=fit.Warp(body.Vertices[body.Indices[3*f+1]],true);
            var c=fit.Warp(body.Vertices[body.Indices[3*f+2]],true);
            var normal=Vector3.Cross(b-a,c-a);
            if(normal.LengthSquared()<=1e-30f)continue;
            normal=Vector3.Normalize(normal);
            var p=(a+b+c)/3;
            var hit=cloth.Nearest(p);
            var delta=hit.Point-p;
            if(delta.LengthSquared()>radius*radius || Math.Abs(Vector3.Dot(normal,hit.Normal))<.35f)continue;
            // Reject tangential neighbours around a cuff, neckline or hem.
            if(Vector3.Dot(delta,normal)>=.28f*delta.Length()-.0001f*fit.Height)result.Add(f);
        }
        return [..result];
    }
}
