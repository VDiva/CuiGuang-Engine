using System.Numerics;

namespace CuiGuang.Core;

/// <summary>Signed dihedral angles of the control mesh, independent of render seams.</summary>
internal sealed class FabricBending
{
    readonly record struct Hinge(int A,int B,int C,int D);
    readonly Hinge[] hinges;
    readonly Vector3[] previousRest;
    readonly float[] restAngles;
    bool prepared,reverse;

    public FabricBending(FabricTopology topology)
    {
        // C and D are the two opposite corners of the faces sharing AB. A boundary
        // or an edge belonging to more than two triangles has no unique hinge.
        Dictionary<(int A,int B),(int C,int D)> edges=[];
        void Add(int a,int b,int c)
        {
            if (a==b || a==c || b==c) return;
            var key=a<b ? (a,b) : (b,a);
            if (edges.TryGetValue(key,out var pair))
                edges[key]=(pair.C,pair.D==-1 ? c : -2);
            else edges.Add(key,(c,-1));
        }
        foreach (var face in topology.Faces)
        {
            Add(face.A,face.B,face.C);
            Add(face.B,face.C,face.A);
            Add(face.C,face.A,face.B);
        }
        List<Hinge> interior=[];
        foreach (var (edge,pair) in edges)
            if (pair.D>=0 && pair.C!=pair.D)
                interior.Add(new(edge.A,edge.B,pair.C,pair.D));
        hinges=interior.ToArray();
        restAngles=new float[hinges.Length];
        previousRest=new Vector3[topology.Rest.Length];
    }

    // Non-uniform scaling changes the authored folds. Cache world-space angles
    // between transform changes instead of repeating this work each substep.
    public void Prepare(Vector3[] restWorld)
    {
        if (prepared && restWorld.AsSpan().SequenceEqual(previousRest)) return;
        restWorld.CopyTo(previousRest,0);
        prepared=true;
        for (int i=0;i<hinges.Length;i++)
        {
            var (a,b,c,d)=hinges[i];
            var edge=restWorld[b]-restWorld[a];
            var u=restWorld[c]-restWorld[a];
            var nc=Vector3.Cross(edge,u);
            var nd=Vector3.Cross(restWorld[d]-restWorld[a],edge);
            restAngles[i]=edge.LengthSquared()>1e-14f && nc.LengthSquared()>1e-20f && nd.LengthSquared()>1e-20f
                ? Angle(u,nc,nd,edge.Length()) : float.NaN;
        }
    }

    // Signed rotation from nd to nc around AB. The triple product avoids
    // normalizing the two face normals or losing the sign near a flat panel.
    static float Angle(Vector3 u,Vector3 nc,Vector3 nd,float length) =>
        MathF.Atan2(length*Vector3.Dot(nd,u),Vector3.Dot(nc,nd));

    public void Solve(Vector3[] points,float[] mass,float stiffness,float h,ClothComponent? cloth=null)
    {
        if (!prepared || !(stiffness>0) || !(h>0)) return;
        float k=Math.Min(stiffness,1);
        // One projection per substep. Normalize compliance to the local inverse
        // inertia so k is the fraction of angle error removed at 120 Hz.
        float step=120*h;
        float gain=k*step*step/(1-k+k*step*step);
        reverse=!reverse;
        for (int j=0;j<hinges.Length;j++)
        {
            int i=reverse ? hinges.Length-1-j : j;
            var (a,b,c,d)=hinges[i];
            float rest=restAngles[i];
            if (!float.IsFinite(rest)) continue;
            var e=points[b]-points[a];
            var u=points[c]-points[a];
            var v=points[d]-points[a];
            var nc=Vector3.Cross(e,u);
            var nd=Vector3.Cross(v,e);
            float ee=e.LengthSquared(),cc=nc.LengthSquared(),dd=nd.LengthSquared();
            if (ee<=1e-14f || cc<=1e-20f || dd<=1e-20f) continue;
            float length=MathF.Sqrt(ee);
            float error=Angle(u,nc,nd,length)-rest;
            if (error>MathF.PI) error-=MathF.Tau;
            if (error< -MathF.PI) error+=MathF.Tau;
            if (MathF.Abs(error)<1e-7f) continue;

            var gc=nc*(length/cc);
            var gd=nd*(length/dd);
            var gb=-(Vector3.Dot(e,u)*gc+Vector3.Dot(e,v)*gd)/ee;
            var ga=-(gc+gd+gb);
            float total=mass[a]*ga.LengthSquared()+mass[b]*gb.LengthSquared()+
                mass[c]*gc.LengthSquared()+mass[d]*gd.LengthSquared();
            if (!(total>0) || !float.IsFinite(total)) continue;
            // Large corrections on a collapsed fold can invert neighboring faces.
            float localGain=gain;
            if(cloth!=null){
                // Direction is measured across the hinge, not along its shared edge.
                float value=Math.Min(1,k*cloth.BendFactor(c,d));
                localGain=value*step*step/(1-value+value*step*step);
            }
            float scale=-localGain*Math.Clamp(error,-.5f,.5f)/total;
            points[a]+=ga*(scale*mass[a]);
            points[b]+=gb*(scale*mass[b]);
            points[c]+=gc*(scale*mass[c]);
            points[d]+=gd*(scale*mass[d]);
        }
    }
}
