using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using HD2ModCore.Infrastructure;

namespace HD2ModManager.Services;

/// <summary>
/// 单骨架模型的动画链路：配置校准 → 全量动画构建 → 独立骨架配套校验。
/// <para>
/// 读模型里的 <c>single-skeleton.json</c>，调随包 Python 运行时跑
/// <c>anim_batch_mod/main.py single-hd2-project</c>，产出 <c>runtime/</c> 目录。
/// 配置缺失、运行时缺失或报告不完整都直接抛错——动画半套上线等于进游戏动作错乱。
/// </para>
/// <para>
/// 原「原生骨架 / 双骨架」路线（<c>source-skeleton.json</c> + 挂点修正 Lua）已于
/// 2026-11-24 弃用并删除，见 <c>docs/dual-skeleton-deprecation-removal-plan-20261124.md</c>。
/// </para>
/// </summary>
internal static class VpkAnimationBuildService
{
    /// <summary>随包 Python 运行时与脚本是否齐全——缺了就不该问"是否生成动画"。</summary>
    internal static bool IsRuntimeAvailable()
        => File.Exists(Path.Combine(AppContext.BaseDirectory, "anim_batch_mod", "runtime", "python.exe"))
        && File.Exists(Path.Combine(AppContext.BaseDirectory, "anim_batch_mod", "main.py"));

    internal static async Task PrepareSingleModelAsync(string modDirectory, CancellationToken cancellationToken)
    {
        var runner = Path.Combine(AppContext.BaseDirectory, "anim_batch_mod", "runtime", "python.exe");
        var script = Path.Combine(AppContext.BaseDirectory, "anim_batch_mod", "main.py");
        var result = await Hd2ModProcess.RunAsync(runner,
            ["-X", "utf8", script, "single-hd2-project", "prepare-model", "--model-directory", modDirectory,
             "--game-data", SettingsService.GetGameDataFolder(), "--config", NativeSkeletonProjectService.ResolveConfig(modDirectory)], cancellationToken);
        if (result.ExitCode != 0)
        {
            LogService.Error("单 HD2 骨架配置生成失败：\n" + result.Error + "\n" + result.Output);
            throw new InvalidDataException(Hd2ModProcess.Explain(result, "单 HD2 骨架配置生成"));
        }
    }

