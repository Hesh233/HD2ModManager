using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using HD2ModCore.Infrastructure;
using HD2ModManager.ViewModels;

namespace HD2ModManager.Services;

internal static class VpkOfflineBlinkBuildService
{
    internal const string GroupDirectory = "offline-blink";
    internal const string TokenFile = "offline-blink-token.txt";
    private static string Runner => Path.Combine(RuntimeRoot, "runtime", "python.exe");
    private static string Script => Path.Combine(RuntimeRoot, "main.py");
    private static string RuntimeRoot => Path.Combine(AppContext.BaseDirectory, "anim_batch_mod");

    internal static Task<Hd2ModProcess.Result> ProbeStudioAsync(string sidecar, string? sourceVpk, CancellationToken token)
    {
        var arguments = new List<string> { "-B", "-X", "utf8", Script, "offline-blink", "--probe-studio", sidecar };
        if (sourceVpk is not null) arguments.AddRange(["--studio-source-vpk", sourceVpk]);
        return Hd2ModProcess.RunAsync(Runner, arguments, token);
    }

    internal static async Task<string?> ProbeSourceAsync(string? source, CancellationToken token)
    {
        if (source is null) return null;
        var result = await Hd2ModProcess.RunAsync(Runner,
            ["-B", "-X", "utf8", Script, "offline-blink", "--probe-vpk", source], token).ConfigureAwait(false);
        if (result.ExitCode != 0) throw new InvalidDataException(Hd2ModProcess.Explain(result, "读取源 MDL 眨眼"));
        using var document = JsonDocument.Parse(result.Output);
        var report = document.RootElement;
        switch (report.GetProperty("status").GetString())
        {
            case "no-blink": return null;
            case "unreadable":
                LogService.Info($"源 MDL 未启用离线眨眼：{report.GetProperty("reason").GetString()}");
                return null;
            case "ready":
                var sha = report.GetProperty("sourceVpkSha256").GetString();
                if (sha is not { Length: 64 } || !sha.All(Uri.IsHexDigit))
                    throw new InvalidDataException("源 MDL 眨眼预检缺少文件身份。");
                return sha;
            default: throw new InvalidDataException("无法识别源 MDL 眨眼预检结果，请更新完整管理器。");
        }
    }

