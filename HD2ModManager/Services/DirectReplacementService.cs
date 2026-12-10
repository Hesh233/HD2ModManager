using System.IO;
using System.Text.Json;
using HD2ModCore.Infrastructure;

namespace HD2ModManager.Services;

/// <summary>
/// 方案 A 的落地：把单骨架模型做成「和转换2一样」的**直接替换**，而不是原生优先的运行时接管。
///
/// <para>
/// <b>为什么打包之后必须做这一步。</b>方案 A 的动画包是 Unit/Bones/StateMachine 同 id 覆盖，
/// 它不再是原生优先模式要的那份「绑定的独立动画包」（没有 spawn 路由、没有 profile）。
/// 模型如果还挂着 <c>single-hd2-bind.json</c>，部署时会走原生优先换甲并因为「找不到配套」
/// 被整份跳过——现象就是"模型根本没替换"，而动画包已经把 avatar 状态机顶掉了。
/// </para>
///
/// <para>
/// <b>为什么直接调 CLI、不走 <see cref="VpkRekeyService"/>。</b>后者对原生优先模型有保护性短路
/// （只登记目标、不覆盖护甲），正是"导入了却没换"的直接原因。方案 A 下这条路要的就是静态覆盖，
/// 所以这里显式调 <c>hd2mod vpk rekey</c>；换完再把原生优先标记撤走，模型从此就是普通
/// 直接替换 Mod（部署只看 Overwrite 的托管换甲层）。
/// </para>
///
/// <para>
/// <b>幂等。</b>已经有托管换甲层、目标护甲也没变时不重复跑：重复换甲会把用户手工关掉的
/// section 状态覆盖回去，而且几十秒起步。
/// </para>
/// </summary>
internal static class DirectReplacementService
{
    /// <summary>原生优先的绑定标记。撤走它 = 这个模型不再参与运行时换甲。</summary>
    private const string BindFileName = "single-hd2-bind.json";

    /// <summary>撤回的标记放这里，保留可追溯性又不让任何判定再看到它。</summary>
    private const string RetiredDirectoryName = ".manager-retired";

    internal sealed record Outcome(bool Ok, string? Error, int ReplacedUnits, int HiddenMeshes, string? TargetName)
    {
        internal static Outcome Failed(string error) => new(false, error, 0, 0, null);
    }

