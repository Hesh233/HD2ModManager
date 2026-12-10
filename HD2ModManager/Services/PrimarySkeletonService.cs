using System.IO;
using System.Text.Json;
using HD2ModCore.Infrastructure;

namespace HD2ModManager.Services;

/// <summary>
/// 主路线选择的客户端侧薄封装。official 只选中主路由 profile；动画 ID 始终使用
/// 独立命名空间。旧 v1 的官方 ID 全局覆盖只做无损迁移，动画字节负载不重烘、不改变。
/// </summary>
internal static class PrimarySkeletonService
{
    internal const string AnimationPatch = "18235e0c9ec0e636.patch_0";
    internal const string CompanionMetadata = "independent-animation.json";

    /// <param name="Mode">本次请求选择的模式。</param>
    /// <param name="CurrentMode">磁盘上当前真正生效的模式（无 marker 时按动画 ID 推断）。</param>
    internal sealed record PrimaryIdResult(string Mode, string CurrentMode, bool Changed, bool AlreadyApplied,
        string IdMode, bool MigrationApplied);

    internal static bool IsCompanion(string directory)
        => !string.IsNullOrWhiteSpace(directory)
           && File.Exists(Path.Combine(directory, CompanionMetadata))
           && File.Exists(Path.Combine(directory, AnimationPatch));

    internal static async Task<PrimaryIdResult> ProbeAsync(string animationDirectory, CancellationToken token)
    {
        var result = await RunJsonAsync([
            "primary-skeleton", "primary-id",
            "--animation-dir", animationDirectory,
            "--mode", "official"
        ], "探测主路线选择", token).ConfigureAwait(false);
        return Parse(result, "official");
    }

    internal static async Task<PrimaryIdResult> ApplyAsync(string animationDirectory, string mode, CancellationToken token)
    {
        if (mode is not ("official" or "independent")) throw new ArgumentException("mode 只能是 official 或 independent。", nameof(mode));
        var result = await RunJsonAsync([
            "primary-skeleton", "primary-id",
            "--animation-dir", animationDirectory,
            "--mode", mode,
            "--apply"
        ], "切换主路线选择", token).ConfigureAwait(false);
        return Parse(result, mode);
    }

    private static PrimaryIdResult Parse(string output, string fallbackMode)
    {
        using var json = JsonDocument.Parse(output);
        var root = json.RootElement;
        var requested = root.TryGetProperty("mode", out var mode) ? mode.GetString() ?? fallbackMode : fallbackMode;
        var current = root.TryGetProperty("currentMode", out var currentMode)
            ? currentMode.GetString() ?? requested
            : requested;
        return new PrimaryIdResult(
            requested,
            current,
            root.TryGetProperty("changed", out var changed) && changed.GetBoolean(),
            root.TryGetProperty("alreadyApplied", out var applied) && applied.GetBoolean(),
            root.TryGetProperty("idMode", out var idMode) ? idMode.GetString() ?? "independent" : "independent",
            root.TryGetProperty("migrationApplied", out var migration) && migration.GetBoolean());
    }

    private static async Task<string> RunJsonAsync(IReadOnlyList<string> arguments, string what, CancellationToken token)
    {
        var runner = Path.Combine(AppContext.BaseDirectory, "anim_batch_mod", "runtime", "python.exe");
        var script = Path.Combine(AppContext.BaseDirectory, "anim_batch_mod", "main.py");
        var result = await Hd2ModProcess.RunAsync(runner, ["-X", "utf8", script, .. arguments], token).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new InvalidDataException($"{what}失败：{(string.IsNullOrWhiteSpace(result.Error) ? result.Output : result.Error).Trim()}");
        if (string.IsNullOrWhiteSpace(result.Output)) throw new InvalidDataException($"{what}没有返回结果。");
        return result.Output;
    }
}
