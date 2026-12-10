using System.IO;
using HD2ModCore.Infrastructure;

namespace HD2ModManager.Services;

/// <summary>骨架相关配置定位。原生骨架工程（双骨架）已弃用，只保留被单骨架/Patch/独立骨架共用的 <see cref="ResolveConfig"/>。</summary>
internal static class NativeSkeletonProjectService
{
    internal static string ResolveConfig(string modDirectory)
    {
        var paths = new[] { Path.Combine(modDirectory, "config.toml"),
            Path.Combine(ModNodePayloadLayout.TryGetExistingVpkPatchDirectory(modDirectory) ?? ModNodePayloadLayout.GetVpkPatchDirectory(modDirectory), "config.toml"),
            Path.Combine(AppContext.BaseDirectory, "config.toml"),
            Path.Combine(AppContext.BaseDirectory, "anim_batch_mod", "config.toml") };
        return paths.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("找不到 config.toml：放在 Mod 根目录或管理器程序旁边后重试。");
    }
}
