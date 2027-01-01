using SharpGLTF.Schema2;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelImports
{
    internal static void CopySettings(ProjectDatabase db, string source, string copy)
    {
        var original = Key(db.Root,source,".json");
        if (!File.Exists(original)) return;
        var configuration = Key(db.Root,copy,".json");
        if (Path.Exists(configuration)) throw new IOException("目标已有独立的模型导入设置。");
        ProjectDatabase.Write(configuration, Read(db.Root,source));
    }

    internal static ProjectAsset Variant(ProjectDatabase db, string path, string? boundRuntime)
    {
        path = ProjectDatabase.Inside(db.AssetRoot, path);
        if (db.RefreshFile(path) is not { Extension: ".cgmodel" } asset)
            throw new InvalidDataException("只能从项目中的 .cgmodel 创建独立变体。");
        var settings = Read(db.Root,path);
        string digest = ProjectFbx.Digest(path);
        var cooked = Runtime(db.Root,path,settings);
        if (boundRuntime != null)
        {
            var previous = db.Find(boundRuntime);
            var receipt = Key(db.Root,path,".runtime.json");
            if (!File.Exists(receipt) || ProjectDatabase.Read<Receipt>(receipt) is not {} record ||
                record.Id != boundRuntime || !Unmodified(db,asset,previous,record) ||
                ProjectFbx.Digest(cooked) != record.Digest)
                throw new IOException("实例对应的模型已变化。请先重导并确认模型，再建立变体。");
        }

        var folder = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var stem = name[..Math.Min(130, name.Length)] + " 变体";
        string file;
        int n = 1;
        do
        {
            if (n > 9999) throw new IOException("目标目录中同名变体过多。");
            string label = n == 1 ? stem : $"{stem} {n}";
            file = ProjectDatabase.Inside(db.AssetRoot, Path.Combine(folder, label + ".cgmodel"));
            n++;
        } while (Path.Exists(file) || Path.Exists(file + ".meta"));
        var bytes = File.ReadAllBytes(path);
        if (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) != digest ||
            settings != Read(db.Root,path))
            throw new IOException("创建变体期间工程或设置已变化，请重试。");
        Write(file, bytes, false);
        var variant = db.RefreshFile(file) ?? throw new IOException("无法索引新建的模型变体。");
        var configuration = Key(db.Root,file,".json");
        Directory.CreateDirectory(Path.GetDirectoryName(configuration)!);
        ProjectDatabase.Write(configuration,settings);
        return variant;
    }

    // Never publish a document or an editor history file to a scene. The same
    // self-contained GLB is used for inspection, clips, thumbnails and placement.
    internal static string Native(string? root, string source)
    {
        source = ModelInspection.SourcePath(root, source);
        string digest = ProjectFbx.Digest(source);
        return Cache(root, source, "cgmodel-v1|" + digest, _ =>
        {
            var project = ModelProject.Read(source);
            var bytes = NativeBytes(project);
            if (ProjectFbx.Digest(source) != digest)
                throw new IOException("转换期间工程已保存，请重新选择模型。");
            return bytes;
        });
    }

    internal static byte[] NativeBytes(ModelProject project)
    {
        ModelDocument Evaluate(ModelDocument mesh)
        {
            var dressed = mesh.ComposeWardrobe(export: true);
            return project.Modifiers.Length == 0 ? dressed : ModelMeshExchange.Run(dressed, project.Modifiers);
        }

        if (project.Shapes is not { Shapes.Length: > 0 } draft)
            return ModelFiles.BuildGlb(Evaluate(project.Mesh)).WriteGLB().ToArray();

        // Evaluate the same stack on each key, with neutral geometry as the
        // reference. A topology-sensitive operation must keep vertex ordering.
        var expressions = ModelExpressions.From(draft);
        var source = project.Mesh.Clone();
        expressions.Show(source, -1);
        var neutral = Evaluate(source);
        if (ReferenceEquals(neutral, source) && project.Modifiers.Length == 0)
            return expressions.Export(neutral);
        if ((long)neutral.Vertices.Count * draft.Shapes.Length > 6_000_000)
            throw new InvalidDataException("应用修改器后表情数据过大。请减少细分层级或形态键。");
        var evaluated = new ModelExpressions(neutral);
        for (int k = 0; k < draft.Shapes.Length; ++k)
        {
            expressions.Show(source, k);
            var result = Evaluate(source);
            evaluated.Verify(result);
            var shape = draft.Shapes[k];
            evaluated.Store(result, shape.Name, shape.Duration);
        }
        return evaluated.Export(neutral);
    }
}
