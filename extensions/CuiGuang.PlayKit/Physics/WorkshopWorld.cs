using System.Numerics;
using BepuPhysics;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Collidables;
using BepuPhysics.Constraints;
using BepuPhysics.Trees;
using BepuUtilities;
using BepuUtilities.Memory;

namespace CuiGuang.PlayKit.Physics;

/// <summary>Single threaded Bepu world. Distances in metres, Y up. Advance at 120 Hz.</summary>
public sealed partial class WorkshopWorld : IDisposable
{
    public const float Dt = 1f / 120;
    public enum Form { Box, Sphere, Capsule, Crystal, Wheel, Cloth }
    public enum Role { Ground, Fixed, Crate, Brick, Shard, Lift, Plate, Door, Lid, Vehicle, Chain, Fabric }

    public sealed record Part(BodyReference Body, Role Kind, Form Shape, Vector3 Size, uint Tint)
    {
        public Vector3 Position => Body.Pose.Position;
        public Quaternion Rotation => Body.Pose.Orientation;
        public bool Draggable => !Body.Kinematic;
    }

    // Only collect events during narrow phase. Bodies and shapes must be mutated after the solver.
    sealed class Events
    {
        internal readonly Dictionary<BodyHandle, Part> Parts = [];
        internal readonly HashSet<Part> Fractures = [];
        internal bool Pressed;
    }

    readonly struct Contacts(Events events) : INarrowPhaseCallbacks
    {
        public void Initialize(Simulation simulation) { }
        public void Dispose() { }
        public bool AllowContactGeneration(int workerIndex, CollidableReference a, CollidableReference b, ref float margin)
        {
            if (a.Mobility != CollidableMobility.Dynamic && b.Mobility != CollidableMobility.Dynamic) return false;
            var kind = events.Parts[a.BodyHandle].Kind;
            return kind is not (Role.Vehicle or Role.Fabric) || events.Parts[b.BodyHandle].Kind != kind;
        }
        public bool AllowContactGeneration(int workerIndex, CollidablePair pair, int a, int b) => true;
        public bool ConfigureContactManifold(int workerIndex, CollidablePair pair, int a, int b, ref ConvexContactManifold manifold) => true;
        public bool ConfigureContactManifold<T>(int workerIndex, CollidablePair pair, ref T manifold, out PairMaterialProperties material)
            where T : unmanaged, IContactManifold<T>
        {
            var a = events.Parts[pair.A.BodyHandle];
            var b = events.Parts[pair.B.BodyHandle];
            material = new()
            {
                FrictionCoefficient = a.Shape == Form.Wheel || b.Shape == Form.Wheel ? 1.45f : .75f,
                MaximumRecoveryVelocity = 3,
                SpringSettings = new(32, 1)
            };
            if (a.Kind is Role.Plate or Role.Crate || b.Kind is Role.Plate or Role.Crate)
            {
                for (int i = 0; i < manifold.Count; i++)
                {
                    manifold.GetContact(i, out _, out var normal, out var depth, out _);
                    if (depth >= -.008f && (a.Kind == Role.Plate && b.Position.Y > a.Position.Y ||
                         b.Kind == Role.Plate && a.Position.Y > b.Position.Y) && Math.Abs(normal.Y) > .65f)
                        events.Pressed = true;
                    // Speculative contacts may stop a fast object one step before penetration.
                    float closingSpeed = Vector3.Dot(b.Body.Velocity.Linear - a.Body.Velocity.Linear, normal);
                    if (closingSpeed > 9 && depth + closingSpeed * Dt >= -.008f)
                    {
                        if (a.Kind == Role.Crate) events.Fractures.Add(a);
                        if (b.Kind == Role.Crate) events.Fractures.Add(b);
                    }
                }
            }
            return true;
        }
    }

    struct Gravity : IPoseIntegratorCallbacks
    {
        public AngularIntegrationMode AngularIntegrationMode => AngularIntegrationMode.Nonconserving;
        public bool AllowSubstepsForUnconstrainedBodies => false;
        public bool IntegrateVelocityForKinematics => false;
        public void Initialize(Simulation simulation) { }
        public void PrepareForIntegration(float dt) { }
        public void IntegrateVelocity(Vector<int> indices, Vector3Wide position, QuaternionWide orientation, BodyInertiaWide inertia,
            Vector<int> mask, int workerIndex, Vector<float> dt, ref BodyVelocityWide velocity)
        {
            velocity.Linear.Y -= dt * 9.81f;
            Vector3Wide.Scale(velocity.Linear, Vector<float>.One - dt * .045f, out velocity.Linear);
            Vector3Wide.Scale(velocity.Angular, Vector<float>.One - dt * .13f, out velocity.Angular);
        }
    }

