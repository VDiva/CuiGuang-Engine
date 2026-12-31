using System.Runtime.InteropServices;

namespace CuiGuang.Core;

/// <summary>One backend per process. CUIGUANG_MANAGED=1 selects the reference implementation.</summary>
public static class NativeEngine
{
    public const string Library = "cuiguang_native";
    public const uint ExpectedAbiVersion = 3;

    [DllImport(Library, EntryPoint = "cg_abi_version", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    private static extern uint AbiVersion();

    public static bool Enabled { get; } = Probe();
    public static string Backend => Enabled ? "Rust" : "C#";

    private static bool Probe()
    {
#if CUIGUANG_MANAGED_ONLY
        return false;
#else
        if (Environment.GetEnvironmentVariable("CUIGUANG_MANAGED") == "1") return false;
        try { return AbiVersion() == ExpectedAbiVersion; }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            return false;
        }
#endif
    }
}
