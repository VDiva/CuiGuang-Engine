using System.Security.Cryptography;
using CuiGuang.Core;
using CuiGuang.StudioBridge.Modeling;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    // Only immutable file descriptors go to a worker. The scene, project
    // database, import receipts and history are owned by the viewport.
    sealed record LinkInput(ProjectAsset Source, ModelImports.Settings Options, bool Cooked,
        bool NeedsMesh, byte[]? Previous);
    internal sealed record PreparedLink(ProjectAsset Source, ModelImports.Settings Options, bool Cooked,
        string[] Dependencies, byte[] Stamp, string RuntimePath, string[] CookedInputs,
        byte[] RuntimeStamp, GameObject? Item);

    internal sealed class PreparedLinks
    {
        public readonly Dictionary<string,PreparedLink> Models = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,(long Size,long Modified)> files = new(StringComparer.OrdinalIgnoreCase);
        static (long,long) Version(string file)
        {
            var info = new FileInfo(file);
            return (info.Length,info.LastWriteTimeUtc.Ticks);
        }
        public void Track(string path) => files.TryAdd(path,Version(path));
        public bool Current(ProjectDatabase db)
        {
            foreach (var model in Models.Values)
            {
                var source = model.Source;
                VerifyLinked(db,source);
                if (db.At(source.Path)?.Id != source.Id || ModelImports.Read(db.Root, source.Path) != model.Options)
                    return false;
            }
            return files.All(pair => Version(pair.Key) == pair.Value);
        }
    }

    static string[] LinkedInputs(string assetRoot, ProjectAsset asset) => asset.Extension != ".gltf" ? [] :
        Runtime.RuntimeAssets.GltfReferences(asset.Path).Select(p => ProjectDatabase.Inside(assetRoot,p))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    static byte[] FileDigest(string path)
    {
        using var stream = File.OpenRead(path);
        return SHA256.HashData(stream);
    }

    static byte[] LinkedStamp(ProjectAsset file, string[] inputs)
    {
        var digest = FileDigest(file.Path);
        if (file.Extension != ".gltf") return digest;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(digest);
        foreach (var input in inputs) hash.AppendData(FileDigest(input));
        return hash.GetHashAndReset();
    }

    internal Task<PreparedLinks>? PrepareLinkedAssets(string[] paths, bool force, CancellationToken token,
        out HashSet<string> incoming)
    {
        incoming = LinkedPaths(paths);
        if (incoming.Count == 0) return null;
        var db = ResourceDatabase();
        var jobs = new List<LinkInput>();
        foreach (var asset in incoming.Select(db.At).OfType<ProjectAsset>())
        {
            if (!asset.IsModel && asset.Extension is not (".fbx" or ".cgmodel")) continue;
            var published = asset.Extension == ".obj" ? null : ModelImports.Published(db, asset);
            bool convert = published != null && linkedOwners.ContainsKey(published.Id);
            if (!convert && !linkedOwners.ContainsKey(asset.Id)) continue;
            VerifyLinked(db,asset);
            var options = ModelImports.Read(db.Root,asset.Path);
            bool direct = linkedOwners.TryGetValue(asset.Id,out var owners) &&
                owners.Any(i => Scene.Objects[i].AssetId == asset.Id);
            bool cooked = convert || direct && options.Geometry;
            jobs.Add(new(asset,options,cooked,direct || convert,force ? null : syncedFiles.GetValueOrDefault(asset.Id)));
        }
        return jobs.Count == 0 ? null : ReadLinkedModels(db.Root,db.AssetRoot,jobs,token);
    }

    static async Task<PreparedLinks> ReadLinkedModels(string root,string assetRoot,List<LinkInput> jobs,CancellationToken token)
    {
        await PreparedModel.Decoders.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                var result = new PreparedLinks();
                foreach (var job in jobs)
                {
                    token.ThrowIfCancellationRequested();
                    var source = job.Source;
                    result.Track(source.Path);
                    var inputs = LinkedInputs(assetRoot,source);
                    foreach (var input in inputs) result.Track(input);
                    var stamp = LinkedStamp(source,inputs);
                    token.ThrowIfCancellationRequested();
                    var extra = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var runtime = job.Cooked
                        ? ModelImports.Runtime(root,source.Path,job.Options,extra,standalone:true) : source.Path;
                    foreach (var input in extra) result.Track(input);
                    if (job.Cooked) result.Track(runtime);
                    var runtimeStamp = job.Cooked ? FileDigest(runtime) : stamp;
                    bool decode = job.NeedsMesh && (job.Cooked || !stamp.AsSpan().SequenceEqual(job.Previous));
                    var item = decode ? ModelLoader.Load(runtime) : null;
                    token.ThrowIfCancellationRequested();
                    result.Models[source.Id] = new(source,job.Options,job.Cooked,inputs,stamp,
                        runtime,extra.ToArray(),runtimeStamp,item);
                }
                return result;
            },token).ConfigureAwait(false);
        }
        finally { PreparedModel.Decoders.Release(); }
    }
}

static partial class Program
{
    sealed partial class Viewport
    {
        sealed record LinkedRead(Scene Scene, long Revision, string[] Paths, bool Manual,
            HashSet<string> Incoming, CancellationTokenSource Cancel, Task<StudioDocument.PreparedLinks> Work);
        LinkedRead? linkedRead;
        bool CanCommitLinked => session == null && transforming == null && tileStart == null &&
            placement == null && placementPointer == null && modelRequest == null &&
            colorPreview == null && marquee == null && brush is not ({ Pressed:true } or { Points.Count: > 0 });

        void CancelLinkedRead()
        {
            if (linkedRead == null) return;
            linkedRead.Cancel.Cancel();
            linkedRead.Cancel.Dispose();
            linkedRead = null;
        }

        void QueueLinkedRead(string[] paths, bool manual)
        {
            if (linkedRead is { } previous)
            {
                paths = previous.Paths.Union(paths,StringComparer.OrdinalIgnoreCase).ToArray();
                manual |= previous.Manual;
                CancelLinkedRead();
            }
            var cancel = new CancellationTokenSource();
            try
            {
                var task = doc.PrepareLinkedAssets(paths,manual,cancel.Token,out var incoming);
                if (task == null)
                {
                    CommitLinkedAssets(incoming,manual,null);
                    return;
                }
                _ = task.ContinueWith(t => { _ = t.Exception; },TaskContinuationOptions.OnlyOnFaulted);
                linkedRead = new(doc.Scene,doc.EditRevision,paths,manual,incoming,cancel,task);
                if (manual) Reply(new { kind = "log", message = "正在后台读取关联模型…" });
            }
            finally { if (linkedRead == null) cancel.Dispose(); }
        }

        void CompleteLinkedRead()
        {
            if (linkedRead is not { Work.IsCompleted:true } read || !CanCommitLinked) return;
            linkedRead = null;
            read.Cancel.Dispose();
            double start = profiling ? Clock : -1;
            try
            {
                if (doc.Scene != read.Scene || doc.EditRevision != read.Revision)
                {
                    // An intervening edit may have changed the owners. Resolve
                    // against the new revision before doing any publication.
                    QueueLinkedRead(read.Paths,read.Manual);
                    return;
                }
                CommitLinkedAssets(read.Incoming,read.Manual,read.Work.GetAwaiter().GetResult());
            }
            catch (Exception ex)
            {
                Reply(new {kind="syncWarning", message="资源同步失败，保留当前场景 · " + ex.GetBaseException().Message});
            }
            finally { if (start >= 0) ProfileCommand("refreshLinks",start); }
        }
    }
}