    internal static async Task<string> BuildSingleAsync(string modDirectory, string outputRoot,
        Action<string, int, int, string>? onProgress, CancellationToken cancellationToken, int? sampleCount = null, int threads = AnimationThreadCount.Default, string? sourceModelNodeId = null)
    {
        AnimationThreadCount.Validate(threads);
        var payload = ModNodePayloadLayout.EnumeratePayloadDirectories(modDirectory).Reverse()
            .FirstOrDefault(directory => File.Exists(Path.Combine(directory, "single-skeleton.json"))) ?? modDirectory;
        if (!File.Exists(Path.Combine(payload, "single-skeleton.json")))
            throw new InvalidDataException("单骨架模型缺少生成配置，请重新导入 VPK；不能混用双骨架模型。");
        var runner = Path.Combine(AppContext.BaseDirectory, "anim_batch_mod", "runtime", "python.exe");
        var script = Path.Combine(AppContext.BaseDirectory, "anim_batch_mod", "main.py");
        var arguments = new List<string> { "-X", "utf8", script, "single-hd2-project", "build",
            "--model-directory", payload, "--game-data", SettingsService.GetGameDataFolder(), "--output", outputRoot,
            "--config", NativeSkeletonProjectService.ResolveConfig(modDirectory),
            "--threads", threads.ToString(CultureInfo.InvariantCulture) };
        if (sampleCount is not null) arguments.AddRange(["--sample-count", sampleCount.Value.ToString(CultureInfo.InvariantCulture)]);
        else arguments.AddRange(["--independent-resources", "--route-model-directory", modDirectory]);
        var result = await Hd2ModProcess.RunAsync(runner, arguments, cancellationToken, onProgress);
        if (result.ExitCode != 0)
        {
            // 弹窗按对话框高度裁内容，最关键的异常行（XxxError: ...）正好落在被裁掉的部分。
            // 完整 stderr/stdout + build-report.json 必须落到日志目录，用户只需发那一份。
            PersistFailedBuild(outputRoot, result, "generation");
            throw new InvalidDataException(Hd2ModProcess.Explain(result, "单 HD2 骨架动画生成"));
        }
        try
        {
            if (sampleCount is null) ValidateIndependentCompanion(outputRoot);
            else SingleSkeletonAnimationReport.Validate(File.ReadAllText(Path.Combine(outputRoot, "build-report.json"), Encoding.UTF8), allowSample: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            // Python can exit successfully while a manager-side contract rejects its output.
            // Record the actual rejection before the import pipeline rolls back the staging files.
            PersistFailedBuild(outputRoot, result, "validation", exception);
            throw;
        }
        var runtime = Path.Combine(outputRoot, "runtime");
        var name = Path.GetFileName(modDirectory);
        if (name.StartsWith(VpkImportService.SingleModelPrefix, StringComparison.Ordinal)) name = name[VpkImportService.SingleModelPrefix.Length..];
        name = VpkImportService.SingleAnimationPrefix + "(" + name + ")";
        File.WriteAllText(Path.Combine(runtime, "manifest.json"), JsonSerializer.Serialize(new { Version = 1,
            Guid = new Guid(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes("single-animation:" + name))),
            Name = name, Description = sampleCount is null ? "[全量独立ID动作＋额外骨架FSM patch＋自动Lua；原生资源零覆盖]" : "[抽样动作文件：不可用于全量部署]" }), new UTF8Encoding(false));
        File.Copy(Path.Combine(outputRoot, "build-report.json"), Path.Combine(runtime, "build-report.json"));
        if (sampleCount is null && sourceModelNodeId is not null) BindIndependentCompanionToModel(runtime, modDirectory, sourceModelNodeId);
        return runtime;
    }

