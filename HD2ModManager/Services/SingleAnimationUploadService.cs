using System.IO;
using System.Text.Json;
using HD2ModCore.Domain;
using HD2ModCore.Infrastructure;

namespace HD2ModManager.Services;

/// <summary>
/// 上传动画资源替换自定义动画：重烘 + 单骨架动画 ID 转换 + 写回/高位覆盖。
/// <para>
/// 输入是「动画资源」patch 载荷（或它的 ZIP），只取其中的 ANIMATION 资源。每个动画用
/// 该配套自己的有效 config 重烘，再按 <c>hash64(namespace + "/animations/&lt;原生ID&gt;")</c>
/// 换算成本单骨架的独立动画 ID —— 与全量烘培用的是同一个映射，所以 FSM 里已有的引用
/// 不需要改。上传的 ID 不在该模型的动画 ID 表里就直接失败，绝不写进没人引用的资源。
/// </para>
/// <para>
/// 两种提交方式：<b>写回动画文件</b>重写基础动画 patch（不可撤回）；<b>高位覆盖</b>在配置页
/// 新增一个独立成员「[单骨架动画附加](原名称)」，载荷只有被替换的那几个动画，排在基础配套
/// 之后生效，基础 patch 一个字节都不动。
/// </para>
/// </summary>
internal static class SingleAnimationUploadService
{
    internal const string NoteFileName = "single-animation-upload.json";
    internal const string AppendLabelPrefix = "[单骨架动画附加]";
    private const int NoteIdLimit = 10;
    private const int NoteHistoryLimit = 40;

    internal enum UploadMode
    {
        /// <summary>替换基础动画 patch 里对应的动画 ID（不可撤回）。</summary>
        WriteBack,
        /// <summary>在配置页新增一个独立成员，只含被替换的动画。</summary>
        Overlay,
    }

    internal sealed record AnimationRow(string NativeId, string IndependentId, long InputBytes, long OutputBytes,
        double DurationSeconds, bool Additive, bool Unchanged);

    internal sealed record UploadNote(string Mode, string Label, string PatchFile, int PatchIndex,
        DateTimeOffset Time, IReadOnlyList<string> NativeIds, int Count, string? ModelName,
        string? OverlayNodeId = null, string? OverlayRelativePath = null);

    internal sealed record UploadResult(string Mode, string Label, string PatchFile, int PatchIndex,
        IReadOnlyList<AnimationRow> Animations, string? NoteText, double Seconds, bool ContentChanged,
        string? OverlayEntryName = null, string? DeploymentError = null);

    internal static string ModeName(UploadMode mode) => mode == UploadMode.WriteBack ? "写回动画文件" : "高位覆盖";

    internal static string NotePath(string companionDirectory) => Path.Combine(companionDirectory, NoteFileName);

    /// <summary>附加条目显示名：`[单骨架动画](test01)` → `[单骨架动画附加](test01)`。</summary>
    internal static string AppendLabel(string modName)
    {
        var inner = modName?.Trim() ?? string.Empty;
        var prefix = VpkImportService.SingleAnimationPrefix;
        if (inner.StartsWith(prefix, StringComparison.Ordinal))
        {
            var rest = inner[prefix.Length..].Trim();
            if (rest.Length > 0) return AppendLabelPrefix + rest;
        }
        return AppendLabelPrefix + "(" + (inner.Length == 0 ? "未命名" : inner) + ")";
    }

    /// <summary>详情页备注：列出最近 10 个被替换的原动画 ID。</summary>
    internal static string? Describe(UploadNote? note)
    {
        if (note is null || note.NativeIds.Count == 0) return null;
        var latest = note.NativeIds.Take(NoteIdLimit).ToArray();
        var text = $"{note.Mode}：已替换原动画 id " + string.Join("、", latest);
        if (note.NativeIds.Count > NoteIdLimit)
            text += $"（共 {note.NativeIds.Count} 个，仅列最新 {NoteIdLimit} 个）";
        if (note.Mode == ModeName(UploadMode.Overlay))
            text += $"；配置页新增独立成员「{note.Label}」";
        return text + $"（{note.Time.ToLocalTime():yyyy-MM-dd HH:mm}）";
    }

