using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace LiveSubtitle;

internal static class NativeBootstrap
{
    // LLamaSharp 0.30's netstandard build does not preload the split ggml DLLs.
    // net8 picks that build, so load them from the app folder before the first llama call.
    public static void Prepare()
    {
        var folder = PickFolder();
        if (folder == null)
        {
            Log.Write("native_missing");
            return;
        }
        foreach (var name in new[] { "ggml-base.dll", "ggml-cpu.dll", "ggml.dll", "llama.dll", "mtmd.dll" })
        {
            var path = Path.Combine(folder, name);
            if (!File.Exists(path)) continue;
            NativeLibrary.Load(path);
        }
        Log.Write("native_ready");
    }

    static string? PickFolder()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native");
        string? chosen = null;
        if (Avx512F.IsSupported) chosen = Existing(root, "avx512");
        if (chosen == null && Avx2.IsSupported) chosen = Existing(root, "avx2");
        if (chosen == null && Avx.IsSupported) chosen = Existing(root, "avx");
        return chosen ?? Existing(root, "noavx");
    }

    static string? Existing(string root, string name)
    {
        var dir = Path.Combine(root, name);
        return File.Exists(Path.Combine(dir, "llama.dll")) ? dir : null;
    }
}
