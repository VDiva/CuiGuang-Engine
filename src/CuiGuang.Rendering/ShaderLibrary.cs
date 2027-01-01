using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
#if NET10_0_OR_GREATER
using System.Collections.Concurrent;
using Vortice.D3DCompiler;
#else
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Build.Framework;
#endif

namespace CuiGuang.Rendering
{
    // This source is compiled both by the renderer and by RoslynCodeTaskFactory.
    // Keep permutations and preprocessing identical for embedded and dynamic shaders.
    internal static class ShaderLibrary
    {
        internal static string Source(string asset, string mode, uint samples, Func<string,string> read)
        {
            string source = read(asset);
            if (asset == "ClusterDepth") return "#define SAMPLES " + samples + "\n" + source;
            if (asset != "Scene") return source;
            source = "#define SAMPLES " + samples + "\n" +
                source.Replace("// CG_VISUAL_COMPONENTS", read("VisualComponents"))
                      .Replace("// CG_RENDER_QUALITY", read("RenderQuality"))
                      .Replace("// CG_CLOUDS", read("Clouds"))
                      .Replace("// CG_WEATHER_FUNCTIONS", read("Weather"))
                      .Replace("// CG_SURFACE_FUNCTIONS", read("Surface"))
                      .Replace("// CG_DEFERRED_FUNCTIONS", read("Deferred"));
            if (mode == "Standard") return source;
            return (mode == "Studio" ? "#define CG_STUDIO 1\n" : "#define CG_STILL 1\n") +
                (mode == "Moonlight" ? "#define CG_MOON 1\n" : "") +
                source.Replace("// CG_STILL_FUNCTIONS", read("Photo"));
        }

        // The material passes emit a runtime coverage mask. Only passes reading
        // multisampled textures need distinct Scene bytecode for each sample count.
        internal static uint SampleVariant(string asset,uint samples,string entry) =>
            asset=="Scene" && entry!="PSDeferred" && entry!="PSInterior" && entry!="PSPost" && entry!="PSDepth" ? 1u : samples;
        internal static string Key(string asset, string mode, uint samples, string entry) =>
            asset + "." + mode + "." + SampleVariant(asset,samples,entry) + "." + entry;
        internal static string Target(string entry) => entry.StartsWith("VS",StringComparison.Ordinal) ? "vs_5_0" :
            entry.StartsWith("CS",StringComparison.Ordinal) ? "cs_5_0" : "ps_5_0";
        internal static string Resource(string asset) => "CuiGuang.Rendering.Shaders." + asset + ".hlsl";

#if NET10_0_OR_GREATER
        static readonly Dictionary<string,byte[]> Built = Load();
        static readonly ConcurrentDictionary<string, Lazy<ReadOnlyMemory<byte>>> Dynamic = new();

        static Dictionary<string,byte[]> Load()
        {
            var result = new Dictionary<string,byte[]>(StringComparer.Ordinal);
            using var stream = typeof(Renderer).Assembly.GetManifestResourceStream("CuiGuang.ShaderLibrary");
            if (stream == null) return result;
            using var reader = new BinaryReader(stream);
            var blobs = new List<byte[]>();
            while (stream.Position < stream.Length)
            {
                string name = reader.ReadString();
                int index = reader.ReadInt32();
                if (index == blobs.Count) blobs.Add(reader.ReadBytes(reader.ReadInt32()));
                result.Add(name,blobs[index]);
            }
            return result;
        }

        internal static string Read(string asset)
        {
            using var reader = new StreamReader(typeof(Renderer).Assembly.GetManifestResourceStream(Resource(asset))
                ?? throw new InvalidDataException($"Missing shader {asset}.hlsl"));
            return reader.ReadToEnd();
        }

        internal static ReadOnlyMemory<byte> Get(string asset,string entry,RenderProfile profile=RenderProfile.Standard,uint samples=1)
        {
            string mode=profile.ToString();
            string key=Key(asset,mode,samples,entry);
            if (Built.TryGetValue(key,out var code)) return code;
            return Dynamic.GetOrAdd(key,_=>new Lazy<ReadOnlyMemory<byte>>(() =>
                Compiler.Compile(Source(asset,mode,SampleVariant(asset,samples,entry),Read),entry,Resource(asset),Target(entry),
                    ShaderFlags.OptimizationLevel3))).Value;
        }
#endif
    }

#if !NET10_0_OR_GREATER
    // Build-time only. D3DCompiler_47 ships with Windows, no FXC or SDK installation needed.
    public sealed class CompileCuiGuangShaders : Microsoft.Build.Utilities.Task
    {
        [Required] public string DirectoryPath {get;set;}
        [Required] public string Destination {get;set;}

