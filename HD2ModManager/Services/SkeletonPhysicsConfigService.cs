using System.IO;
using System.Text.Json;
using HD2ModCore.Infrastructure;

namespace HD2ModManager.Services;

/// <summary>
/// 把单骨架动画配套的物理 layout 幂等追加到随包携带的 R17/R15 骨架 Lua 副本。
/// 只改管理器随包模板，不写游戏 data 目录，也不在这里执行部署。
/// </summary>
internal static class SkeletonPhysicsConfigService
{
    private const string R17Lua = "r17-physical.lua";
    private const string R15Lua = "r15-physical.lua";
    private static readonly SemaphoreSlim PhysicsGate = new(1, 1);

    internal sealed record PhysicsResult(int Files, int Added, int Unchanged);

    internal static async Task<PhysicsResult> AppendPhysicsAsync(string animationDirectory, CancellationToken token, bool replaceLayouts = false)
    {
        if (!PrimarySkeletonService.IsCompanion(animationDirectory)) return new PhysicsResult(0, 0, 0);
        var profile = ReadProfile(animationDirectory);
        var luaRoot = Path.Combine(AppContext.BaseDirectory, "anim_batch_mod", "skeleton-lua");
        var luaFiles = new[] { Path.Combine(luaRoot, R17Lua), Path.Combine(luaRoot, R15Lua) }
            .Where(File.Exists).ToArray();
        if (luaFiles.Length == 0) return new PhysicsResult(0, 0, 0);

        await PhysicsGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var added = 0;
            var unchanged = 0;
            foreach (var lua in luaFiles)
            {
                var args = new List<string>
                {
                    "primary-skeleton", "physics-append",
                    "--lua", lua,
                    "--animation-dir", animationDirectory
                };
                if (replaceLayouts) args.Add("--replace-layouts");
                if (!string.IsNullOrWhiteSpace(profile))
                {
                    args.Add("--profile");
                    args.Add(profile!);
                }
                var result = await RunJsonAsync(args, "同步骨架物理配置", token).ConfigureAwait(false);
                using var json = JsonDocument.Parse(result);
                var root = json.RootElement;
                if (root.TryGetProperty("changed", out var changed) && changed.GetBoolean())
                    added += root.TryGetProperty("appendCount", out var count) ? count.GetInt32() : 0;
                else
                    unchanged++;
            }
            return new PhysicsResult(luaFiles.Length, added, unchanged);
        }
        finally
        {
            PhysicsGate.Release();
        }
    }

    internal static string? ReadProfile(string animationDirectory)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(animationDirectory, PrimarySkeletonService.CompanionMetadata)));
            var root = doc.RootElement;
            if (root.TryGetProperty("registeredProfileId", out var id) && id.ValueKind == JsonValueKind.String)
                return id.GetString();
            if (root.TryGetProperty("namespace", out var ns) && ns.ValueKind == JsonValueKind.String)
            {
                var value = ns.GetString();
                if (!string.IsNullOrWhiteSpace(value)) return value!.Split('/').Last();
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { }
        return null;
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
