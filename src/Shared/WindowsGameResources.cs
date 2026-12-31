using System.IO;
using System.Reflection.PortableExecutable;
using CuiGuang.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.NET.HostModel.Win32Resources;

namespace CuiGuang.Editor;

internal static class WindowsGameResources
{
    public static void Apply(string game, ProjectSettings settings, string? root, string scene)
    {
        if (settings.DefaultIcon == "" && settings.ProductName == "" && settings.CompanyName == "" &&
            settings.Version == "1.0.0") return;
        using var file = File.Open(game, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var pe = new PEReader(file, PEStreamOptions.LeaveOpen);
        var resources = new ResourceData(pe);
        resources.CopyResourcesFrom(VersionInfo(settings,scene));
        if (settings.DefaultIcon != "")
        {
            int[] sizes = [16,24,32,48,64,128,256];
            using var group = new MemoryStream();
            using var writer = new BinaryWriter(group);
            writer.Write((ushort)0);
            writer.Write((ushort)1); // GRPICONDIR, image data stored as separate RT_ICON resources
            writer.Write((ushort)sizes.Length);
            ushort id = 0;
            foreach (int size in sizes)
            {
                byte[] png = ProjectIcon.Png(root,settings.DefaultIcon,size)!;
                resources.AddResource(++id,3,0,png);
                writer.Write((byte)(size % 256));
                writer.Write((byte)(size % 256));
                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write(png.Length);
                writer.Write(id);
            }
            resources.AddResource(32512,14,0,group.ToArray());
        }
        WriteSection(file,pe.PEHeaders,resources);
    }

    // Let Roslyn encode VS_VERSION_INFO, including localized strings and a numeric file version.
    static ResourceData VersionInfo(ProjectSettings settings,string scene)
    {
        string title = settings.ProductName == "" ? scene : settings.ProductName;
        static string Literal(string text) => SymbolDisplay.FormatLiteral(text,true);
        var parts = settings.Version.Split('-', '+')[0].Split('.').Take(4)
            .Select(n => ushort.TryParse(n,out var v) ? v : 0).ToArray();
        string numeric = string.Join('.',parts.Concat(Enumerable.Repeat(0,4-parts.Length)));
        var source = CSharpSyntaxTree.ParseText($$"""
            using System.Reflection;
            [assembly: AssemblyTitle({{Literal(title)}})]
            [assembly: AssemblyProduct({{Literal(title)}})]
            [assembly: AssemblyCompany({{Literal(settings.CompanyName)}})]
            [assembly: AssemblyFileVersion({{Literal(numeric)}})]
            [assembly: AssemblyInformationalVersion({{Literal(settings.Version)}})]
            static class Entry { static void Main() {} }
            """);
        var compilation = GameCompiler.Analyze([],GameCompiler.ScriptOptions.From(null))
            .WithAssemblyName("Game").WithOptions(new CSharpCompilationOptions(OutputKind.WindowsApplication))
            .AddSyntaxTrees(source);
        using var win32 = compilation.CreateDefaultWin32Resources(true,true,null,null);
        using var image = new MemoryStream();
        var result = compilation.Emit(image,win32Resources:win32);
        if (!result.Success) throw new InvalidDataException("无法生成游戏版本信息。" + result.Diagnostics.First(x=>x.Severity == DiagnosticSeverity.Error));
        image.Position = 0;
        using var reader = new PEReader(image);
        return new ResourceData(reader);
    }

    // A published .NET single-file player stores its payload at fixed file offsets after
    // the PE sections. Moving it with UpdateResource invalidates the bundle. Append one
    // read-only section and redirect the resource directory, preserving every existing offset.
    static void WriteSection(FileStream file, PEHeaders headers, ResourceData resources)
    {
        const int sectionBytes = 40;
        var pe = headers.PEHeader!;
        int optional = headers.PEHeaderStartOffset;
        int count = headers.CoffHeader.NumberOfSections;
        int section = optional + headers.CoffHeader.SizeOfOptionalHeader + count * sectionBytes;
        if (pe.Magic != PEMagic.PE32Plus || pe.CertificateTableDirectory.Size != 0 ||
            count >= 96 || section + sectionBytes > pe.SizeOfHeaders)
            throw new InvalidDataException("游戏模板需要使用未签名的 Windows x64 播放器。请在构建完成后签名。");
        static int Align(int n,int alignment) => checked(n + alignment - 1) & -alignment;
        int offset = Align(checked((int)file.Length),pe.FileAlignment);
        int address = pe.SizeOfImage;
        var data = new ObjectDataBuilder();
        resources.WriteResources(address,ref data);
        byte[] bytes = data.ToData();
        int padded = Align(bytes.Length,pe.FileAlignment);
        using var writer = new BinaryWriter(file,System.Text.Encoding.UTF8,leaveOpen:true);
        file.Position = offset;
        writer.Write(bytes);
        file.SetLength(checked(offset + padded));
        file.Position = section;
        writer.Write(".game\0\0\0"u8);
        writer.Write(bytes.Length);
        writer.Write(address);
        writer.Write(padded);
        writer.Write(offset);
        writer.Write(new byte[12]);
        writer.Write((int)(SectionCharacteristics.ContainsInitializedData | SectionCharacteristics.MemRead));
        file.Position = headers.CoffHeaderStartOffset + 2;
        writer.Write((ushort)(count + 1));
        file.Position = optional + 8;
        writer.Write(checked(pe.SizeOfInitializedData + padded));
        file.Position = optional + 56;
        writer.Write(Align(checked(address + bytes.Length),pe.SectionAlignment));
        file.Position = optional + 64;
        writer.Write(0); // checksum for an unsigned application
        file.Position = optional + 128; // PE32+ resource data directory
        writer.Write(address);
        writer.Write(bytes.Length);
    }
}