    internal static void BindIndependentCompanionToModel(string runtime, string modelDirectory, string nodeId)
    {
        if (!Guid.TryParse(nodeId, out var id)) throw new InvalidDataException("独立骨架来源节点 ID 无效。");
        var metadataPath = Path.Combine(runtime, "independent-animation.json");
        var metadata = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(metadataPath))!.AsObject();
        metadata["sourceModelNodeId"] = id.ToString("N");
        metadata["routeModelDirectory"] = Path.GetFullPath(modelDirectory);
        var sourcePayload = IndependentSkeletonWorkflowService.ModelPayload(modelDirectory)!;
        using (var sourceConfig = File.OpenRead(Path.Combine(sourcePayload, "single-config.toml")))
            metadata["sourceModelConfigSha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(sourceConfig)).ToLowerInvariant();
        File.WriteAllText(metadataPath, metadata.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        var reportPath = Path.Combine(runtime, "build-report.json");
        if (File.Exists(reportPath))
        {
            var report = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(reportPath))!.AsObject();
            report["independentResources"] = metadata.DeepClone();
            File.WriteAllText(reportPath, report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        }
    }

    internal static async Task<string> SynchronizeIndependentProfileAsync(string modelDirectory, string animationDirectory,
        string outputRoot, string modelNodeId, Action<string>? stage, CancellationToken cancellationToken)
    {
        var payload = IndependentSkeletonWorkflowService.ModelPayload(modelDirectory)
            ?? throw new InvalidDataException("模型缺少真实单骨架 bind/config。");
        var runner = Path.Combine(AppContext.BaseDirectory, "anim_batch_mod", "runtime", "python.exe");
        var script = Path.Combine(AppContext.BaseDirectory, "anim_batch_mod", "main.py");
        var runtime = Path.Combine(outputRoot, "runtime");
        var result = await Hd2ModProcess.RunAsync(runner, ["-X", "utf8", script, "independent-animation", "sync-profile",
            "--model-directory", payload, "--route-model-directory", modelDirectory, "--animation-directory", animationDirectory,
            "--output", runtime, "--source-model-node-id", modelNodeId], cancellationToken);
        if (result.ExitCode != 0) throw new InvalidDataException(Hd2ModProcess.Explain(result, "独立骨架登记/profile 同步"));
        File.Copy(Path.Combine(runtime, "build-report.json"), Path.Combine(outputRoot, "build-report.json"));
        ValidateIndependentCompanion(outputRoot);
        BindIndependentCompanionToModel(runtime, modelDirectory, modelNodeId);
        stage?.Invoke("独立 FSM、当前模型/换甲登记及公共合并 Lua 已同步，动画字节复用");
        return runtime;
    }

    /// <summary>Refresh only the small profile registration, preserving the full-body patch set.</summary>
    internal static async Task<bool> RefreshStoredLayoutsAsync(string modelDirectory, string modelPayload,
        string animationDirectory, string modelNodeId, CancellationToken token)
    {
        var runner = Path.Combine(AppContext.BaseDirectory, "anim_batch_mod", "runtime", "python.exe");
        var script = Path.Combine(AppContext.BaseDirectory, "anim_batch_mod", "main.py");
        // Do not kill Python in the middle of committing the small registration group.
        token.ThrowIfCancellationRequested();
        var result = await Hd2ModProcess.RunAsync(runner, ["-X", "utf8", script, "independent-animation", "refresh-layouts",
            "--model-directory", modelPayload, "--route-model-directory",
            NativeFirstArmorMode.AppliesTo(modelDirectory) ? modelPayload : modelDirectory,
            "--animation-directory", animationDirectory, "--source-model-node-id", modelNodeId, "--apply"],
            CancellationToken.None).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new InvalidDataException(Hd2ModProcess.Explain(result, "刷新当前骨架部件登记"));
        using var response = JsonDocument.Parse(result.Output);
        return response.RootElement.GetProperty("changed").GetBoolean();
    }

    internal static void ValidateIndependentCompanion(string outputRoot)
        => ValidateIndependentCompanion(Path.Combine(outputRoot, "runtime"), outputRoot);

    /// <summary>
    /// 失败取证：完整退出码、stderr、stdout 与 build-report.json 写到 logs\anim-build-failures。
    /// <para>
    /// 这里刻意不抛：取证失败不能盖掉真正的构建失败原因。
    /// </para>
    /// </summary>
    private static void PersistFailedBuild(string outputRoot, Hd2ModProcess.Result result, string stage, Exception? failure = null)
    {
        try
        {
            var directory = Path.Combine(AppContext.BaseDirectory, "logs", "anim-build-failures");
            Directory.CreateDirectory(directory);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            var path = Path.Combine(directory, "single-" + stamp + ".log");
            var text = new StringBuilder();
            text.AppendLine("exit=" + result.ExitCode);
            text.AppendLine("stage=" + stage);
            if (failure is not null) text.AppendLine(failure.ToString());
            text.AppendLine("--- stderr ---");
            text.AppendLine(result.Error);
            text.AppendLine("--- stdout ---");
            text.AppendLine(result.Output);
            var report = Path.Combine(outputRoot, "build-report.json");
            if (File.Exists(report))
            {
                text.AppendLine("--- build-report.json ---");
                text.AppendLine(File.ReadAllText(report));
            }
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
            LogService.Error("单 HD2 骨架动画生成失败，完整输出已保存：" + path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogService.Error("单 HD2 骨架动画生成失败（取证文件写入失败：" + exception.Message + "）");
        }
    }

    internal static void ValidateStoredIndependentCompanion(string directory)
        => ValidateIndependentCompanion(directory, directory);

    private static void ValidateIndependentCompanion(string runtimeDirectory, string reportDirectory)
    {
        using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(reportDirectory, "build-report.json")));
        var fullClipCount = SingleSkeletonAnimationReport.Validate(report.RootElement);
        using var d = JsonDocument.Parse(File.ReadAllText(Path.Combine(runtimeDirectory, "independent-animation.json")));
        var r = d.RootElement;
        if (!r.TryGetProperty("independentAnimationCount", out var independentCount)
            || independentCount.ValueKind != JsonValueKind.Number || !independentCount.TryGetInt32(out var count) || count != fullClipCount)
            throw new InvalidDataException($"单骨架独立配套的动画数与已校验播放模板不一致，要求 {fullClipCount} 条完整动画。");
        if (r.GetProperty("contract").GetString() != "independent-animation-extra-fsm-v1"
            || r.GetProperty("extraStateMachineCount").GetInt32() != 1
            || r.GetProperty("originalAnimationOverrides").GetInt32() != 0
            || r.GetProperty("originalStateMachineOverrides").GetInt32() != 0
            || !r.GetProperty("payloadUnchanged").GetBoolean())
            throw new InvalidDataException("单骨架额外 patch 缺少独立ID/FSM字节保留契约；拒绝按旧原生ID全局覆盖入库。");
        // 新打包链路默认只带 route profile 数据，不带自动 Lua；旧包仍按兼容路径校验。
        var autoLuaEnabled = !r.TryGetProperty("autoLuaEnabled", out var autoLuaElement) || autoLuaElement.GetBoolean();
        if (!r.GetProperty("profileDataOnly").GetBoolean())
            throw new InvalidDataException("独立骨架必须声明 profileDataOnly 运行时契约。");
        if (autoLuaEnabled && (!r.TryGetProperty("managedRegistryRevision", out var registryRevision)
            || registryRevision.GetString() != "independent-managed-r10-registry-r2"
            || r.GetProperty("activeRouterCount").GetInt32() != 1
            || r.GetProperty("routerModule").GetString() != "mods/hd2modmanager/physbone"))
            throw new InvalidDataException("独立骨架缺少统一登记/单写入者运行时，不能与旧 R10 混用。");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in report.RootElement.GetProperty("files").EnumerateArray())
        {
            var name = file.GetProperty("name").GetString();
            var expected = file.GetProperty("sha256").GetString();
            if (string.IsNullOrWhiteSpace(name) || Path.GetFileName(name) != name || !names.Add(name))
                throw new InvalidDataException("单骨架消费者文件名无效或重复。");
            var path = Path.Combine(runtimeDirectory, name);
            if (!File.Exists(path)) throw new InvalidDataException("单骨架消费者文件缺失：" + name);
            using var stream = File.OpenRead(path);
            if (!Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("单骨架消费者文件 SHA 不匹配：" + name);
        }
        var expectedConsumerCount = autoLuaEnabled ? 12 : 9;
        if (names.Count != expectedConsumerCount)
            throw new InvalidDataException($"单骨架实际消费者数量应为 {expectedConsumerCount}，当前 {names.Count}。");
        var requiredKeys = autoLuaEnabled
            ? new[] { "extraSkeletonPatch", "autoLuaPatch", "profilePatch" }
            : new[] { "extraSkeletonPatch", "profilePatch" };
        foreach (var key in requiredKeys)
        {
            var name = r.GetProperty(key).GetString();
            if (string.IsNullOrWhiteSpace(name) || Path.GetFileName(name) != name
                || !names.Contains(name) || !File.Exists(Path.Combine(runtimeDirectory, name)))
                throw new InvalidDataException("单骨架额外 patch 消费者不完整。");
        }
        if (!autoLuaEnabled && r.TryGetProperty("autoLuaPatch", out _))
            throw new InvalidDataException("profile-only 单骨架包不应声明 autoLuaPatch。");
    }
}
