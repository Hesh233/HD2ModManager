using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using HD2ModCore.Domain;
using HD2ModCore.Infrastructure;

namespace HD2ModManager.Services;

/// <summary>
/// 修复版本更新后的动画补丁：把旧 90 通道（legacy 基础骨架顺序）的动画整批重映射为
/// 当前游戏 91 通道（原生骨表顺序），补齐 <c>attach_utility_slot</c>，再原子覆盖该配置
/// 条目的动画 patch。
/// <para>
/// 字节转换在随包 Python 里做（<c>repair-animation-skeleton</c>）：按 hash 重排通道、
/// 按原导入格式补新骨初始姿态与静态位置/旋转关键帧、保留事件与时序。这里只负责
/// 定位补丁、调用、备份、校验、原子提交、刷新库与显式部署，失败时不留下半个 patch。
/// </para>
/// </summary>
internal static class SkeletonVersionRepairService
{
    internal const string NoteFileName = "skeleton-version-repair.json";

    internal sealed record RepairRow(string Id, int InputChannels, int OutputChannels,
        int InputKeys, int AddedKeys, int FinalKeys, bool Additive, bool Unchanged);

    internal sealed record RepairResult(string Patch, int PatchIndex, IReadOnlyList<string> Files,
        IReadOnlyList<RepairRow> Animations, bool Changed, string? NoteText,
        string? BackupDirectory, double Seconds, string? DeploymentError);

    internal sealed record RepairNote(DateTimeOffset Time, string Patch, int PatchIndex,
        IReadOnlyList<string> Ids, int Count);

    internal static string NotePath(string companionDirectory) => Path.Combine(companionDirectory, NoteFileName);

    /// <summary>详情页备注：最近一次修复的 patch 与替换的动画 ID。</summary>
    internal static string? Describe(RepairNote? note)
    {
        if (note is null || note.Ids.Count == 0) return null;
        var listed = string.Join("、", note.Ids.Take(8));
        var suffix = note.Ids.Count > 8 ? $"（共 {note.Ids.Count} 个）" : string.Empty;
        return $"骨骼版本修复：{note.Patch} 已按当前游戏骨表重烘 {note.Count} 条动画（{listed}{suffix}，{note.Time.ToLocalTime():yyyy-MM-dd HH:mm}）";
    }