    readonly BufferPool pool = new();
    readonly Events events = new();
    readonly Simulation sim;
    readonly List<(ConstraintHandle axle, ConstraintHandle motor, bool front)> wheels = [];
    readonly List<(Part part, RigidPose spawn)> vehicle = [];
    readonly ConstraintHandle doorDrive, lidDrive;
    readonly List<(Part A, Part B)> chain = [];
    readonly Part[,] sheet = new Part[10, 6];
    bool disposed;
    float seconds, pressHold, steering;
    ConstraintHandle? drag;
    Vector3 dragOffset;
    public Part? Held { get; private set; }
    public Part Chassis { get; }
    public Part Door { get; }
    public Part Lid { get; }
    public Part Platform { get; }
    public Part Plate { get; }
    public IReadOnlyCollection<Part> Parts => events.Parts.Values;
    public IReadOnlyList<(Part A, Part B)> Chain => chain;
    public Part[,] Cloth => sheet;
    public bool Lever { get; set; }
    public bool ChestOpen { get; set; }
    public bool Pressed => pressHold > 0;
    public bool GateOpen => Lever || Pressed;
    public bool Wind { get; set; } = true;
    public int Fractured { get; private set; }
    public const int Budget = 240;
    public static readonly Vector3[] CrystalPoints =
    [
        new(0,.8f,0), new(0,-.8f,0), new(-.55f,0,0), new(.55f,0,0), new(0,0,-.55f), new(0,0,.55f)
    ];

    public WorkshopWorld()
    {
        sim = Simulation.Create(pool, new Contacts(events), new Gravity(), new SolveDescription(8, 1));
        sim.Deterministic = true;
        Box(Role.Ground, new(0,-.25f,0), new(24,.5f,16), 0, 0x273949);
        Box(Role.Fixed, new(0,.3f,-8), new(24,.6f,.25f), 0, 0x526b79);
        Box(Role.Fixed, new(0,.3f,8), new(24,.6f,.25f), 0, 0x526b79);
        foreach (float x in new[] { -12f,12f })
            Box(Role.Fixed, new(x,.3f,0), new(.25f,.6f,16), 0, 0x526b79);
        Box(Role.Fixed, new(7,.46f,3.5f), new(4,.2f,3.2f), 0, 0x698493, Quaternion.CreateFromAxisAngle(Vector3.UnitZ,.27f));
        Box(Role.Fixed, new(10,.55f,3.5f), new(2,1.1f,3.2f), 0, 0x587280);

        var post = Box(Role.Fixed, new(1.5f,1.75f,-5), new(.35f,3.5f,.45f), 0, 0x627887);
        Box(Role.Fixed, new(5.15f,1.75f,-5), new(.35f,3.5f,.45f), 0, 0x627887);
        Door = Box(Role.Door, new(3.325f,1.5f,-5), new(3.2f,2.85f,.2f), 4, 0x2d9b98);
        doorDrive = Attach(post, Door, new(1.7f,1.5f,-5.14f), Vector3.UnitY);
        Plate = Box(Role.Plate, new(3.2f,.05f,-2.8f), new(2.45f,.1f,1.7f), 0, 0xefbb60);
        var chest = Box(Role.Fixed, new(-2,.48f,-5), new(2,.96f,1.4f), 0, 0x995c3d);
        Lid = Box(Role.Lid, new(-2,1.12f,-5), new(2,.24f,1.4f), 2, 0xe1a05a);
        lidDrive = Attach(chest, Lid, new(-2,1.05f,-5.69f), Vector3.UnitX);

        Platform = Box(Role.Lift, new(8,.28f,-3), new(3.25f,.4f,3.25f), 0, 0x447979);
        Box(Role.Crate, new(8,1.1f,-3), new(1.2f), 2, 0xe9a45b);
        for (int i = 0; i < 3; i++)
            Box(Role.Crate, new(.2f, .6f + 1.17f * i,-1f), new(1.14f), 2, 0xe4a05f);
        Spawn(Form.Capsule,new(-2.3f,1.8f,-.8f));
        Spawn(Form.Sphere,new(-4f,1.7f,0));
        Spawn(Form.Crystal,new(2.3f,1.4f,.4f));
        BuildHoist();
        Chassis = Box(Role.Vehicle, new(-6,1,4.2f), new(3.35f,.65f,1.68f), 7, 0xf4b15f);
        foreach (float x in new[] {-1.13f,1.13f})
            foreach (float z in new[] {-1.07f,1.07f}) AddWheel(x, z);
        foreach (var p in Parts.Where(p=>p.Kind==Role.Vehicle)) vehicle.Add((p,p.Body.Pose));
    }