    internal static UploadNote? ReadNote(string companionDirectory)
    {
        var path = NotePath(companionDirectory);
        if (!File.Exists(path)) return null;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var ids = root.TryGetProperty("nativeIds", out var array) && array.ValueKind == JsonValueKind.Array
                ? array.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString()!).Where(text => !string.IsNullOrWhiteSpace(text)).ToArray()
                : [];
            return new UploadNote(
                root.TryGetProperty("mode", out var mode) ? mode.GetString() ?? string.Empty : string.Empty,
                root.TryGetProperty("label", out var label) ? label.GetString() ?? string.Empty : string.Empty,
                root.TryGetProperty("patchFile", out var patch) ? patch.GetString() ?? string.Empty : string.Empty,
                root.TryGetProperty("patchIndex", out var index) && index.TryGetInt32(out var parsed) ? parsed : 0,
                root.TryGetProperty("time", out var time) && time.TryGetDateTimeOffset(out var stamp) ? stamp : DateTimeOffset.MinValue,
                ids, ids.Length,
                root.TryGetProperty("modelName", out var model) ? model.GetString() : null,
                root.TryGetProperty("overlayNodeId", out var nodeId) ? nodeId.GetString() : null,
                root.TryGetProperty("overlayRelativePath", out var relativePath) ? relativePath.GetString() : null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal static async Task<UploadResult> RunAsync(ModLibraryService library, ProfileService profiles, ModNode companion,
        string uploadPath, UploadMode mode, Action<string>? stage, CancellationToken token)
    {
        if (companion is null) throw new InvalidOperationException("没有选中的动画配套。");
        if (!VpkAnimationBuildService.IsRuntimeAvailable())
            throw new InvalidDataException("随包 Python 运行时缺失，请用完整管理器重试。");
        if (string.IsNullOrWhiteSpace(uploadPath)) throw new InvalidDataException("没有选择要上传的动画文件。");
        if (!File.Exists(uploadPath) && !Directory.Exists(uploadPath))
            throw new FileNotFoundException("上传的动画文件不存在：" + uploadPath);
        if (!IndependentSkeletonWorkflowService.TryResolveModel(library, companion, out var model))
            throw new InvalidDataException("按名字匹配不到该动画配套对应的单骨架模型，无法确认骨架；请先修复模型关联。");
        var modelDirectory = IndependentSkeletonWorkflowService.DirectoryOf(library, model);
        var payload = IndependentSkeletonWorkflowService.ModelPayload(modelDirectory)
            ?? throw new InvalidDataException("来源模型缺少单骨架 bind/config，无法重烘。");
        var companionDirectory = IndependentSkeletonWorkflowService.DirectoryOf(library, companion);
        if (!File.Exists(Path.Combine(companionDirectory, "independent-animation.json")))
            throw new InvalidDataException("当前 Mod 不是单骨架动画配套，不能上传替换动画。");
        // 两条单骨架路线（spawn 配套 / 同 id 覆盖主动画）都走同一张打包期产出的
        // animation-id-map.json：上传的原生 id 先查表换成本包 id，再按该包的通道数
        // （含物理烘培追加的弹簧/VRD 通道）重烘。没有映射表的旧包只能重新打包。
        var idMap = Path.Combine(companionDirectory, "animation-id-map.json");
        if (!File.Exists(idMap) && IndependentSkeletonWorkflowService.IsAvatarOverride(companionDirectory))
            throw new InvalidDataException(
                "该「单骨架动画替换主动画」配套是旧版本产物，缺少动画 ID 映射表：请先点「更新独立骨架」重新打包，再上传动画。");

        var previous = ReadNote(companionDirectory);
        var label = AppendLabel(companion.Metadata.Name);
        var staging = Path.Combine(Path.GetTempPath(), "hd2-upload-animation-" + Guid.NewGuid().ToString("N"));
        var output = Path.Combine(staging, "out");
        Directory.CreateDirectory(output);
        try
        {
            stage?.Invoke($"校验上传内容并按名字匹配骨架：{model.Metadata.Name}");
            var arguments = new List<string>
            {
                "-X", "utf8", Path.Combine(AppContext.BaseDirectory, "anim_batch_mod", "main.py"), "upload-animation",
                "--model-directory", payload,
                "--route-model-directory", modelDirectory,
                "--animation-directory", companionDirectory,
                "--upload", uploadPath,
                "--output", output,
                "--mode", mode == UploadMode.WriteBack ? "rewrite" : "overlay",
                "--game-data", SettingsService.GetGameDataFolder(),
                "--config", NativeSkeletonProjectService.ResolveConfig(modelDirectory),
            };
            var runner = Path.Combine(AppContext.BaseDirectory, "anim_batch_mod", "runtime", "python.exe");
            var result = await Hd2ModProcess.RunAsync(runner, arguments, token,
                (_, _, _, text) => stage?.Invoke(text)).ConfigureAwait(false);
            if (result.ExitCode != 0)
                throw new InvalidDataException(ExplainFailure(result));
            var report = ParseReport(result.Output);
            token.ThrowIfCancellationRequested();

            var changed = new List<string>();
            var identical = new List<string>();
            string? overlayNodeId = null;
            string? overlayRelativePath = null;

            if (mode == UploadMode.WriteBack)
            {
                stage?.Invoke("提交重写后的基础动画 patch（不可撤回）");
                foreach (var name in report.Files)
                {
                    var source = Path.Combine(output, name);
                    if (!File.Exists(source)) continue;
                    var target = Path.Combine(companionDirectory, name);
                    if (CommitFile(source, target)) changed.Add(name); else identical.Add(name);
                }
                var reportPath = Path.Combine(output, "build-report.json");
                if (File.Exists(reportPath))
                {
                    var target = Path.Combine(companionDirectory, "build-report.json");
                    if (CommitFile(reportPath, target)) changed.Add("build-report.json"); else identical.Add("build-report.json");
                }
                // 重烘是确定性的：重复上传同一批动画会得到同样的字节。这时"没有改动"不是错误，
                // 但一份文件都没产出说明链路断了，仍然要报错。
                if (changed.Count == 0 && identical.Count == 0)
                    throw new InvalidDataException("重烘结果里没有可提交的文件。");
                if (identical.Count > 0)
                    stage?.Invoke($"其中 {identical.Count} 个文件与现有内容一致（{string.Join("、", identical)}），无需覆盖。");

                // 写回之后高位覆盖必须同时撤销：它排在基础配套之后、序号更大，
                // 留着就会盖住刚写回的基础 patch —— 表现就是"明明写回了，游戏里还是上一次的动画"。
                var stale = new List<string>(report.AppendPatches);
                // 只有**旧实现**写进基础配套目录的附加 patch 才需要按文件清掉；
                // 新实现的附加条目是独立节点，整条撤销（见下面），它的 patch 不在这个目录里。
                if (previous is not null && previous.Mode == ModeName(UploadMode.Overlay)
                    && string.IsNullOrWhiteSpace(previous.OverlayNodeId)
                    && !string.IsNullOrWhiteSpace(previous.PatchFile)) stale.Add(previous.PatchFile);
                var removed = RemoveOverlayPatches(companionDirectory, stale, report.PatchFile);
                if (removed > 0) stage?.Invoke($"已删除旧的高位覆盖 patch（否则它会盖住写回结果，共 {removed} 个文件）");
                var overlay = SingleAnimationOverlayEntry.Find(library, label, previous?.OverlayNodeId);
                if (overlay is not null)
                    await SingleAnimationOverlayEntry.RemoveAsync(library, profiles, overlay, stage, token)
                        .ConfigureAwait(false);
            }
            else
            {
                stage?.Invoke($"在配置页新增独立成员「{label}」");
                var overlay = SingleAnimationOverlayEntry.Find(library, label, previous?.OverlayNodeId);
                var nodeId = overlay?.Id ?? ModNodeId.New();
                var relativePath = overlay?.RelativePath
                    ?? SingleAnimationOverlayEntry.ResolveRelativePath(library, label);
                var notes = SingleAnimationOverlayEntry.BuildNotes(companion.Metadata.Name, report.Animations.Count);
                var directory = Path.Combine(library.ModsRootDirectory, relativePath);
                SingleAnimationOverlayEntry.WritePayload(directory, output, report.Files, nodeId, label, notes);
                await library.UpsertPayloadNodeAsync(nodeId, relativePath, label, notes, token)
                    .ConfigureAwait(false);
                // 排在基础配套之后 → 同一 archive 里拿到更大的 patch 序号 → 覆盖生效。
                await profiles.PlaceEntryAfterAsync(companion.Id.Value.ToString("N"), nodeId.Value.ToString("N"), token)
                    .ConfigureAwait(false);
                overlayNodeId = nodeId.Value.ToString("N");
                overlayRelativePath = relativePath;
                changed.AddRange(report.Files);

                // 旧实现把高位覆盖写成基础配套目录里的附加 patch（序号更高）。
                // 那种文件会盖住新的独立条目，也盖住以后写回的结果，必须清掉。
                var stale = new List<string>(report.AppendPatches);
                if (previous is not null && previous.Mode == ModeName(UploadMode.Overlay)
                    && string.IsNullOrWhiteSpace(previous.OverlayNodeId)
                    && !string.IsNullOrWhiteSpace(previous.PatchFile)) stale.Add(previous.PatchFile);
                var removed = RemoveOverlayPatches(companionDirectory, stale, report.PatchFile);
                if (removed > 0) stage?.Invoke($"已清理基础配套目录里的旧附加 patch（{removed} 个文件），改由独立条目承载");
            }

            // 备注保留历史：本次替换的 ID 排在最前，最多存 40 条，详情页只展示最新 10 条。
            var history = (previous?.NativeIds ?? Array.Empty<string>());
            var merged = report.Animations.Select(row => row.NativeId).Concat(history)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(NoteHistoryLimit).ToArray();
            var note = new UploadNote(ModeName(mode), mode == UploadMode.Overlay ? label : string.Empty,
                report.PatchFile, report.PatchIndex, DateTimeOffset.Now, merged, merged.Length,
                model.Metadata.Name, overlayNodeId, overlayRelativePath);
            var notePath = NotePath(companionDirectory);
            var noteTemporary = Path.Combine(staging, "note.json");
            File.WriteAllText(noteTemporary, JsonSerializer.Serialize(new
            {
                contract = "single-animation-upload-v1",
                mode = note.Mode,
                label = note.Label,
                patchFile = note.PatchFile,
                patchIndex = note.PatchIndex,
                time = note.Time,
                modelName = note.ModelName,
                count = note.Count,
                overlayNodeId = note.OverlayNodeId,
                overlayRelativePath = note.OverlayRelativePath,
                nativeIds = note.NativeIds,
                animations = report.Animations,
            }, new JsonSerializerOptions { WriteIndented = true }));
            CommitFile(noteTemporary, notePath);

            stage?.Invoke("刷新库内容与派生数据");
            var affected = new List<ModNodeId> { companion.Id };
            if (overlayNodeId is not null && Guid.TryParse(overlayNodeId, out var parsedOverlay))
                affected.Add(new ModNodeId(parsedOverlay));
            await library.RefreshCommittedContentAsync(affected, notifyContentChange: true,
                cancellationToken: CancellationToken.None).ConfigureAwait(false);
            // 主动请求一次部署，不靠"库内容变了"的事件冒泡。
            //
            // 为什么必须显式请求：高位覆盖的产物落在**独立条目**的目录里，游戏目录里的
            // 目标链接只有部署时才会被创建。旧实现把产物写在基础配套目录中，那个目录
            // 已经被链接过，所以内容一改就"碰巧"生效了；独立条目没有这个便利——不部署，
            // 游戏里就完全看不到，表现就是"上传成功但没生效"。
            //
            // 而且必须**等它跑完**并把结果报出来：部署会因为跨卷、没有符号链接特权等
            // 原因失败。只发事件不等待的话，失败会被静默吞掉，用户只看到"上传成功"。
            stage?.Invoke("动画已提交，正在部署到游戏目录");
            var deployment = await profiles.RequestActiveProfileDeploymentAsync(CancellationToken.None).ConfigureAwait(false);
            if (deployment is not null && deployment.Stage == HD2ModCore.Domain.ProfileDeploymentStage.Failed)
            {
                var detail = deployment.ApplyResult?.Issues
                    .Where(issue => issue.Severity == CoreIssueSeverity.Error)
                    .Select(issue => issue.Message)
                    .FirstOrDefault();
                LogService.Warn("上传动画后的部署失败：" + (detail ?? deployment.Message ?? "未知原因"));
                stage?.Invoke("部署到游戏目录失败：" + (detail ?? deployment.Message ?? "未知原因"));
            }
            return new UploadResult(note.Mode, note.Label, report.PatchFile, report.PatchIndex,
                report.Animations, Describe(note), report.Seconds, changed.Count > 0,
                mode == UploadMode.Overlay ? label : null,
                deployment?.Stage == HD2ModCore.Domain.ProfileDeploymentStage.Failed
                    ? (deployment.ApplyResult?.Issues
                        .Where(issue => issue.Severity == CoreIssueSeverity.Error)
                        .Select(issue => issue.Message).FirstOrDefault() ?? deployment.Message ?? "部署失败")
                    : null);
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// 库里的配套文件是只读的（防止误改），替换前必须先摘掉只读位；提交用"同卷临时文件 +
    /// File.Replace"，中途失败不会留下半个 patch。新增的附加 patch 跟随同目录 patch 的只读状态。
    /// 内容与目标一致时直接跳过，避免无意义的写入。
    /// </summary>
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
        var temporary = target + ".upload-" + Guid.NewGuid().ToString("N");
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
        var sourceInfo = new FileInfo(source);
        var targetInfo = new FileInfo(target);
        if (sourceInfo.Length != targetInfo.Length) return false;
        // 基础动画 patch 有几百 MB，必须流式比对，不能整份读进内存。
        using var left = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        using var right = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        var leftBuffer = new byte[1 << 16];
        var rightBuffer = new byte[1 << 16];
        while (true)
        {
            var leftRead = left.Read(leftBuffer, 0, leftBuffer.Length);
            var rightRead = right.Read(rightBuffer, 0, rightBuffer.Length);
            if (leftRead != rightRead) return false;
            if (leftRead == 0) return true;
            if (!leftBuffer.AsSpan(0, leftRead).SequenceEqual(rightBuffer.AsSpan(0, rightRead))) return false;
        }
    }

    /// <summary>删掉旧实现写在基础配套目录里的附加 patch（连同两个空 sidecar）；基础动画 patch 与本次结果同名的一律保留。</summary>
    private static int RemoveOverlayPatches(string directory, IEnumerable<string> names, string keepName)
    {
        var removed = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name) || Path.GetFileName(name) != name) continue;
            if (!seen.Add(name)) continue;
            foreach (var candidate in new[] { name, name + ".gpu_resources", name + ".stream" })
            {
                // sidecar 跟着它的 base 走：base 是本次结果时，它的 sidecar 也必须留着。
                // 独立条目的 patch 名字和基础动画 patch 一样（都是 <archive>.patch_0），
                // 只比 base 名字的话会把基础动画 patch 的两个 sidecar 一起删掉。
                var separator = candidate.LastIndexOf('.');
                var candidateBase = separator > 0 ? candidate[..separator] : candidate;
                if (string.Equals(candidateBase, keepName, StringComparison.OrdinalIgnoreCase)) continue;
                var path = Path.Combine(directory, candidate);
                if (!File.Exists(path)) continue;
                try
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                    removed++;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    LogService.Warn("删除旧的高位覆盖 patch 失败：" + path + "｜" + error.Message);
                }
            }
        }
        return removed;
    }

    private sealed record ParsedReport(string PatchFile, int PatchIndex, IReadOnlyList<string> Files,
        IReadOnlyList<string> AppendPatches, IReadOnlyList<AnimationRow> Animations, double Seconds);
    private static ParsedReport ParseReport(string stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout)) throw new InvalidDataException("动画重烘没有返回结果。");
        var start = stdout.IndexOf('{');
        if (start < 0) throw new InvalidDataException("动画重烘结果不是 JSON：" + stdout.Trim());
        using var document = JsonDocument.Parse(stdout[start..]);
        var root = document.RootElement;
        var status = root.TryGetProperty("status", out var value) ? value.GetString() : null;
        if (status != "complete")
            throw new InvalidDataException(root.TryGetProperty("error", out var error) ? error.GetString() ?? "动画重烘失败。" : "动画重烘失败。");
        var files = root.TryGetProperty("files", out var fileArray) && fileArray.ValueKind == JsonValueKind.Array
            ? fileArray.EnumerateArray().Select(item => item.GetString() ?? string.Empty).Where(name => name.Length > 0).ToArray()
            : [];
        var appendPatches = root.TryGetProperty("appendPatches", out var appendArray) && appendArray.ValueKind == JsonValueKind.Array
            ? appendArray.EnumerateArray().Select(item => item.GetString() ?? string.Empty).Where(name => name.Length > 0).ToArray()
            : [];
        var animations = new List<AnimationRow>();
        if (root.TryGetProperty("animations", out var rows) && rows.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in rows.EnumerateArray())
            {
                animations.Add(new AnimationRow(
                    Text(row, "nativeId"), Text(row, "id"),
                    Number(row, "inputBytes"), Number(row, "outputBytes"),
                    row.TryGetProperty("durationSeconds", out var duration) && duration.TryGetDouble(out var seconds) ? seconds : 0,
                    row.TryGetProperty("additive", out var additive) && additive.ValueKind == JsonValueKind.True,
                    row.TryGetProperty("unchanged", out var unchanged) && unchanged.ValueKind == JsonValueKind.True));
            }
        }
        if (animations.Count == 0) throw new InvalidDataException("动画重烘没有产出任何动画。");
        return new ParsedReport(Text(root, "patch"),
            root.TryGetProperty("patchIndex", out var index) && index.TryGetInt32(out var parsed) ? parsed : 0,
            files, appendPatches, animations,
            root.TryGetProperty("seconds", out var elapsed) && elapsed.TryGetDouble(out var total) ? total : 0);
    }

    private static string Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private static long Number(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : 0;

    private static string ExplainFailure(Hd2ModProcess.Result result)
    {
        var text = string.IsNullOrWhiteSpace(result.Output) ? result.Error : result.Output;
        text = text?.Trim() ?? string.Empty;
        if (!text.StartsWith('{')) return "动画重烘失败：" + (text.Length == 0 ? "未知原因" : text);
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.TryGetProperty("error", out var error))
                return "动画重烘失败：" + (error.GetString() ?? "未知原因");
        }
        catch (JsonException)
        {
        }
        return "动画重烘失败：" + text;
    }
}
