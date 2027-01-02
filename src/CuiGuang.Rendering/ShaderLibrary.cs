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
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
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
            if (asset == "SpriteBatch") return Source("Scene",mode,1,read) + "\n" + source;
            if (asset == "SmokeLighting") return Source("Scene",mode,1,read) + "\n" + source;
            if (asset == "RainGlass") return Source("Scene",mode,1,read) + "\n" + source;
            if (asset == "ClearSea") return Source("Scene",mode,1,read) + "\n" + read("SeaWaves") + "\n" + source;
            if (asset == "SeaFocus") return read("SeaWaves") + "\n" + source;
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
            asset=="Scene" && entry!="PSDeferred" && entry!="PSDeferredSplit" && entry!="PSInterior" &&
                entry!="PSPost" && entry!="PSDepth" ? 1u : samples;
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
        public string CacheDirectory {get;set;}
        public int SharedCompilerSlots {get;set;}
        const uint OptimizationLevel3 = 1u << 15;
        int reused;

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
            IntPtr code,errors;
            int hr = D3DCompile(source,(UIntPtr)source.Length,ShaderLibrary.Resource(asset),IntPtr.Zero,IntPtr.Zero,
                entry,ShaderLibrary.Target(entry),OptimizationLevel3,0,out code,out errors);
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

        [DllImport("d3dcompiler_47.dll",ExactSpelling=true,CharSet=CharSet.Ansi)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int D3DPreprocess(byte[] source,UIntPtr length,string file,IntPtr macros,IntPtr include,
            out IntPtr code,out IntPtr diagnostics);

        static string Digest(byte[] data)
        {
            using (var hash=SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(data));
        }

        // Scene has many entry points. Keep declarations, globals, resource bindings and
        // unknown constructs common. Only omit the interiors of simple free functions
        // that cannot be referenced by this entry. Compile the original bytes as usual.
        sealed class Dependencies
        {
            static readonly Regex Header = new Regex(
                @"^\s*(?:\[\s*earlydepthstencil\s*\]\s*)?[A-Za-z_]\w*\s+(?<name>[A-Za-z_]\w*)\s*\([^{};]*\)\s*(?::\s*\w+)?\s*$");
            static readonly Regex Identifier = new Regex(@"[A-Za-z_][A-Za-z0-9_]*");
            readonly Dictionary<string,List<string>> edges = new Dictionary<string,List<string>>();
            readonly List<KeyValuePair<string,string>> bodies = new List<KeyValuePair<string,string>>();
            readonly List<string> roots = new List<string>();
            string shared;

            public static Dependencies Read(byte[] source)
            {
                string raw=Encoding.UTF8.GetString(source);
                if (raw.Contains("__") || Regex.IsMatch(raw,@"#\s*(pragma|include|line)\b")) return null;
                IntPtr code,errors;
                int hr=D3DPreprocess(source,(UIntPtr)source.Length,ShaderLibrary.Resource("Scene"),
                    IntPtr.Zero,IntPtr.Zero,out code,out errors);
                try
                {
                    if (hr<0) return null;
                    string text=Encoding.UTF8.GetString(Bytes(code)).TrimEnd('\0');
                    text=Regex.Replace(text,@"(?m)^[ \t]*#[ \t]*line\b[^\r\n]*","");
                    if (text.IndexOfAny(new[]{'#','"','\'','\\'})>=0 || text.Contains("//") || text.Contains("/*")) return null;
                    var graph=new Dependencies();
                    return graph.Scan(text) ? graph : null;
                }
                finally
                {
                    if (code!=IntPtr.Zero) Marshal.Release(code);
                    if (errors!=IntPtr.Zero) Marshal.Release(errors);
                }
            }

            bool Scan(string text)
            {
                var common=new StringBuilder();
                var globals=new StringBuilder();
                int start=0,header=0;
                for (int i=0;i<text.Length;i++)
                {
                    if (text[i]=='}') return false;
                    if (text[i]==';') header=i+1;
                    if (text[i]!='{') continue;
                    int open=i,depth=1;
                    while (++i<text.Length)
                    {
                        if (text[i]=='{') depth++;
                        if (text[i]=='}' && --depth==0) break;
                    }
                    if (depth!=0) return false;
                    var match=Header.Match(text.Substring(header,open-header));
                    if (match.Success)
                    {
                        var name=match.Groups["name"];
                        int pos=header+name.Index;
                        common.Append(text,start,open+1-start);
                        // A declaration by itself does not make its own body reachable.
                        globals.Append(text,start,pos-start).Append(' ').Append(text,pos+name.Length,open+1-pos-name.Length);
                        string body=text.Substring(open+1,i-open-1);
                        bodies.Add(new KeyValuePair<string,string>(name.Value,Digest(Encoding.UTF8.GetBytes(body))));
                        List<string> references;
                        if (!edges.TryGetValue(name.Value,out references)) edges.Add(name.Value,references=new List<string>());
                        // Count all identifiers and merge overloads. False positives only cost a cache miss.
                        foreach (Match id in Identifier.Matches(body)) references.Add(id.Value);
                        start=i;
                    }
                    header=i+1;
                }
                common.Append(text,start,text.Length-start);
                globals.Append(text,start,text.Length-start);
                shared=Digest(Encoding.UTF8.GetBytes(common.ToString()));
                foreach (Match id in Identifier.Matches(globals.ToString())) if (edges.ContainsKey(id.Value)) roots.Add(id.Value);
                foreach (var list in edges.Values) list.RemoveAll(id=>!edges.ContainsKey(id));
                return true;
            }

            public string For(string entry,string fallback)
            {
                // Always validate the complete source once per permutation, even
                // when edits are confined to an unused or malformed function.
                if (entry=="VSMain" || entry=="PSDepth" || !edges.ContainsKey(entry)) return fallback;
                var seen=new HashSet<string>();
                var pending=new Stack<string>(roots);
                pending.Push(entry);
                while (pending.Count>0)
                {
                    string name=pending.Pop();
                    if (seen.Add(name)) foreach (var id in edges[name]) pending.Push(id);
                }
                var key=new StringBuilder("scene-v1|").Append(shared);
                for (int i=0;i<bodies.Count;i++)
                    if (seen.Contains(bodies[i].Key)) key.Append('|').Append(i).Append('=').Append(bodies[i].Value);
                return key.ToString();
            }
        }

        // A hit never waits for another build. On a miss, serialize only the
        // same cache slot and input, then verify the winner's published bytes.
        // A bounded wait and optional locking keep an unavailable cache harmless.
        static Mutex TryOwnCompilation(string path,byte[] input,bool wait,out bool busy)
        {
            busy = false;
            Mutex gate = null;
            try
            {
                using (var hash = SHA256.Create())
                {
                    var scope = Path.GetFullPath(path).ToUpperInvariant()+"|"+BitConverter.ToString(input);
                    gate = new Mutex(false,@"Local\CuiGuang.Shader."+BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(scope))));
                }
                if (gate.WaitOne(wait ? TimeSpan.FromMinutes(3) : TimeSpan.Zero)) return gate;
                busy = !wait;
            }
            catch (AbandonedMutexException) { return gate; }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                e is WaitHandleCannotBeOpenedException || e is ArgumentException || e is NotSupportedException) {}
            if (gate != null) gate.Dispose();
            return null;
        }

        // Jobs sharing a cache should use the same slot limit. A single build
        // still runs at most six workers. Hits don't acquire a compiler slot.
        Lazy<Mutex[]> compilerSlots;
        int slotCount;
        Mutex[] OpenCompilerSlots()
        {
            var slots = new Mutex[slotCount];
            try
            {
                using (var hash = SHA256.Create())
                {
                    var cache = Path.GetFullPath(CacheDirectory).TrimEnd('\\','/').ToUpperInvariant();
                    string group = @"Local\CuiGuang.ShaderSlots."+BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(cache)));
                    for (int i=0;i<slots.Length;i++) slots[i]=new Mutex(false,group+"."+i);
                }
                return slots;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                e is WaitHandleCannotBeOpenedException || e is ArgumentException || e is NotSupportedException)
            {
                foreach (var slot in slots) if (slot!=null) slot.Dispose();
                return null;
            }
        }

        byte[] CompileShared(string asset,string entry,byte[] source,bool wait)
        {
            var slots = compilerSlots.Value;
            if (slots==null) return Compile(asset,entry,source);
            int index;
            try { index=WaitHandle.WaitAny(slots,wait ? TimeSpan.FromMinutes(3) : TimeSpan.Zero); }
            catch (AbandonedMutexException e) { index=e.MutexIndex; }
            if (index==WaitHandle.WaitTimeout && !wait) return null;
            if (index<0 || index>=slots.Length) return Compile(asset,entry,source);
            try { return Compile(asset,entry,source); }
            finally { slots[index].ReleaseMutex(); }
        }

        // Keep one prior revision per variant for undo/redo and branch switches.
        // Both revisions must pass the same input and bytecode checks.
        byte[] GetOrCompile(string key,string asset,string entry,byte[] source,string fingerprint,string whole,bool wait)
        {
            if (CacheDirectory == null) return Compile(asset,entry,source);
            string path = Path.Combine(CacheDirectory,key+".bin");
            using (var hash = SHA256.Create())
            {
                var suffix = "|"+ShaderLibrary.Resource(asset)+"|"+entry+"|"+ShaderLibrary.Target(entry);
                var input = hash.ComputeHash(Encoding.UTF8.GetBytes(fingerprint+suffix));
                bool current;
                byte[] code = ReadCached(path,hash,input,fingerprint,whole,suffix,out current);
                if (current) { Interlocked.Increment(ref reused); return code; }
                bool busy;
                var gate = TryOwnCompilation(path,input,wait,out busy);
                if (busy) return null;
                try
                {
                    if (gate != null)
                    {
                        code = ReadCached(path,hash,input,fingerprint,whole,suffix,out current) ?? code;
                        if (current) { Interlocked.Increment(ref reused); return code; }
                    }
                    // Check the prior revision only on a miss, while holding
                    // the input gate if available. Promote a hit for the next edit.
                    if (code == null)
                        code = ReadCached(path+".previous",hash,input,fingerprint,whole,suffix,out current);
                    if (code == null)
                    {
                        code = CompileShared(asset,entry,source,wait);
                        if (code == null) return null;
                    }
                    else Interlocked.Increment(ref reused);
                    Publish(path,hash,input,code);
                    return code;
                }
                finally
                {
                    if (gate != null) { gate.ReleaseMutex(); gate.Dispose(); }
                }
            }
        }

        byte[] ReadCached(string path,SHA256 hash,byte[] input,string fingerprint,string whole,string suffix,out bool current)
        {
            current = false;
            try
            {
                if (!File.Exists(path)) return null;
                using (var reader = new BinaryReader(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)))
                {
                    long length = reader.BaseStream.Length;
                    if (length<=64 || length>32*1024*1024) return null;
                    var stored = reader.ReadBytes(32);
                    bool exact = input.SequenceEqual(stored);
                    if (!exact && (whole==fingerprint || !stored.SequenceEqual(hash.ComputeHash(Encoding.UTF8.GetBytes(whole+suffix)))))
                        return null;
                    byte[] digest = reader.ReadBytes(32);
                    byte[] bytes = reader.ReadBytes((int)length-64);
                    if (bytes.Length!=length-64 || !digest.SequenceEqual(hash.ComputeHash(bytes))) return null;
                    current = exact;
                    return bytes;
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException) { return null; }
        }

        static void Publish(string path,SHA256 hash,byte[] input,byte[] code)
        {
            string tmp = path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                using (var writer = new BinaryWriter(File.Create(tmp)))
                {
                    writer.Write(input);
                    writer.Write(hash.ComputeHash(code));
                    writer.Write(code);
                }
                if (File.Exists(path)) File.Replace(tmp,path,path+".previous");
                else File.Move(tmp,path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                try { File.Delete(tmp); }
                catch (Exception ignored) when (ignored is IOException || ignored is UnauthorizedAccessException) {}
            }
        }

        public override bool Execute()
        {
            if (SharedCompilerSlots<0 || SharedCompilerSlots>8)
            {
                Log.LogError("ShaderCompilerSlots must be 0 (automatic) or 1 through 8.");
                return false;
            }
            int cores = Environment.ProcessorCount;
            int automatic = Math.Min(8,Math.Max(6,cores/2));
            slotCount = Math.Min(cores,SharedCompilerSlots==0 ? automatic : SharedCompilerSlots);
            // The large scene permutations can take longer than another edit.
            // Never give older bytecode a timestamp newer than its inputs.
            var started = DateTime.UtcNow;
            string compiler = "";
            if (!String.IsNullOrEmpty(CacheDirectory))
            {
                try
                {
                    Directory.CreateDirectory(CacheDirectory);
                    using (var stream=File.OpenRead(Path.Combine(Environment.SystemDirectory,"d3dcompiler_47.dll")))
                    using (var hash=SHA256.Create())
                        compiler=BitConverter.ToString(hash.ComputeHash(stream))+"|"+OptimizationLevel3;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    CacheDirectory=null;
                }
            }
            else CacheDirectory=null;
            var jobs = new SortedDictionary<string,Func<bool,byte[]>>(StringComparer.Ordinal);
            var graphs = new Dictionary<string,Dependencies>();
            // Repeated permutations and the full-source validation passes must
            // see the same text even if a file is saved during the build.
            var files = new Dictionary<string,string>(StringComparer.Ordinal);
            Func<string,string> read = name =>
            {
                string text;
                if (!files.TryGetValue(name,out text))
                    files.Add(name,text=File.ReadAllText(Path.Combine(DirectoryPath,name+".hlsl")));
                return text;
            };
            Action<string,string,uint,string> add = (asset,mode,samples,entries) =>
            {
                byte[] source = Encoding.UTF8.GetBytes(ShaderLibrary.Source(asset,mode,samples,read));
                string whole=Digest(source);
                Dependencies graph=null;
                if (CacheDirectory!=null && asset=="Scene" && !graphs.TryGetValue(whole,out graph))
                    graphs.Add(whole,graph=Dependencies.Read(source));
                foreach (string entry in entries.Split(' '))
                    if (ShaderLibrary.SampleVariant(asset,samples,entry)==samples)
                    {
                        string key=ShaderLibrary.Key(asset,mode,samples,entry);
                        string fingerprint=graph==null ? whole : graph.For(entry,whole);
                        jobs.Add(key,wait=>GetOrCompile(key,asset,entry,source,compiler+"|"+fingerprint,compiler+"|"+whole,wait));
                    }
            };
            foreach (string mode in new[]{"Standard","GoldenHour","Moonlight","Studio"})
            foreach (uint samples in new[]{1u,4u})
                add("Scene",mode,samples,
                    "VSMain VSBatch PSMain VSShadow VSFarShadow VSShadowBatch VSFarShadowBatch PSShadowMask PSReflector VSSkin VSSkinShadow VSSkinFarShadow VSSky PSSky PSPost VSWeather PSWeather" +
                    " VSSpray PSSpray VSImpact PSImpact PSGBuffer PSMaterial PSDeferred" + (samples>1 ? " PSDepth PSInterior" : ""));
            add("Scene","Standard",4,"PSDeferredSplit");
            add("Scene","Standard",1,"PSHalfBounce PSDeferredBounce PSOpaqueMaterial PSPostLit");
            foreach (string mode in new[]{"Standard","GoldenHour","Moonlight","Studio"})
                add("SpriteBatch",mode,1,"VSSpriteBatch");
            add("Hud","Standard",1,"VSHud PSHud VSText PSText");
            add("MeshOverlay","Standard",1,"VS PS");
            add("RainGlass","Standard",1,"PSRainGlass");
            add("ViewHandles","Standard",1,"VS PS");
            add("Particles","Standard",1,"VS PS CSAdvance");
            add("ObjectMotion","Standard",1,"VSMotion VSMotionDeformed VSMotionSkin PSMotion");
            add("Spatial","Standard",1,"PSScale");
            add("PostEffects","Standard",1,"PSMeter PSMeterHistogram PSLocalExposure PSBloom PSReduce PSUpsample PSFinish PSTemporal PSDisplayTemporal PSDisplayFinish PSTemporalScale");
            add("Scene","Standard",1,"PSAmbientOcclusion PSCloudLayer PSCloudSun");
            add("ClusterDepth","Standard",1,"CSDepthTiles CSDepthReduce");
            add("ClusterDepth","Standard",4,"CSDepthTiles");
            add("ClusterCull","Standard",1,"CSCompact");
            add("Smoke","Standard",1,"CSAdvect CSDivergence CSRelax CSProject");
            add("AirFlow","Standard",1,"CSAdvect CSCurl CSDivergence CSRelax CSProject");
            add("FluidField","Standard",1,"CSAdvect CSTracks CSDivergence CSRelax CSProject CSCoordinates CSRipple");
            add("FluidDisplay","Standard",1,"VSFluid PSFluid");
            add("ClearSea","Standard",1,"PSClearSea");
            add("SeaFocus","Standard",1,"VSFocus PSFocus");
            add("SmokeLighting","Standard",1,"CSFogLight");

            var keys = jobs.Keys.ToArray();
            var compiled = new byte[keys.Length][];
            int deferred = 0;
            compilerSlots = new Lazy<Mutex[]>(OpenCompilerSlots);
            try
            {
                var options = new ParallelOptions {MaxDegreeOfParallelism=Math.Min(6,slotCount)};
                // Do not tie up workers waiting for another build while local
                // work is available. Each job releases its gate before either
                // pass completes. Retry busy entries once, in original slots.
                Parallel.For(0,keys.Length,options,i=>compiled[i]=jobs[keys[i]](false));
                var pending = Enumerable.Range(0,keys.Length).Where(i=>compiled[i]==null).ToArray();
                deferred = pending.Length;
                if (deferred != 0)
                    Parallel.ForEach(pending,options,i=>compiled[i]=jobs[keys[i]](true));
            }
            catch (AggregateException ex)
            {
                foreach (var error in ex.Flatten().InnerExceptions) Log.LogError(error.Message);
                return false;
            }
            finally
            {
                if (compilerSlots.IsValueCreated && compilerSlots.Value!=null)
                    foreach (var slot in compilerSlots.Value) slot.Dispose();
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
            Log.LogMessage(MessageImportance.High,"Shader library: {0} reused, {1} compiled in {2:F2}s, {3} deferred, {4} shared slots",
                reused,keys.Length-reused,(DateTime.UtcNow-started).TotalSeconds,deferred,slotCount);
            return true;
        }
    }
#endif
}