    Part Add<T>(T shape, Vector3 position, Quaternion rotation, float mass, Role kind, Form form, Vector3 size, uint tint)
        where T : unmanaged, IConvexShape
    {
        var pose = new RigidPose(position, rotation);
        var desc = mass == 0 ? BodyDescription.CreateConvexKinematic(pose, sim.Shapes, shape)
            : BodyDescription.CreateConvexDynamic(pose, mass, sim.Shapes, shape);
        // Keep pressure contacts alive when a weight rests on a switch.
        desc.Activity = new BodyActivityDescription(-1);
        if (mass > 0) desc.Collidable.Continuity = ContinuousDetection.Continuous();
        var id = sim.Bodies.Add(desc);
        var part = new Part(sim.Bodies[id], kind, form, size, tint);
        events.Parts.Add(id, part);
        return part;
    }
    Part Box(Role kind, Vector3 pos, Vector3 size, float mass, uint tint, Quaternion? rotation = null) =>
        Add(new Box(size.X,size.Y,size.Z), pos, rotation ?? Quaternion.Identity, mass, kind, Form.Box, size, tint);

    public Part? Spawn(Form form, Vector3 p)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (Parts.Count >= Budget || !float.IsFinite(p.LengthSquared())) return null;
        p = Vector3.Clamp(p, new(-11.35f,.65f,-7.35f), new(11.35f,10,7.35f));
        return form switch
        {
            Form.Sphere => Add(new Sphere(.58f),p,Quaternion.Identity,1.6f,Role.Brick,form,new(1.16f),0x62dcc6),
            Form.Capsule => Add(new Capsule(.39f,1),p,Quaternion.CreateFromAxisAngle(Vector3.UnitZ,.38f),1.4f,Role.Brick,form,new(.78f,1.78f,.78f),0x8db6e8),
            Form.Crystal => Add(new ConvexHull(CrystalPoints, pool, out _),p,Quaternion.Identity,1.7f,Role.Brick,form,new(1.1f,1.6f,1.1f),0xd796ed),
            Form.Box => Box(Role.Crate, p, new(1.1f), 2, 0xe6a05c),
            _ => throw new ArgumentOutOfRangeException(nameof(form))
        };
    }

    ConstraintHandle Attach(Part anchor, Part child, Vector3 pivot, Vector3 axis)
    {
        sim.Solver.Add(anchor.Body.Handle,child.Body.Handle,new Hinge
        {
            LocalOffsetA = pivot - anchor.Position, LocalOffsetB = pivot - child.Position,
            LocalHingeAxisA = axis, LocalHingeAxisB = axis, SpringSettings = new(25,1)
        });
        return sim.Solver.Add(child.Body.Handle, Drive(Quaternion.Identity));
    }
    static OneBodyAngularServo Drive(Quaternion target) => new()
    {
        TargetOrientation = target, SpringSettings = new(7,1), ServoSettings = new(2.6f,0,260)
    };

    void BuildHoist()
    {
        var pillar = Box(Role.Fixed, new(-9,2.75f,-4), new(.26f,5.5f,.26f), 0, 0x6e8799);
        var rail = Box(Role.Chain, new(-6.88f,5.45f,-4), new(4,.22f,.22f), 1, 0xefb85e);
        sim.Solver.Add(pillar.Body.Handle,rail.Body.Handle,new Weld
        {
            LocalOffset = rail.Position-pillar.Position, LocalOrientation = Quaternion.Identity, SpringSettings = new(35,1)
        });
        var prev = rail;
        for (int i=0;i<7;i++)
        {
            float r = i==6 ? .47f : .105f;
            var p = new Vector3(-5.14f + i*.12f, 5.05f - i*.45f,-4);
            var node = Add(new Sphere(r),p,Quaternion.Identity,i==6 ? 1.4f : .15f,Role.Chain,Form.Sphere,new(2*r),0xe9b765);
            Vector3 off = i==0 ? new(1.74f,0,0) : Vector3.Zero;
            sim.Solver.Add(prev.Body.Handle,node.Body.Handle,new DistanceServo(off,Vector3.Zero,i==6 ? .72f : .46f, new(20,1)));
            chain.Add((prev,node));
            prev=node;
        }
        for (int j=0; j<sheet.GetLength(1);j++)
        for (int i=0; i<sheet.GetLength(0);i++)
        {
            var p = new Vector3(-8.62f+i*.3f,5.2f-j*.32f,-4);
            var node = Add(new Sphere(.06f), p, Quaternion.Identity, j==0 ? 0 : .05f, Role.Fabric, Form.Cloth, new(.12f),0x4ddcc0);
            sheet[i,j] = node;
            if (j==0) continue;
            void Stitch(Part neighbor)
            {
                sim.Solver.Add(node.Body.Handle,neighbor.Body.Handle,
                    new DistanceServo(Vector3.Zero,Vector3.Zero,(neighbor.Position-p).Length(),new SpringSettings(22,.9f)));
            }
            Stitch(sheet[i,j-1]);
            if (i>0) { Stitch(sheet[i-1,j]); Stitch(sheet[i-1,j-1]); }
            if (i<sheet.GetLength(0)-1) Stitch(sheet[i+1,j-1]);
        }
    }

    static AngularHinge Axle(float yaw) => new()
    {
        LocalHingeAxisA = Vector3.Transform(Vector3.UnitZ,Quaternion.CreateFromAxisAngle(Vector3.UnitY,yaw)),
        LocalHingeAxisB = Vector3.UnitY, SpringSettings = new(24,1)
    };
    static AngularAxisMotor Motor(float speed, float yaw) => new()
    {
        LocalAxisA = Axle(yaw).LocalHingeAxisA, TargetVelocity = speed, Settings = new(16,.001f)
    };

    void AddWheel(float x, float z)
    {
        Vector3 offset = new(x,0,z);
        var wheel = Add(new Cylinder(.49f,.35f),Chassis.Position + offset - .49f*Vector3.UnitY,
            Quaternion.CreateFromAxisAngle(Vector3.UnitX,MathF.PI*.5f),1,Role.Vehicle,Form.Wheel,new(.98f,.35f,.98f),0x182333);
        var a=Chassis.Body.Handle;
        var b=wheel.Body.Handle;
        sim.Solver.Add(a,b,new PointOnLineServo
        {
            LocalOffsetA = offset, LocalDirection = Vector3.UnitY, SpringSettings = new(26,1), ServoSettings = ServoSettings.Default
        });
        sim.Solver.Add(a,b,new LinearAxisServo
        {
            LocalOffsetA = offset, LocalPlaneNormal = -Vector3.UnitY, TargetOffset = .49f,
            SpringSettings = new(3.8f,.85f), ServoSettings = ServoSettings.Default
        });
        wheels.Add((sim.Solver.Add(a,b,Axle(0)), sim.Solver.Add(a,b,Motor(0,0)),x>0));
    }

    public void Step(float throttle = 0,float turn = 0)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if (Chassis.Position.Y < -4) ResetCar();
        seconds += Dt;
        steering += (Math.Clamp(turn,-1,1)*.53f-steering)*.1f;
        foreach(var w in wheels)
        {
            float yaw = w.front ? steering : 0;
            sim.Solver.ApplyDescription(w.axle, Axle(yaw));
            sim.Solver.ApplyDescription(w.motor, Motor(Math.Clamp(throttle,-1,1)*15,yaw));
        }
        Platform.Body.Velocity.Linear = Vector3.UnitY * ((1.76f-1.48f*MathF.Cos(seconds*1.45f) - Platform.Position.Y)/Dt);
        sim.Solver.ApplyDescription(doorDrive,Drive(Quaternion.CreateFromAxisAngle(Vector3.UnitY,GateOpen ? 1.52f : 0)));
        sim.Solver.ApplyDescription(lidDrive,Drive(Quaternion.CreateFromAxisAngle(Vector3.UnitX,ChestOpen ? -1.6f : 0)));
        if (Wind)
            foreach (var p in sheet)
                if (p.Draggable)
                    p.Body.ApplyLinearImpulse(new Vector3(.0004f,0,.0034f*MathF.Sin(seconds*3.2f+p.Position.X)+.0016f));
        events.Pressed = false;
        sim.Timestep(Dt);
        pressHold = events.Pressed ? .3f : Math.Max(pressHold-Dt,0);
        foreach(var p in events.Fractures) Dismantle(p,true);
        events.Fractures.Clear();
        foreach(var p in Parts)
            if (p.Kind is Role.Shard or Role.Brick or Role.Crate && p.Position.Y < -6) Dismantle(p,false);
    }

    public bool Dismantle(Part p, bool fragment)
    {
        if (p.Kind is not (Role.Shard or Role.Brick or Role.Crate) || !Contains(p)) return false;
        if (Held==p) Drop();
        var pos = p.Position;
        var rot = p.Rotation;
        var velocity = p.Body.Velocity.Linear;
        var shape = p.Body.Collidable.Shape;
        sim.Bodies.Remove(p.Body.Handle);
        sim.Shapes.RemoveAndDispose(shape,pool);
        events.Parts.Remove(p.Body.Handle);
        if (fragment && p.Kind==Role.Crate)
        {
            Fractured++;
            if (Parts.Count+8<=Budget)
                for(int i=0;i<8;i++)
                {
                    var direction = Vector3.Transform(new Vector3((i&1)*2-1,(i&2)-1,(i&4)/2-1),rot);
                    var shard=Box(Role.Shard,pos + direction*p.Size*.25f,p.Size*.467f,.25f,i%3==0? 0xbf704bu : 0xe9ac64u,rot);
                    shard.Body.Velocity.Linear = velocity*.5f + direction*1.6f;
                }
        }
        return true;
    }

    internal bool Contains(Part p) => events.Parts.TryGetValue(p.Body.Handle,out var live) && ReferenceEquals(p,live);

    public void ResetCar()
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if (Held?.Kind == Role.Vehicle) Drop();
        foreach(var (part,pose) in vehicle)
        {
            part.Body.Pose=pose;
            part.Body.Velocity=default;
            part.Body.UpdateBounds();
        }
        steering=0;
    }

    struct Picker(Events events) : IRayHitHandler
    {
        public Part? Hit;
        public bool AllowTest(CollidableReference c) => events.Parts[c.BodyHandle].Kind!=Role.Fabric;
        public bool AllowTest(CollidableReference c,int childIndex) => true;
        public void OnRayHit(in RayData ray, ref float max, float t, in Vector3 normal, CollidableReference c,int index)
        {
            max=t;
            Hit=events.Parts[c.BodyHandle];
            Distance=t;
            Normal=normal;
        }
        public float Distance;
        public Vector3 Normal;
    }

    public Part? Pick(Vector3 from, Vector3 ray, out Vector3 hit, out Vector3 normal)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        var picker=new Picker(events);
        sim.RayCast(from,ray,120,ref picker);
        hit=from+picker.Distance*ray;
        normal=picker.Normal;
        return picker.Hit;
    }

    OneBodyLinearServo Cursor(Vector3 target) => new()
    {
        Target = target, LocalOffset = dragOffset, SpringSettings = new(9,.93f), ServoSettings = new(24,0,650)
    };
    public void Grab(Part part, Vector3 hit)
    {
        if(!Contains(part) || !part.Draggable) return;
        Drop();
        Held=part;
        dragOffset=Vector3.Transform(hit-part.Position,Quaternion.Conjugate(part.Rotation));
        drag=sim.Solver.Add(part.Body.Handle,Cursor(hit));
    }
    public void Pull(Vector3 point)
    {
        if (drag is { } d) sim.Solver.ApplyDescription(d,Cursor(Vector3.Clamp(point,new(-11.6f,.1f,-7.6f),new(11.6f,10,7.6f))));
    }
    public void Drop()
    {
        if (drag is { } d) sim.Solver.Remove(d);
        drag=null;
        Held=null;
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed=true;
        sim.Dispose();
        pool.Clear();
        events.Parts.Clear();
        Held=null;
        drag=null;
    }
}