        [DllImport("d3dcompiler_47.dll",ExactSpelling=true,CharSet=CharSet.Ansi)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int D3DCompile(byte[] source,UIntPtr length,string file,IntPtr macros,IntPtr include,
            string entry,string target,uint flags,uint effects,out IntPtr code,out IntPtr diagnostics);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate IntPtr BlobMethod(IntPtr self);

        static byte[] Bytes(IntPtr blob)
        {
            // ID3DBlob::GetBufferPointer / GetBufferSize follow the three IUnknown methods.
            var table = Marshal.ReadIntPtr(blob);
            var data = Marshal.GetDelegateForFunctionPointer<BlobMethod>(Marshal.ReadIntPtr(table,3*IntPtr.Size))(blob);
            var size = Marshal.GetDelegateForFunctionPointer<BlobMethod>(Marshal.ReadIntPtr(table,4*IntPtr.Size))(blob);
            var result = new byte[size.ToInt32()];
            Marshal.Copy(data,result,0,result.Length);
            return result;
        }

        static byte[] Compile(string asset,string entry,byte[] source)
        {
            const uint optimizationLevel3 = 1u << 15;
            IntPtr code,errors;
            int hr = D3DCompile(source,(UIntPtr)source.Length,ShaderLibrary.Resource(asset),IntPtr.Zero,IntPtr.Zero,
                entry,ShaderLibrary.Target(entry),optimizationLevel3,0,out code,out errors);
            try
            {
                if (hr < 0) throw new InvalidDataException(asset + "." + entry + ": " +
                    (errors == IntPtr.Zero ? hr.ToString("X8") : Encoding.UTF8.GetString(Bytes(errors)).TrimEnd('\0')));
                return Bytes(code);
            }
            finally
            {
                if (code!=IntPtr.Zero) Marshal.Release(code);
                if (errors!=IntPtr.Zero) Marshal.Release(errors);
            }
        }

        public override bool Execute()
        {
            // The large scene permutations can take longer than another edit.
            // Never give older bytecode a timestamp newer than its inputs.
            var started = DateTime.UtcNow;
            var jobs = new SortedDictionary<string,Func<byte[]>>(StringComparer.Ordinal);
            Func<string,string> read = name => File.ReadAllText(Path.Combine(DirectoryPath,name+".hlsl"));
            Action<string,string,uint,string> add = (asset,mode,samples,entries) =>
            {
                byte[] source = Encoding.UTF8.GetBytes(ShaderLibrary.Source(asset,mode,samples,read));
                foreach (string entry in entries.Split(' '))
                    if (ShaderLibrary.SampleVariant(asset,samples,entry)==samples)
                        jobs.Add(ShaderLibrary.Key(asset,mode,samples,entry),()=>Compile(asset,entry,source));
            };
            foreach (string mode in new[]{"Standard","GoldenHour","Moonlight","Studio"})
            foreach (uint samples in new[]{1u,4u})
                add("Scene",mode,samples,
                    "VSMain VSBatch PSMain VSShadow VSFarShadow VSShadowBatch VSFarShadowBatch PSShadowMask PSReflector VSSkin VSSkinShadow VSSkinFarShadow VSSky PSSky PSPost VSWeather PSWeather" +
                    " VSSpray PSSpray VSImpact PSImpact PSGBuffer PSMaterial PSDeferred" + (samples>1 ? " PSDepth PSInterior" : ""));
            add("Hud","Standard",1,"VSHud PSHud VSText PSText");
            add("ViewHandles","Standard",1,"VS PS");
            add("Particles","Standard",1,"VS PS CSAdvance");
            add("ObjectMotion","Standard",1,"VSMotion PSMotion");
            add("Spatial","Standard",1,"PSScale");
            add("PostEffects","Standard",1,"PSMeter PSBloom PSReduce PSUpsample PSFinish PSTemporal");
            add("Scene","Standard",1,"PSAmbientOcclusion PSCloudLayer PSCloudSun");
            add("ClusterDepth","Standard",1,"CSDepthTiles CSDepthReduce");
            add("ClusterDepth","Standard",4,"CSDepthTiles");
            add("ClusterCull","Standard",1,"CSCompact");

            var keys = jobs.Keys.ToArray();
            var compiled = new byte[keys.Length][];
            try
            {
                Parallel.For(0,keys.Length,new ParallelOptions {MaxDegreeOfParallelism=Math.Min(6,Environment.ProcessorCount)},
                    i=>compiled[i]=jobs[keys[i]]());
            }
            catch (AggregateException ex)
            {
                foreach (var error in ex.Flatten().InnerExceptions) Log.LogError(error.Message);
                return false;
            }

            // Write in key order and share identical programs between profiles.
            var blobs = new List<byte[]>();
            using (var output = new BinaryWriter(File.Create(Destination)))
            for (int i=0;i<keys.Length;i++)
            {
                var bytes = compiled[i];
                int index = blobs.FindIndex(b=>b.Length==bytes.Length && b.SequenceEqual(bytes));
                output.Write(keys[i]);
                output.Write(index<0 ? blobs.Count : index);
                if (index>=0) continue;
                blobs.Add(bytes);
                output.Write(bytes.Length);
                output.Write(bytes);
            }
            File.SetLastWriteTimeUtc(Destination,started);
            return true;
        }
    }
#endif
}
