using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    private sealed class PatchResource : IDisposable
    {
        internal readonly WaterPatch Patch = new();
        internal WaterPatch? Outer;
        internal bool Wide;
        internal int Frame;
        ID3D11Texture2D? texture;
        ID3D11ShaderResourceView? view;
        ID3D11Texture2D? shoreTexture;
        ID3D11ShaderResourceView? shoreView;
        int uploadedVersion, outerVersion;
        int sampleVersion, outerSampleVersion;
        internal bool Uses(ID3D11ShaderResourceView resource) => resource == view;

        // One array per field keeps both scales in the same batch and in
        // the same depth pass. Slices cannot bleed together under filtering.
        static unsafe void UploadSlice<T>(ID3D11DeviceContext context,ID3D11Texture2D texture,
            uint slice,T[] values) where T:unmanaged
        {
            fixed(T* start=values)
                context.UpdateSubresource(texture,slice,null,(nint)start,(uint)(WaterPatch.Size*sizeof(T)),0);
        }

        internal ID3D11ShaderResourceView Upload(ID3D11Device device, ID3D11DeviceContext context)
        {
            if (texture == null)
            {
                texture=device.CreateTexture2D(new Texture2DDescription(Format.R32G32B32A32_Float,
                    WaterPatch.Size,WaterPatch.Size,arraySize:2,mipLevels:1,bindFlags:BindFlags.ShaderResource));
                view=device.CreateShaderResourceView(texture);
            }
            // Keep the last simulation step resident when the editor is paused
            // or the display refresh rate exceeds the fixed water step.
            if (sampleVersion!=Patch.SampleVersion)
            {
                UploadSlice(context,texture,0,Patch.Samples);
                sampleVersion=Patch.SampleVersion;
            }
            if (Wide && outerSampleVersion!=Outer!.SampleVersion)
            {
                UploadSlice(context,texture,1,Outer.Samples);
                outerSampleVersion=Outer.SampleVersion;
            }
            return view!;
        }

        internal ID3D11ShaderResourceView? UploadShore(ID3D11Device device, ID3D11DeviceContext context)
        {
            bool far=Wide && Outer!.HasShore;
            if (!Patch.HasShore && !far) return null;
            if (shoreTexture == null)
            {
                shoreTexture=device.CreateTexture2D(new Texture2DDescription(Format.R32G32_Float,
                    WaterPatch.Size,WaterPatch.Size,arraySize:2,mipLevels:1,bindFlags:BindFlags.ShaderResource));
                shoreView=device.CreateShaderResourceView(shoreTexture);
            }
            if (Patch.HasShore && uploadedVersion != Patch.ShoreVersion)
            {
                UploadSlice(context,shoreTexture,0,Patch.Shore);
                uploadedVersion=Patch.ShoreVersion;
            }
            if (far && outerVersion != Outer!.ShoreVersion)
            {
                UploadSlice(context,shoreTexture,1,Outer.Shore);
                outerVersion=Outer.ShoreVersion;
            }
            return shoreView;
        }

        public void Dispose()
        {
            shoreView?.Dispose(); shoreTexture?.Dispose();
            view?.Dispose(); texture?.Dispose();
        }
    }

    // Render buffers alternate object copies. Preserve the wake across those
    // copies while still retiring history when an actual water entity disappears.
    readonly Dictionary<long,PatchResource> _waterPatches = [];
    readonly List<long> _lostPatches = [];

    readonly ID3D11VertexShader _impactVS;
    readonly ID3D11PixelShader _impactPS;
    ID3D11Buffer? _sprayBuffer;
    ID3D11ShaderResourceView? _sprayView;

    // Reuse one discardable upload across all oceans. Rendering during the
    // transparent pass retains the opaque depth test against the actual cliff.
    unsafe void DrawImpacts(ID3D11ShaderResourceView contact)
    {
        foreach (var entry in _waterPatches.Values)
        {
            if (!entry.Uses(contact)) continue;
            var near=entry.Patch.Airborne;
            ReadOnlySpan<WaterPatch.Spray> far=entry.Wide ? entry.Outer!.Airborne : [];
            if (near.IsEmpty && far.IsEmpty) return;
            const int capacity=WaterPatch.Capacity*2;
            uint stride=(uint)Unsafe.SizeOf<WaterPatch.Spray>();
            _sprayBuffer ??= Own(_device.CreateBuffer(capacity*stride,BindFlags.ShaderResource,
                ResourceUsage.Dynamic,CpuAccessFlags.Write,ResourceOptionFlags.BufferStructured,stride));
            _sprayView ??= Own(_device.CreateShaderResourceView(_sprayBuffer,View(capacity)));
            var mapped=_context.Map(_sprayBuffer,0,MapMode.WriteDiscard);
            int count=0;
            try
            {
                var output=new Span<WaterPatch.Spray>(mapped.DataPointer.ToPointer(),capacity);
                for (int layer=0;layer<2;layer++)
                foreach (var particle in layer==0 ? near : far)
                {
                    // Both grids keep their history through a camera move.
                    // Composite each droplet only in its grid's visible region.
                    var p=new Vector2(particle.Position.X,particle.Position.Z);
                    float blend=entry.Wide ? entry.Patch.Coverage(p) : 1;
                    float opacity=layer==0 ? blend : (1-blend)*entry.Outer!.Coverage(p);
                    if (opacity<=0) continue;
                    var d=particle;
                    d.Opacity*=opacity;
                    output[count++]=d;
                }
            }
            finally { _context.Unmap(_sprayBuffer,0); }
            if(count==0) return;
            _context.VSSetShaderResource(17,_sprayView);
            _context.VSSetShader(_impactVS);
            _context.PSSetShader(_impactPS);
            _context.Draw((uint)count*6,0);
            _context.VSSetShaderResource(17,null!);
            DrawCalls++;
            return;
        }
    }

    private DrawCommand BindWaterPatch(Scene scene, RenderFrame input, GameObject owner,
        WaterFlowComponent flow, DrawCommand draw)
    {
        var data=draw.Data;
        var world=data.World;
        if (world.M22<=0 || Math.Abs(world.M12)+Math.Abs(world.M32)+Math.Abs(world.M21)+Math.Abs(world.M23)>.0001f)
            return draw;
        if (!_waterPatches.TryGetValue(owner.RenderIdentity,out var entry))
        {
            // Bound working memory even if a scene contains thousands of pools.
            if (_waterPatches.Count>=6) return draw;
            _waterPatches.Add(owner.RenderIdentity,entry=new PatchResource());
        }
        entry.Frame=_frameNumber;
        bool local=entry.Patch.Advance(scene,owner,flow,input);
        entry.Wide=false;
        if (data.Swell.Z>0 && !entry.Patch.ContainsWater(world))
        {
            entry.Outer ??= new WaterPatch(.5f);
            entry.Wide=entry.Outer.Advance(scene,owner,flow,input,entry.Patch);
            if (entry.Wide)
                data.OuterContact=new(entry.Outer.Origin,entry.Outer.Cell,entry.Outer.HasShore ? 1 : 0);
        }
        if (!local && !entry.Wide) return draw;
        data.Contact = new(entry.Patch.Origin, entry.Patch.Cell, flow.Interaction);
        data.Transmission.X = world.M42;
        if (owner.Source=="水流" && !flow.FollowRiver && data.Swell.Z==0 && owner.Meshes[0].VertexCount==4)
        {
            // Even still water needs vertices for impact rings. The authored
            // primitive stays a quad and switches back when the tank settles.
            data.Swell.W = flow.WaveLength;
            var mesh=OceanGrid(world,Math.Min(flow.WaveLength,4));
            var gpu=PrepareMesh(owner,0,mesh,false);
            var geometry=gpu.Geometry(0);
            TriangleCount+=((int)geometry.Count-(int)draw.Geometry.Count)/3;
            draw=draw with { Mesh=gpu, Geometry=geometry };
        }
        var shore=entry.UploadShore(_device,_context);
        data.Transmission.Z=entry.Patch.HasShore ? 1 : 0;
        return draw with { Data=data, Disturbance=entry.Upload(_device,_context), NearShore=shore };
    }

    void RetireWaterPatches()
    {
        foreach (var (owner,entry) in _waterPatches)
            if (entry.Frame!=_frameNumber) _lostPatches.Add(owner);
        foreach(var owner in _lostPatches)
            if(_waterPatches.Remove(owner,out var entry))entry.Dispose();
        _lostPatches.Clear();
    }
}
