using System.IO;
using System.Text;
using System.Security.Cryptography;
using Vortice.D3DCompiler;

namespace CuiGuang.Rendering;

// Cache compiled DXBC per Windows account, never next to an imported project.
// The key covers the generated source, complete shared shader, stage and compiler options.
static class GraphBytecode
{
    internal static long Hits, Misses;
    static readonly string Folder = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData),"CuiGuang","Cache","D3D11-v2");
    const int Limit=16*1024*1024;
    internal static ReadOnlyMemory<byte> Compile(string source,string entry,string profile)
    {
        var digest=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("O1\n"+profile+"\n"+entry+"\n"+source)));
        string path=Path.Combine(Folder,digest+".dxbc");
        try
        {
            if(new FileInfo(path) is {Exists:true,Length: >36 and < Limit})
            {
                byte[] file=File.ReadAllBytes(path);
                var code=file.AsMemory(32);
                if(code.Span.StartsWith("DXBC"u8) && SHA256.HashData(code.Span).AsSpan().SequenceEqual(file.AsSpan(0,32)))
                {
                    Interlocked.Increment(ref Hits);
                    return code;
                }
            }
        }
        catch(Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Interlocked.Increment(ref Misses);
        var bytes=Compiler.Compile(source,entry,"MaterialGraph",profile,ShaderFlags.OptimizationLevel1);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            var directory=Directory.CreateDirectory(Folder);
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                file.Write(SHA256.HashData(bytes.Span));
                file.Write(bytes.Span);
            }
            File.Move(temp,path,true);
            long total=0;
            foreach(var item in directory.EnumerateFiles("*.dxbc").OrderByDescending(f=>f.LastWriteTimeUtc))
                if((total+=item.Length)>256*1024*1024) item.Delete();
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch(IOException) { } catch(UnauthorizedAccessException) { }
        }
        return bytes;
    }
}