    internal static async Task<string> FreezeSourceAsync(string source, string directory, string expectedSha, CancellationToken token)
    {
        Directory.CreateDirectory(directory);
        var frozen = Path.Combine(directory, Path.GetFileName(source));
        await using (var input = File.OpenRead(source))
        await using (var output = new FileStream(frozen, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            await input.CopyToAsync(output, token).ConfigureAwait(false);
        await using var stream = File.OpenRead(frozen);
        var sha = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
        if (!string.Equals(sha, expectedSha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("源 VPK 在选择眨眼后发生变化；请重新导入。");
        return frozen;
    }

    internal static bool HasBinding(string model) => File.Exists(Path.Combine(model, TokenFile));
    internal static bool Invalidate(string model)
    {
        var marker = Path.Combine(model, TokenFile);
        if (!File.Exists(marker)) return false;
        VpkPayloadSwap.ClearReadOnlyForWrite(marker);
        File.Delete(marker);
        return true;
    }

    internal static async Task CompileModelAsync(string modelId, string model, VpkTargetArmorOption? target,
        VpkOfflineBlinkOptions options, VpkHostContext host, Action<string>? stage, CancellationToken token)
    {
        var wardrobe = await VpkModWardrobeService.ReadAsync(model, token).ConfigureAwait(false);
        var outcome = await ModCompileService.CompileAsync(modelId, model, host,
            target is null ? null : [target.ArchiveId], wardrobe.State.Disabled, stage, token,
            headMergeIntoBody: options.HeadMergeIntoBody).ConfigureAwait(false);
        if (!outcome.Ok || (options.HeadMergeIntoBody && outcome.Rekey?.HeadMerge != "applied"))
            throw new InvalidDataException(outcome.Error ?? "目标没有可用的头身合并槽位，未制作眨眼；请选择独立头盔或其它目标。");
        await VpkModWardrobeService.WriteAsync(model, wardrobe with
        {
            HeadMergeIntoBody = options.HeadMergeIntoBody,
            TargetArmorArchiveId = target?.ArchiveId ?? wardrobe.TargetArmorArchiveId,
            TargetArmorName = target?.DisplayName ?? wardrobe.TargetArmorName,
        }, token).ConfigureAwait(false);
    }

    internal static async Task BakeAsync(string modelId, string model, VpkOfflineBlinkOptions options,
        string output, string routeToken, string gameData, CancellationToken token)
    {
        var payload = IndependentSkeletonWorkflowService.ModelPayload(model)
            ?? throw new InvalidDataException("离线眨眼需要当前单骨架模型的权威载荷。");
        var interval = VpkOfflineBlinkOptions.ParseInterval(options.Interval);
        var arguments = new List<string> { "-B", "-X", "utf8", Script, "offline-blink",
            "--model-payload", payload, "--model-root", model, "--output", output,
            "--source-sha", options.SourceSha256, "--head-merge", options.HeadMergeIntoBody ? "merged" : "helmet",
            "--interval", interval, "--game-data", gameData, "--model-id", modelId, "--route-token", routeToken };
        if (options.StudioInput is { } studio)
        {
            arguments.AddRange(["--studio-sidecar", studio.SidecarPath, "--sidecar-sha", studio.SidecarSha256,
                "--studio-unit", studio.HeadUnit, "--studio-scale", studio.RelativeScale.ToString("R", CultureInfo.InvariantCulture)]);
            if (studio.SourceVpkPath is { } sourceVpk && studio.SourceVpkSha256 is { } sourceVpkSha)
                arguments.AddRange(["--studio-source-vpk", sourceVpk, "--studio-vpk-sha", sourceVpkSha]);
        }
        else
        {
            // The package root contains the one frozen VPK passed to the converter. Never probe
            // a material VPK recursively or return to the user's mutable original file.
            var sources = Directory.EnumerateFiles(model, "*.vpk", SearchOption.TopDirectoryOnly).Take(2).ToArray();
            if (sources.Length != 1) throw new InvalidDataException("离线眨眼需要该模型保留的唯一源 VPK。");
            arguments.AddRange(["--source-vpk", sources[0]]);
        }
        var result = await Hd2ModProcess.RunAsync(Runner, arguments, token).ConfigureAwait(false);
        if (result.ExitCode != 0) throw new InvalidDataException(Hd2ModProcess.Explain(result, "离线眨眼烘焙"));
        if (!File.Exists(Path.Combine(output, "blink.json"))) throw new InvalidDataException("离线眨眼烘焙没有返回完整补丁组。");
    }

    internal static void Commit(string model, string companion, string staged, string routeToken)
    {
        var pending = Path.Combine(companion, ".blink-stage-" + routeToken);
        var current = Path.Combine(companion, GroupDirectory);
        var backup = Path.Combine(companion, ".blink-backup-" + Guid.NewGuid().ToString("N"));
        var marker = Path.Combine(model, TokenFile);
        var markerStage = marker + "." + routeToken;
        var names = new[] { "blink.json", "9ba626afa44a3aa3.patch_0", "9ba626afa44a3aa3.patch_0.gpu_resources", "9ba626afa44a3aa3.patch_0.stream" };
        Directory.CreateDirectory(pending);
        foreach (var name in names) File.Copy(Path.Combine(staged, name), Path.Combine(pending, name));
        File.WriteAllText(markerStage, routeToken);
        var hadCurrent = Directory.Exists(current);
        if (hadCurrent) Directory.Move(current, backup);
        var moved = false;
        try
        {
            Directory.Move(pending, current);
            moved = true;
            // activate only after all of the data has been copied and the group is complete
            File.Move(markerStage, marker, overwrite: true);
        }
        catch
        {
            if (moved) Directory.Move(current, pending);
            if (hadCurrent) Directory.Move(backup, current);
            throw;
        }
    }
}
