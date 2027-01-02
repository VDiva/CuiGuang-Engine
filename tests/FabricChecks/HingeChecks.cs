using System.Numerics;
using CuiGuang.Core;
using V = System.Numerics.Vector3;

static class HingeChecks
{
    // Two triangles share an X-axis hinge. Only the fourth corner can fall.
    // All distance and shear constraints are disabled to isolate the fold.
    static float AngleChange(bool grid,float fold,float stiffness)
    {
        var scene=new Scene();
        var owner=new GameObject("fold") { Position=new(1,2,3), Scale=new(1.2f,1.4f,.85f) };
        V[] corners=[-V.UnitX,V.UnitZ,V.UnitX,new(0,fold,-1)];
        owner.Meshes.Add(new Mesh(corners.Select(p=>new Vertex(p,V.UnitY,Vector4.One,Vector2.Zero)).ToArray(),
            [0,1,2,0,2,3],new("cloth")));
        var cloth=owner.Add(new ClothComponent
        {
            Gravity=0,WindInfluence=0,Damping=0,StretchStiffness=0,ShearStiffness=0,
            BendStiffness=0,DihedralStiffness=stiffness,PinTop=false,
            PinWeights=grid ? [1,0,1,1] : [1,1,1,0]
        });
        if (grid) cloth.SetGrid(2,2,[corners[0],corners[3],corners[1],corners[2]]);
        scene.AddObject(owner);
        int free=grid ? 1 : 3;
        var rest=V.Transform(corners[3],owner.World);
        for (int i=0;i<8;i++) FabricSimulation.Step(scene,1f/120);
        if (cloth.SimulationError!=null || !(V.Distance(cloth.GetWorldPoint(free),rest)<1e-5f))
            throw new InvalidOperationException("dihedral changed a non-uniformly scaled rest fold");
        cloth.Gravity=9.81f;
        for (int i=0;i<12;i++) FabricSimulation.Step(scene,1f/120);
        if (cloth.GetWorldPoint(0)!=V.Transform(corners[0],owner.World))
            throw new InvalidOperationException("dihedral moved a pin");
        // Gravity can slide the corner along its original ray when stretches
        // are disabled. A hinge constrains the angle, not the distance to AB.
        float Angle(V p) => MathF.Atan2(p.Y-owner.Position.Y,owner.Position.Z-p.Z);
        return MathF.Abs(Angle(rest)-Angle(cloth.GetWorldPoint(free)));
    }

    public static void Run()
    {
        foreach (bool grid in new[]{false,true})
        foreach (float fold in new[]{0f,-.4f,.4f})
        {
            float free=AngleChange(grid,fold,0), held=AngleChange(grid,fold,.8f);
            if (!(free>.035f && held<.1f*free))
                throw new InvalidOperationException($"dihedral response grid={grid}, fold={fold}, free={free}, held={held}");
        }
        Console.WriteLine("PASS signed dihedral response, rest folds, scale and pins on mesh and grid");
    }
}