    internal static async Task<Outcome> EnsureAsync(string modelNodeId, string modDirectory,
        Action<string>? onStage, CancellationToken token)
    {
        if (!Guid.TryParse(modelNodeId, out var nodeId) || nodeId == Guid.Empty)
            return Outcome.Failed("模型节点 ID 无效。");

        var payload = ModNodePayloadLayout.EnumeratePayloadDirectories(modDirectory).Reverse()
            .FirstOrDefault(directory => File.Exists(Path.Combine(directory, "single-skeleton.json")))
            ?? modDirectory;
        var wardrobe = await VpkModWardrobeService.ReadAsync(modDirectory, token).ConfigureAwait(false);
        var target = wardrobe.TargetArmorArchiveId;
        if (string.IsNullOrWhiteSpace(target))
            return Outcome.Failed("模型没有登记目标护甲（wardrobe.json），无法做直接替换；请先在详情页选择目标护甲。");

        var overwrite = ModNodePayloadLayout.GetOverwriteDirectory(modDirectory);
        if (File.Exists(Path.Combine(payload, BindFileName)) is false
            && ManagedOverwriteDirectory.IsManaged(overwrite))
        {
            // 已经撤过标记、也已经是托管换甲层：这一步的目标状态已达成。
            return new Outcome(true, null, 0, 0, wardrobe.TargetArmorName);
        }

        var executable = Hd2ModCliLocator.TryResolve();
        if (executable is null)
            return Outcome.Failed("找不到 hd2mod.exe：直接替换依赖它（发布包自带）。");

        var libraryRoot = FindLibraryRoot(modDirectory);
        if (libraryRoot is null)
            return Outcome.Failed("定位不到 Mod 库根目录（找不到 library.json）。");
        var gameData = SettingsService.GetGameDataFolder();
        if (string.IsNullOrWhiteSpace(gameData) || !Directory.Exists(gameData))
            return Outcome.Failed("没有配置游戏 data 目录：直接替换要读目标护甲的 Unit。");

        onStage?.Invoke($"正在把模型换到「{wardrobe.TargetArmorName ?? target}」上（直接替换）");
        var arguments = new List<string>
        {
            "vpk", "rekey", nodeId.ToString("N"),
            "--manager-root", AppContext.BaseDirectory,
            "--library", libraryRoot,
            "--game-data", gameData,
            "--archive-id", target,
            "--head-merge", "off",
            "--json",
        };
        var result = await Hd2ModProcess.RunAsync(executable, arguments, token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(result.Output))
            return Outcome.Failed($"换甲没有输出（hd2mod 退出码 {result.ExitCode}）：{result.Error.Trim()}");

        Outcome outcome;
        try
        {
            using var document = JsonDocument.Parse(result.Output);
            var root = document.RootElement;
            if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                var message = error.TryGetProperty("message", out var text) ? text.GetString() : null;
                return Outcome.Failed(message ?? "换甲失败。");
            }
            outcome = new Outcome(
                root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True,
                null,
                root.TryGetProperty("replacedUnits", out var replaced) && replaced.TryGetInt32(out var units) ? units : 0,
                root.TryGetProperty("hiddenMeshes", out var hidden) && hidden.TryGetInt32(out var meshes) ? meshes : 0,
                root.TryGetProperty("targetNames", out var names) && names.ValueKind == JsonValueKind.Array
                    ? names.EnumerateArray().Select(item => item.GetString()).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text))
                    : null);
        }
        catch (JsonException exception)
        {
            return Outcome.Failed($"换甲输出无法解析：{exception.Message}");
        }
        if (!outcome.Ok)
            return Outcome.Failed(outcome.Error ?? "换甲失败。");

        RetireBindMarker(modDirectory, payload);
        LogService.Info($"方案 A：已把「{Path.GetFileName(modDirectory)}」直接替换到 "
            + $"「{outcome.TargetName ?? target}」（替换 {outcome.ReplacedUnits} 个 Unit、隐藏 {outcome.HiddenMeshes} 个网格）；"
            + "原生优先标记已撤走，部署只走静态覆盖层。");
        return outcome;
    }

    /// <summary>
    /// 撤走原生优先标记：改名为 <c>.manager-retired/single-hd2-bind.json</c>。
    /// <para>
    /// 不能删：用户可能还想回到原生优先模式（重新导入即可，但留档更省事），而且这个文件里
    /// 存着 bindSha256，出问题时是唯一能对上"这份模型当初绑的是哪套骨架"的凭据。
    /// </para>
    /// <para>
    /// 也不能留在原位：<see cref="NativeFirstArmorMode.AppliesTo"/> 只认这个文件名，
    /// 留在原地就会继续把部署挡回运行时换甲——那正是"模型没替换"的根因。
    /// </para>
    /// </summary>
    internal static void RetireBindMarker(string modDirectory, string payload)
    {
        var source = Path.Combine(payload, BindFileName);
        if (!File.Exists(source))
            return;
        var target = Path.Combine(modDirectory, RetiredDirectoryName);
        Directory.CreateDirectory(target);
        var destination = Path.Combine(target, BindFileName);
        if (File.Exists(destination))
            File.Delete(destination);
        File.Move(source, destination);
    }

    private static string? FindLibraryRoot(string modDirectory)
    {
        for (var directory = new DirectoryInfo(Path.GetFullPath(modDirectory)); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "library.json")))
                return directory.FullName;
        }
        return null;
    }
}
