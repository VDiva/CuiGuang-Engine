using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    readonly record struct TerrainShape(float Width, float Depth, float Height, int Columns, int Rows, int Resolution);

    sealed class TerrainPatch
    {
        public readonly GameObject Proxy = new("Terrain");
        public readonly MeshRendererComponent Settings;
        public readonly MaterialSlot Slot = new() { AlphaMode = MaterialAlphaMode.Opaque, DoubleSided = true };
        public TerrainShape Shape;
        public TextureMap? Heights;
        public readonly Dictionary<(int Column,int Row,int Stride),Mesh> Levels = [];
        public TerrainPatch() => Settings = Proxy.Add(new MeshRendererComponent());
    }

    static readonly Material TerrainMaterial = new("Terrain",.8f);

    void QueueTerrain(GameObject owner, TerrainRendererComponent terrain, TerrainPatch patch, RenderFrame frame, uint passes)
    {
        var world = owner.World;
        if (!(terrain.Width > 0 && terrain.Depth > 0) || !Matrix4x4.Invert(world,out var inverse)) return;
        var normal = Matrix4x4.Transpose(inverse);
        var heights = Atlas(frame.AssetRoot,terrain.HeightMap);
        SceneParticles.TerrainHeightSource(terrain,heights);
        var shape = new TerrainShape(terrain.Width,terrain.Depth,terrain.Height,
            Math.Clamp(terrain.ChunksX,1,16), Math.Clamp(terrain.ChunksZ,1,16),
            terrain.ChunkResolution switch { < 16 => 8, < 32 => 16, < 64 => 32, _ => 64 });
        if (shape != patch.Shape || !ReferenceEquals(heights,patch.Heights))
        {
            patch.Levels.Clear();
            patch.Heights = heights;
            patch.Shape = shape;
        }
        var slot = patch.Slot;
        slot.Normal = Atlas(frame.AssetRoot,terrain.NormalTexture);
        slot.NormalStrength = Math.Clamp(terrain.NormalStrength,0,8);
        slot.Albedo = Atlas(frame.AssetRoot,terrain.Texture);
        slot.Roughness = Math.Clamp(terrain.Roughness,.095f,1);
        slot.Tint = owner.Tint*terrain.Tint;
        slot.Tiling = new Vector2(shape.Width,shape.Depth)/Math.Max(.001f,terrain.TextureScale);
        patch.Settings.ReceiveShadows = terrain.ReceiveShadows;
        var proxy = patch.Proxy;
        proxy.Meshes.Clear();
        proxy.MaterialSlots.Clear();
        int selectedCount = shape.Columns*shape.Rows;
        proxy.Meshes.EnsureCapacity(selectedCount);
        bool selected = IsSelected(owner);
        uint flags = terrain.CastShadows ? passes | LocalCaster : 1;
        var eye = Vector3.Transform(frame.CameraPosition,inverse);
        float width = shape.Width/shape.Columns, depth = shape.Depth/shape.Rows;
        for (int z=0; z<shape.Rows; z++)
        for (int x=0; x<shape.Columns; x++)
        {
            // Measure distance to the chunk footprint, not the terrain origin. Using
            // the same LOD in all passes keeps cast shadows attached to the surface.
            float left = x*width-shape.Width*.5f, top = z*depth-shape.Depth*.5f;
            var closest = new Vector3(Math.Clamp(eye.X,left,left+width),Math.Clamp(eye.Y,
                Math.Min(shape.Height,0),Math.Max(shape.Height,0)),Math.Clamp(eye.Z,top,top+depth));
            float distance = Vector3.Distance(Vector3.Transform(closest,world),frame.CameraPosition);
            float limit = terrain.LodDistance;
            int stride = limit <= 0 || distance < limit ? 1 : distance < limit*2 ? 2 : 4;
            if (!patch.Levels.TryGetValue((x,z,stride),out var mesh))
            {
                mesh = TerrainChunk(shape,heights,x,z,stride);
                patch.Levels.Add((x,z,stride),mesh);
            }
            int index = proxy.Meshes.Count;
            proxy.Meshes.Add(mesh);
            proxy.MaterialSlots[index] = slot;
            var gpu = PrepareMesh(proxy,index,mesh,false);
            TriangleCount += mesh.Indices.Length/3;
            QueueMesh(proxy,index,gpu,selected,world,normal,null,flags,slot,SurfaceModel.Standard);
        }
    }

    static Mesh TerrainChunk(TerrainShape shape, TextureMap? map, int column, int row, int stride)
    {
        int size = shape.Resolution, width = shape.Columns*size, depth = shape.Rows*size;
        var samples = map?.Bgra;
        float Height(int gx, int gz)
        {
            if (map == null) return 0;
            float u = gx/(float)width*(map.Width-1), v = gz/(float)depth*(map.Height-1);
            int x = (int)u, y = (int)v;
            int a = 4*(y*map.Width+x)+2, b = x+1 < map.Width ? a+4 : a;
            int jump = y+1 < map.Height ? 4*map.Width : 0;
            float top = float.Lerp(samples![a],samples[b],u-x);
            float bottom = float.Lerp(samples[a+jump],samples[b+jump],u-x);
            return shape.Height*(float.Lerp(top,bottom,v-y)/255);
        }

        // Vertices on shared chunk borders use the full-resolution global grid.
        // Every LOD computes the very same positions, normals and UVs there.
        int cells = size/stride;
        var lookup = new int[(size+1)*(size+1)];
        var vertices = new List<Vertex>((cells+1)*(cells+1)+4*size);
        var indices = new List<int>(cells*cells*6+24*size);
        int At(int x, int z)
        {
            int address = z*(size+1)+x;
            if (lookup[address] != 0) return lookup[address]-1;
            int gx = column*size+x, gz = row*size+z;
            int x0 = Math.Max(0,gx-1), x1 = Math.Min(width,gx+1);
            int z0 = Math.Max(0,gz-1), z1 = Math.Min(depth,gz+1);
            float slopeX = (Height(x1,gz)-Height(x0,gz))*width / ((x1-x0)*shape.Width);
            float slopeZ = (Height(gx,z1)-Height(gx,z0))*depth / ((z1-z0)*shape.Depth);
            var uv = new Vector2(gx/(float)width,gz/(float)depth);
            Vector3 p = new((uv.X-.5f)*shape.Width,Height(gx,gz),(uv.Y-.5f)*shape.Depth);
            vertices.Add(new(p,Vector3.Normalize(new(-slopeX,1,-slopeZ)),Vector4.One,uv));
            lookup[address] = vertices.Count;
            return vertices.Count-1;
        }
        void Triangle(int a,int b,int c) { indices.Add(a); indices.Add(b); indices.Add(c); }
        int center = 0, last = 0;
        void Stitch(int next)
        {
            Triangle(center,last,next);
            last = next;
        }
        for (int z=0; z<size; z+=stride)
        for (int x=0; x<size; x+=stride)
        {
            int farX = x+stride, farZ = z+stride;
            if (stride == 1 || x > 0 && farX < size && z > 0 && farZ < size)
            {
                int a=At(x,z), b=At(x,farZ), c=At(farX,z), d=At(farX,farZ);
                Triangle(a,b,c);
                Triangle(c,b,d);
                continue;
            }
            // A fan stitches the coarse interior to each high-resolution boundary.
            // Corners can have two subdivided edges. No overlapping skirts are needed.
            center = At(x+stride/2,z+stride/2);
            last = At(x,z);
            for (int i=0; i<stride; ) { i+=x==0 ? 1 : stride; Stitch(At(x,z+i)); }
            for (int i=0; i<stride; ) { i+=farZ==size ? 1 : stride; Stitch(At(x+i,farZ)); }
            for (int i=0; i<stride; ) { i+=farX==size ? 1 : stride; Stitch(At(farX,farZ-i)); }
            for (int i=0; i<stride; ) { i+=z==0 ? 1 : stride; Stitch(At(farX-i,z)); }
        }
        return new(vertices.ToArray(),indices.ToArray(),TerrainMaterial);
    }
}