    internal static RepairNote? ReadNote(string companionDirectory)
    {
        var path = NotePath(companionDirectory);
        if (!File.Exists(path)) return null;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var ids = root.TryGetProperty("ids", out var array) && array.ValueKind == JsonValueKind.Array
                ? array.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString()!).Where(text => !string.IsNullOrWhiteSpace(text)).ToArray()
                : [];
            return new RepairNote(
                root.TryGetProperty("time", out var time) && time.TryGetDateTimeOffset(out var stamp) ? stamp : DateTimeOffset.MinValue,
                root.TryGetProperty("patch", out var patch) ? patch.GetString() ?? string.Empty : string.Empty,
                root.TryGetProperty("patchIndex", out var index) && index.TryGetInt32(out var parsed) ? parsed : 0,
                ids, ids.Length);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 找到这条配置真正生效的动画 patch：优先用 ID 映射表声明的名字，其次用构建报告里的
    /// <c>files</c> 中带 ANIMATION 的最小序号 patch；最后才在目录里扫描。只读，不改盘。
    /// </summary>
    internal static string? ResolveAnimationPatch(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return null;
        var declared = DeclaredPatch(directory);
        if (!string.IsNullOrWhiteSpace(declared) && IsPatchName(declared) && File.Exists(Path.Combine(directory, declared)))
            return declared;
        // 旧包没有动画 ID 映射表：构建报告里按 patch 序号排在最前的那一支就是动画，
        // 后面才是 FSM / profile 支。真正的资源格式校验交给 Python 门禁。
        var fromReport = ReportedPatches(directory)
            .FirstOrDefault(name => File.Exists(Path.Combine(directory, name)));
        if (!string.IsNullOrWhiteSpace(fromReport)) return fromReport;
        return Directory.EnumerateFiles(directory)
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrWhiteSpace(name) && IsPatchName(name!))
            .OrderBy(name => PatchIndex(name!))
            .Select(name => name!)
            .FirstOrDefault();
    }

    private static string? DeclaredPatch(string directory)
    {
        var path = Path.Combine(directory, "animation-id-map.json");
        if (!File.Exists(path)) return null;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("animationPatch", out var direct)
                && direct.ValueKind == JsonValueKind.String)
                return direct.GetString();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        return null;
    }

    private static IReadOnlyList<string> ReportedPatches(string directory)
    {
        var path = Path.Combine(directory, "build-report.json");
        if (!File.Exists(path)) return [];
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("files", out var files)
                || files.ValueKind != JsonValueKind.Array) return [];
            return files.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("name", out var cell)
                    && cell.ValueKind == JsonValueKind.String)
                .Select(item => item.GetProperty("name").GetString() ?? string.Empty)
                .Where(IsPatchName)
                .OrderBy(PatchIndex)
                .ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private static bool IsPatchName(string name)
        => name.EndsWith(".gpu_resources", StringComparison.Ordinal) == false
           && name.EndsWith(".stream", StringComparison.Ordinal) == false
           && name.Contains(".patch_", StringComparison.Ordinal)
           && int.TryParse(name.Split(".patch_", StringSplitOptions.None).LastOrDefault(), out _);

    private static int PatchIndex(string name)
        => int.TryParse(name.Split(".patch_", StringSplitOptions.None).LastOrDefault(), out var index) ? index : int.MaxValue;

    internal static async Task<RepairResult> RunAsync(ModLibraryService library, ProfileService profiles,
        ModNode companion, Action<string>? stage, CancellationToken token)
    {
        if (companion is null) throw new InvalidOperationException("没有选中的配置条目。");
        if (!VpkAnimationBuildService.IsRuntimeAvailable())
            throw new InvalidDataException("随包 Python 运行时缺失，请用完整管理器重试。");
        var directory = IndependentSkeletonWorkflowService.DirectoryOf(library, companion);
        var patch = ResolveAnimationPatch(directory)
            ?? throw new InvalidDataException("该配置里没有可识别的动画 patch，无法做骨骼版本修复。");
        var patchPath = Path.Combine(directory, patch);
        var previous = ReadNote(directory);
        var staging = Path.Combine(Path.GetTempPath(), "hd2-repair-skeleton-" + Guid.NewGuid().ToString("N"));
        var output = Path.Combine(staging, "out");
        Directory.CreateDirectory(output);
        try
        {
            stage?.Invoke($"校验动画补丁：{patch}");
            var arguments = new List<string>
            {
                "-X", "utf8", Path.Combine(AppContext.BaseDirectory, "anim_batch_mod", "main.py"),
                "repair-animation-skeleton",
                "--animation-directory", patchPath,
                "--output", output,
                "--game-data", SettingsService.GetGameDataFolder(),
            };
            var runner = Path.Combine(AppContext.BaseDirectory, "anim_batch_mod", "runtime", "python.exe");
            var result = await Hd2ModProcess.RunAsync(runner, arguments, token,
                (_, _, _, text) => stage?.Invoke(text)).ConfigureAwait(false);
            if (result.ExitCode != 0)
                throw new InvalidDataException(ExplainFailure(result));
            var report = ParseReport(result.Output);
            token.ThrowIfCancellationRequested();

            var files = report.Files.Where(name => !string.IsNullOrWhiteSpace(name)
                && Path.GetFileName(name) == name).ToArray();
            if (report.Files.Count == 0)
                throw new InvalidDataException("修复结果里没有可提交的文件。");

            // 整批提交前先整批备份：失败时原 patch 与 sidecar 都能整份取回。
            string? backup = null;
            if (report.Changed)
            {
                stage?.Invoke("备份原动画补丁");
                backup = BackupPatch(directory, files);
            }

            var changed = new List<string>();
            var identical = new List<string>();
            foreach (var name in files)
            {
                var source = Path.Combine(output, name);
                if (!File.Exists(source)) continue;
                var target = Path.Combine(directory, name);
                if (CommitFile(source, target)) changed.Add(name); else identical.Add(name);
            }
            if (report.Changed && changed.Count == 0 && identical.Count == 0)
                throw new InvalidDataException("没有写出任何 patch 文件。");
            if (identical.Count > 0)
                stage?.Invoke($"其中 {identical.Count} 个文件与现有内容一致，未覆盖。");

            UpdateBuildReportHashes(directory, output, files);

            var ids = report.Animations.Where(row => !row.Unchanged).Select(row => row.Id).ToArray();
            var merged = ids.Concat(previous?.Ids ?? Array.Empty<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(40).ToArray();
            var note = new RepairNote(DateTimeOffset.Now, report.Patch, report.PatchIndex, merged, report.Animations.Count);
            var noteTemporary = Path.Combine(staging, "note.json");
            File.WriteAllText(noteTemporary, JsonSerializer.Serialize(new
            {
                contract = "skeleton-version-repair-v1",
                time = note.Time, patch = note.Patch, patchIndex = note.PatchIndex,
                count = note.Count, ids = note.Ids, animations = report.Animations,
                backupDirectory = backup,
            }, new JsonSerializerOptions { WriteIndented = true }));
            CommitFile(noteTemporary, NotePath(directory));

            stage?.Invoke("刷新库内容与派生数据");
            await library.RefreshCommittedContentAsync([companion.Id], notifyContentChange: true,
                cancellationToken: CancellationToken.None).ConfigureAwait(false);
            stage?.Invoke("动画已修复，正在部署到游戏目录");
            var deployment = await profiles.RequestActiveProfileDeploymentAsync(CancellationToken.None).ConfigureAwait(false);
            var deploymentError = deployment?.Stage == ProfileDeploymentStage.Failed
                ? (deployment.ApplyResult?.Issues
                    .Where(issue => issue.Severity == CoreIssueSeverity.Error)
                    .Select(issue => issue.Message).FirstOrDefault() ?? deployment.Message ?? "部署失败")
                : null;
            if (deploymentError is not null)
            {
                LogService.Warn("骨骼版本修复后部署失败：" + deploymentError);
                stage?.Invoke("部署到游戏目录失败：" + deploymentError);
            }
            return new RepairResult(report.Patch, report.PatchIndex, files, report.Animations,
                report.Changed, Describe(note), backup, report.Seconds, deploymentError);
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string BackupPatch(string directory, IEnumerable<string> names)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HD2ModManager", "skeleton-repair-backups");
        Directory.CreateDirectory(root);
        var folder = Path.Combine(root, DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture)
            + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        foreach (var name in names)
        {
            var source = Path.Combine(directory, name);
            if (File.Exists(source)) File.Copy(source, Path.Combine(folder, name), true);
        }
        return folder;
    }

    /// <summary>与上传动画同样的提交方式：同卷临时文件 + File.Replace，失败不留半个 patch。</summary>
    private static bool CommitFile(string source, string target)
    {
        var directory = Path.GetDirectoryName(target)!;
        var existing = File.Exists(target);
        if (existing && SameContent(source, target)) return false;
        var attributes = existing ? File.GetAttributes(target) : FileAttributes.Normal;
        var readOnly = existing
            ? (attributes & FileAttributes.ReadOnly) != 0
            : Directory.EnumerateFiles(directory, "*.patch_*")
                .Any(path => (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0);
        var temporary = target + ".repair-" + Guid.NewGuid().ToString("N");
        File.Copy(source, temporary, true);
        try
        {
            if (existing)
            {
                File.SetAttributes(target, attributes & ~FileAttributes.ReadOnly);
                File.Replace(temporary, target, null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temporary, target);
            }
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
        File.SetAttributes(target, readOnly ? FileAttributes.ReadOnly : FileAttributes.Normal);
        return true;
    }

    private static bool SameContent(string source, string target)
    {
        var leftInfo = new FileInfo(source);
        var rightInfo = new FileInfo(target);
        if (leftInfo.Length != rightInfo.Length) return false;
        using var left = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        using var right = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        var a = new byte[1 << 16];
        var b = new byte[1 << 16];
        while (true)
        {
            var leftRead = left.Read(a, 0, a.Length);
            var rightRead = right.Read(b, 0, b.Length);
            if (leftRead != rightRead) return false;
            if (leftRead == 0) return true;
            if (!a.AsSpan(0, leftRead).SequenceEqual(b.AsSpan(0, rightRead))) return false;
        }
    }

    private static void UpdateBuildReportHashes(string directory, string output, IEnumerable<string> files)
    {
        var reportPath = Path.Combine(directory, "build-report.json");
        if (!File.Exists(reportPath)) return;
        try
        {
            var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in files)
            {
                var path = Path.Combine(output, name);
                if (File.Exists(path))
                    hashes[name] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
            }
            var node = JsonNode.Parse(File.ReadAllText(reportPath));
            if (node is not JsonObject root || root["files"] is not JsonArray rows) return;
            foreach (var row in rows.OfType<JsonObject>())
            {
                if (row["name"] is JsonValue value && value.TryGetValue<string>(out var name)
                    && hashes.TryGetValue(name, out var digest))
                    row["sha256"] = digest;
            }
            File.WriteAllText(reportPath, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            LogService.Warn("更新骨骼修复后的构建报告哈希失败：" + error.Message);
        }
    }

    private sealed record ParsedReport(string Patch, int PatchIndex, IReadOnlyList<string> Files,
        IReadOnlyList<RepairRow> Animations, bool Changed, double Seconds);

    private static ParsedReport ParseReport(string stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout)) throw new InvalidDataException("骨骼修复没有返回结果。");
        var start = stdout.IndexOf('{');
        if (start < 0) throw new InvalidDataException("骨骼修复结果不是 JSON：" + stdout.Trim());
        using var document = JsonDocument.Parse(stdout[start..]);
        var root = document.RootElement;
        var status = root.TryGetProperty("status", out var value) ? value.GetString() : null;
        if (status != "complete")
            throw new InvalidDataException(root.TryGetProperty("error", out var error)
                ? error.GetString() ?? "骨骼修复失败。" : "骨骼修复失败。");
        var files = root.TryGetProperty("files", out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Select(item => item.GetString() ?? string.Empty)
                .Where(name => name.Length > 0).ToArray()
            : [];
        var animations = new List<RepairRow>();
        if (root.TryGetProperty("animations", out var rows) && rows.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in rows.EnumerateArray())
            {
                animations.Add(new RepairRow(
                    Text(row, "id"), Number(row, "inputChannels"), Number(row, "outputChannels"),
                    Number(row, "inputKeys"), Number(row, "addedKeys"), Number(row, "finalKeys"),
                    row.TryGetProperty("additive", out var additive) && additive.ValueKind == JsonValueKind.True,
                    row.TryGetProperty("unchanged", out var unchanged) && unchanged.ValueKind == JsonValueKind.True));
            }
        }
        if (animations.Count == 0) throw new InvalidDataException("骨骼修复没有处理任何动画。");
        var patch = string.Empty;
        var patchIndex = 0;
        if (root.TryGetProperty("patches", out var patches) && patches.ValueKind == JsonValueKind.Array)
        {
            var first = patches.EnumerateArray().FirstOrDefault();
            if (first.ValueKind == JsonValueKind.Object)
            {
                patch = Text(first, "patch");
                patchIndex = first.TryGetProperty("patchIndex", out var pi) && pi.TryGetInt32(out var p) ? p : 0;
            }
        }
        return new ParsedReport(patch, patchIndex, files, animations,
            root.TryGetProperty("changed", out var changed) && changed.ValueKind == JsonValueKind.True,
            root.TryGetProperty("seconds", out var seconds) && seconds.TryGetDouble(out var elapsed) ? elapsed : 0);
    }

    private static string Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty : string.Empty;

    private static int Number(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number) ? number : 0;

    private static string ExplainFailure(Hd2ModProcess.Result result)
    {
        var text = string.IsNullOrWhiteSpace(result.Output) ? result.Error : result.Output;
        text = text?.Trim() ?? string.Empty;
        if (text.StartsWith('{'))
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                if (document.RootElement.TryGetProperty("error", out var error))
                    return "骨骼修复失败：" + (error.GetString() ?? "未知原因");
            }
            catch (JsonException) { }
        }
        return "骨骼修复失败：" + (text.Length == 0 ? "未知原因" : text);
    }
}
