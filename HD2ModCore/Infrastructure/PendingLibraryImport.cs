using System.Security.Cryptography;
using System.Text.Json;
using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure;

/// <summary>Tracks newly created library directories until their entire import is complete.</summary>
public sealed class PendingLibraryImport : IDisposable
{
    private const string JournalFileName = "pending.json";
    internal const string AttemptFileName = ".hd2modmanager-import-attempt";
    private const string LegacyReceiptFileName = "interrupted-studio-import.json";
    private const int Version = 1;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly FileStream _lease;
    private readonly string _batch;
    private readonly string _library;
    private readonly List<TrackedDirectory> _directories = [];
    private bool _completed;

    private PendingLibraryImport(string library, string batch, FileStream lease)
        => (_library, _batch, _lease) = (library, batch, lease);

    public static PendingLibraryImport Begin(StoragePaths paths)
    {
        var root = RecoveryRoot(paths);
        var lease = AcquireLease(root);
        // The journal is created lazily: no destination can have been published if it is absent.
        return new PendingLibraryImport(paths.ModsDirectory, Path.Combine(root, "pending", Guid.NewGuid().ToString("N")), lease);
    }

    internal string Stage(ModNodeId nodeId, string relativePath)
    {
        ObjectDisposedException.ThrowIf(_lease.SafeFileHandle.IsClosed, this);
        if (!IsFlatLibraryDirectory(relativePath))
            throw new InvalidDataException($"不能安全地导入到库目录「{relativePath}」。");
        _directories.Add(new(nodeId.Value, relativePath));
        EnsurePlainDirectory(Path.GetDirectoryName(_batch)!);
        EnsurePlainDirectory(_batch);
        WriteJournal(_batch, _directories);
        // Until the copy and stable ID are ready, the folder is not a discoverable Mod.
        return Directory.CreateDirectory(Path.Combine(_batch, "stage-" + nodeId.Value.ToString("N"))).FullName;
    }

    internal void Publish(string stage, ModNode node)
    {
        var existing = ModSettingsFile.TryRead(stage);
        var settingsFile = Path.Combine(stage, ModSettingsFile.FileName);
        // The importer copies (never hard-links) these settings before replacing the persisted ID.
        if (File.Exists(settingsFile)) File.SetAttributes(settingsFile, File.GetAttributes(settingsFile) & ~FileAttributes.ReadOnly);
        if (ModSettingsFile.TryWrite(stage, new(ModSettingsFile.CurrentSchema, existing?.EnabledMaterialPatches,
            node.Id.Value.ToString("N"), existing?.Name ?? node.Metadata.Name, existing?.Notes ?? node.Metadata.Notes)) is { } error)
            throw new IOException($"未能为「{node.Metadata.Name}」写入导入身份：{error}");
        // An exported stable ID and familiar directory may be reused by a later retry.
        // The attempt id distinguishes that new Mod from this exact publication.
        File.WriteAllText(Path.Combine(stage, AttemptFileName), Path.GetFileName(_batch));
        // Same volume, no overwrite. Even a crash before library.json is saved leaves the exact ID on disk.
        Directory.Move(stage, Path.Combine(_library, node.RelativePath));
    }

    public void Complete()
    {
        if (_directories.Count == 0) return;
        if (Directory.EnumerateDirectories(_batch).Any())
            throw new InvalidOperationException("仍有未入库的暂存目录，不能完成导入。");
        File.Delete(Path.Combine(_batch, JournalFileName)); // Commit point, after every required payload is stored.
        _completed = true;
        foreach (var entry in _directories)
        {
            try
            {
                var directory = Path.Combine(_library, entry.RelativePath);
                if (PlainDirectoryExists(directory) && VerifyIdentity(directory, entry, Path.GetFileName(_batch)))
                    File.Delete(Path.Combine(directory, AttemptFileName));
            }
            // Stale attempt stamps are inert after commit.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
        try { Directory.Delete(_batch); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// 正常走完 using 时释放。**没走 Complete 就是这批导入失败了**：进程还活着，
    /// 说明不是崩溃，留下 pending.json 只会让下次启动多报一条"未完成导入的恢复记录"，
    /// 或者在用户删掉 Mod 之后继续指着一个不存在的目录。这里只删本批次的暂存目录，
    /// 库目录一个都不碰——回滚与删除由调用方自己负责。
    /// </summary>
    public void Dispose()
    {
        if (!_completed) DiscardBatch();
        _lease.Dispose();
    }

    private void DiscardBatch()
    {
        try
        {
            if (!Directory.Exists(_batch)) return;
            foreach (var stage in Directory.EnumerateDirectories(_batch))
            {
                // 暂存副本（未发布）可以丢；Symlink/只读目录一律跳过，安全优先。
                var attributes = File.GetAttributes(stage);
                if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                Directory.Delete(stage, recursive: true);
            }
            Directory.Delete(_batch, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
        }
    }

    public sealed record RecoveryResult(int IsolatedCount, IReadOnlyList<string> Backups, IReadOnlyList<string> Warnings,
        int PrunedBatches = 0, int ArchivedOrphans = 0);

    public static async Task<RecoveryResult> RecoverAsync(StoragePaths paths, CancellationToken token = default)
    {
        var root = RecoveryRoot(paths);
        using var lease = await AcquireRecoveryLeaseAsync(root, token).ConfigureAwait(false);
        var pending = Path.Combine(root, "pending");
        var quarantine = Path.Combine(root, "quarantine");
        var warnings = new List<string>();
        var backups = new List<string>();
        var isolatedCount = 0;
        await RegisterLegacyReceiptAsync(paths, pending, quarantine, token).ConfigureAwait(false);
        EnsurePlainDirectory(quarantine);

        var store = new JsonModLibraryStore(paths, allowLegacyMigration: false);
        var snapshot = await store.LoadForImportRecoveryAsync(token).ConfigureAwait(false);
        // The ordinary LoadOrCreate path treats a missing index as a brand-new library.
        // Materialize its index without allowing that path to overwrite existing Profiles.
        if (!File.Exists(paths.LibraryPath)) await store.SaveNodesOnlyAsync(snapshot, token).ConfigureAwait(false);

        // 恢复处理必须排在清扫之前：崩溃窗口里"目录已发布、library.json 还没写"的 Mod
        // 在这里没有索引记录，若先扫孤儿就会被搬走。等它按 journal 归位之后再谈残留。
        var batches = Array.Empty<string>();
        if (PlainDirectoryExists(pending))
            batches = Directory.EnumerateDirectories(pending)
                .Where(path => Guid.TryParseExact(Path.GetFileName(path), "N", out _)
                    && PlainDirectoryExists(path) && File.Exists(Path.Combine(path, JournalFileName)))
                .ToArray();
        foreach (var batch in batches)
        {
            token.ThrowIfCancellationRequested();
            var journal = await ReadAsync<ImportJournal>(Path.Combine(batch, JournalFileName), token).ConfigureAwait(false);
            if (journal.Version != Version || journal.Directories is not { Count: > 0 }
                || journal.Directories.Any(entry => !Valid(entry))
                || journal.Directories.Select(entry => entry.NodeId).Distinct().Count() != journal.Directories.Count
                || journal.Directories.Select(entry => entry.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != journal.Directories.Count)
                throw new InvalidDataException($"未完成导入的记录无效，未隔离其中的 Mod：{batch}");
            var ids = journal.Directories.Select(entry => new ModNodeId(entry.NodeId)).ToHashSet();
            var names = journal.Directories.Select(entry => entry.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var isolatedRoot = Path.Combine(batch, "isolated");
            var backup = Path.Combine(quarantine, Path.GetFileName(batch));
            var warningsBefore = warnings.Count;
            var keepEvidence = false;
            if (HasReferences(paths, snapshot, ids, names, token))
            {
                // A saved Profile or external relationship makes the entire batch off-limits.
                warnings.Add($"保留存在配置或配套引用的导入：{string.Join("、", names)}。");
            }
            else if (!journal.Directories.All(entry => CanIsolate(paths, snapshot, isolatedRoot, entry, Path.GetFileName(batch))))
            {
                warnings.Add($"保留身份或来源不再匹配的导入：{string.Join("、", names)}。");
            }
            else
            {
                EnsurePlainDirectory(isolatedRoot);
                foreach (var entry in journal.Directories)
                {
                    token.ThrowIfCancellationRequested();
                    var directory = Path.Combine(paths.ModsDirectory, entry.RelativePath);
                    var isolated = Path.Combine(isolatedRoot, entry.RelativePath);
                    if (PlainDirectoryExists(directory)) Directory.Move(directory, isolated);
                    if (PlainDirectoryExists(isolated)) isolatedCount++;
                }
                // Keep the journal until the index has caught up with the moves. Restart can resume mid-recovery.
                if (snapshot.Nodes.Keys.Any(ids.Contains))
                {
                    snapshot = snapshot with
                    {
                        Nodes = snapshot.Nodes.Where(pair => !ids.Contains(pair.Key)).ToDictionary(),
                        SavedUtc = DateTimeOffset.UtcNow,
                    };
                    await store.SaveNodesOnlyAsync(snapshot, token).ConfigureAwait(false);
                }
                keepEvidence = Directory.Exists(isolatedRoot) && Directory.EnumerateFileSystemEntries(isolatedRoot).Any();
            }
            // 目标目录早已不存在（用户删了 Mod 又重导）：批次只剩一份空记录，搬进 quarantine
            // 只会越堆越多，什么也恢复不了——直接清掉。
            if (keepEvidence || warnings.Count > warningsBefore)
            {
                Directory.Move(batch, backup);
                backups.Add(backup);
            }
            else
            {
                try { Directory.Delete(batch, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        PruneEmptyBatches(pending);
        // 库页/配置页看不见的残留：磁盘上有、索引里没有的目录，以及已经回滚且无人引用的隔离批次。
        // 这两类东西任何一页都不显示，用户只能看到"删了还会回来"，所以每次启动清一遍。
        // 先判死批次（此时库目录还是原样），再归档无索引目录：反过来会把批次里
        // 还在磁盘上的目录先搬走，导致下一句判"目录不存在"而误删记录。
        var prunedBatches = SweepQuarantine(paths, snapshot, quarantine, warnings);
        var archivedOrphans = SweepOrphanDirectories(paths, snapshot, quarantine, warnings);
        return new(isolatedCount, backups, warnings, prunedBatches, archivedOrphans);
    }

    /// <summary>
    /// 把库目录里「索引不认识、库页与配置页都不显示」的目录归档到
    /// <c>quarantine\orphans\&lt;时间戳&gt;\</c>。
    /// <para>
    /// 只搬普通目录：<c>.hd2modmanager</c>、<c>.runtime</c> 这类以点开头的管理目录一律跳过。
    /// 用搬而不是删——用户手工放进来、还没导入的包能原样拿回来；路径写进启动日志。
    /// </para>
    /// </summary>
    private static int SweepOrphanDirectories(StoragePaths paths, LibrarySnapshot snapshot, string quarantine, List<string> warnings)
    {
        var known = snapshot.Nodes.Values.Select(node => node.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var root = Path.Combine(quarantine, "orphans");
        var moved = 0;
        foreach (var directory in Directory.EnumerateDirectories(paths.ModsDirectory))
        {
            var name = Path.GetFileName(directory);
            if (name.StartsWith('.')) continue;
            if (known.Contains(name)) continue;
            try
            {
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
                var target = Path.Combine(root, DateTime.Now.ToString("yyyyMMdd-HHmmss"), name);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                Directory.Move(directory, target);
                moved++;
                warnings.Add($"库目录里没有索引记录的「{name}」已归档到隔离区：{target}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                warnings.Add($"无法归档无索引的库目录「{name}」：{ex.Message}");
            }
        }
        return moved;
    }

    /// <summary>
    /// 清掉已经不可能恢复的隔离批次：它记录的 Mod 既不在索引里、磁盘上不存在、配置里也没引用。
    /// <para>
    /// 这类批次是「导入失败 → 已回滚 → 用户再删一次」的产物，留在 <c>quarantine</c> 里
    /// 只占空间，而且界面完全不显示。仍被引用、或 isolated 里还有载荷的批次一律保留。
    /// </para>
    /// </summary>
    private static int SweepQuarantine(StoragePaths paths, LibrarySnapshot snapshot, string quarantine, List<string> warnings)
    {
        var pruned = 0;
        foreach (var batch in Directory.EnumerateDirectories(quarantine))
        {
            if (string.Equals(Path.GetFileName(batch), "orphans", StringComparison.OrdinalIgnoreCase)) continue;
            var journalPath = Path.Combine(batch, JournalFileName);
            if (!File.Exists(journalPath)) continue;
            ImportJournal? journal;
            try
            {
                using var stream = File.OpenRead(journalPath);
                journal = JsonSerializer.Deserialize<ImportJournal>(stream, Json);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                continue; // 读不懂的记录保持原样，人工处理。
            }
            if (journal?.Directories is not { Count: > 0 } entries) continue;
            var ids = entries.Select(entry => new ModNodeId(entry.NodeId)).ToHashSet();
            if (snapshot.Profiles.SelectMany(profile => profile.Entries).Any(entry => ids.Contains(entry.NodeId))) continue;
            if (snapshot.Nodes.Keys.Any(ids.Contains)) continue;
            bool onDisk;
            try { onDisk = entries.Any(entry => PlainDirectoryExists(Path.Combine(paths.ModsDirectory, entry.RelativePath))); }
            catch (InvalidDataException) { continue; }
            if (onDisk) continue;
            try
            {
                Directory.Delete(batch, recursive: true);
                pruned++;
                warnings.Add($"清理已回滚且无引用的导入残留：{Path.GetFileName(batch)}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        return pruned;
    }

    /// <summary>
    /// 清掉 pending 下已经没有 journal 的空批次目录。
    /// <para>
    /// <see cref="Complete"/> 删完 journal 再删目录，第二步失败（文件句柄晚释放）就会留下
    /// 一个永不消失的空目录；旧版本的 <c>Dispose</c> 更会在失败导入后留下完整批次。
    /// 两者都会被下次启动列进"未完成导入"，但什么也恢复不了。
    /// </para>
    /// </summary>
    private static void PruneEmptyBatches(string pending)
    {
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(pending))
            {
                if (File.Exists(Path.Combine(directory, JournalFileName))) continue;
                if (Directory.EnumerateFileSystemEntries(directory).Any()) continue;
                Directory.Delete(directory);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
        }
    }

    private static bool HasReferences(StoragePaths paths, LibrarySnapshot snapshot, HashSet<ModNodeId> ids,
        HashSet<string> names, CancellationToken token)
    {
        if (snapshot.Profiles.SelectMany(profile => profile.Entries).Any(entry => ids.Contains(entry.NodeId))) return true;
        bool ReferencesId(string? value) => Guid.TryParse(value, out var parsed) && ids.Contains(new ModNodeId(parsed));
        if (snapshot.Nodes.Values.Any(node => !ids.Contains(node.Id) && (node.Children.Any(ids.Contains)
            || node.Metadata.HostModGuids?.Any(ReferencesId) == true))) return true;

        // A companion may be present on disk even if the previous library snapshot did not see it yet.
        var candidatePaths = names.Select(name => Path.GetFullPath(Path.Combine(paths.ModsDirectory, name)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in Directory.EnumerateDirectories(paths.ModsDirectory))
        {
            token.ThrowIfCancellationRequested();
            if (names.Contains(Path.GetFileName(directory))) continue;
            var metadata = Path.Combine(directory, "independent-animation.json");
            var relation = Path.Combine(directory, ModNodeStorageProtocol.OptionRelationFileName);
            try
            {
                if (File.Exists(metadata))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(metadata));
                    if (doc.RootElement.TryGetProperty("sourceModelNodeId", out var id)
                        && id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out var parsed))
                    {
                        if (ids.Contains(new ModNodeId(parsed))) return true;
                    }
                    else if (doc.RootElement.TryGetProperty("routeModelDirectory", out var route)
                        && route.GetString() is { Length: > 0 } path && candidatePaths.Contains(Path.GetFullPath(path))) return true;
                }
                if (File.Exists(relation))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(relation));
                    if (doc.RootElement.TryGetProperty("hostModGuids", out var hosts) && hosts.ValueKind != JsonValueKind.Null
                        && hosts.EnumerateArray().Any(host => ReferencesId(host.GetString()))) return true;
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                return true; // Unreadable companion metadata must not be treated as proof of no references.
            }
        }
        return false;
    }

    private static bool CanIsolate(StoragePaths paths, LibrarySnapshot snapshot, string isolatedRoot, TrackedDirectory entry, string attempt)
    {
        var id = new ModNodeId(entry.NodeId);
        var indexed = snapshot.Nodes.TryGetValue(id, out var node);
        if (indexed && !string.Equals(node!.RelativePath, entry.RelativePath, StringComparison.OrdinalIgnoreCase)) return false;
        if (snapshot.Nodes.Values.Any(other => other.Id != id &&
            string.Equals(other.RelativePath, entry.RelativePath, StringComparison.OrdinalIgnoreCase))) return false;
        var directory = Path.Combine(paths.ModsDirectory, entry.RelativePath);
        var isolated = Path.Combine(isolatedRoot, entry.RelativePath);
        if (PlainDirectoryExists(isolatedRoot) && PlainDirectoryExists(isolated))
            return !PlainDirectoryExists(directory) && VerifyIdentity(isolated, entry, attempt);
        if (PlainDirectoryExists(directory))
            return VerifyIdentity(directory, entry, attempt);
        // The writer may have stopped before publishing or already rolled back this directory.
        return entry.StudioReportSha256 is null || !indexed;
    }

    private static bool VerifyIdentity(string directory, TrackedDirectory entry, string attempt)
    {
        if (!Guid.TryParse(ModSettingsFile.TryRead(directory)?.Id, out var id) || id != entry.NodeId) return false;
        if (entry.StudioReportSha256 is null)
        {
            var stamp = new FileInfo(Path.Combine(directory, AttemptFileName));
            return stamp.Exists && stamp.Length == attempt.Length && File.ReadAllText(stamp.FullName) == attempt;
        }
        var report = Path.Combine(directory, "patch-skeleton-import.json");
        if (!File.Exists(report)) return false;
        using var stream = File.OpenRead(report);
        return string.Equals(Convert.ToHexString(SHA256.HashData(stream)), entry.StudioReportSha256, StringComparison.OrdinalIgnoreCase);
    }

    // Optional migration for a specifically audited pre-journal import. Never infer this from a missing Profile entry.
    private static async Task RegisterLegacyReceiptAsync(StoragePaths paths, string pending, string quarantine, CancellationToken token)
    {
        var file = Path.Combine(paths.DataDirectory, LegacyReceiptFileName);
        if (!File.Exists(file)) return;
        var receipt = await ReadAsync<LegacyReceipt>(file, token).ConfigureAwait(false);
        if (!string.Equals(receipt.LibraryRoot, paths.ModsDirectory, StringComparison.OrdinalIgnoreCase)) return;
        var entry = receipt.Directory;
        if (receipt.Version != Version || !Valid(entry) || entry.StudioReportSha256 is null)
            throw new InvalidDataException($"旧版导入恢复凭据无效：{file}");
        var batch = Path.Combine(pending, entry.NodeId.ToString("N"));
        if (Directory.Exists(Path.Combine(quarantine, Path.GetFileName(batch))) || File.Exists(Path.Combine(batch, JournalFileName))) return;
        EnsurePlainDirectory(pending);
        EnsurePlainDirectory(batch);
        WriteJournal(batch, [entry]);
    }

    private static bool Valid(TrackedDirectory? entry) => entry is not null && entry.NodeId != Guid.Empty && IsFlatLibraryDirectory(entry.RelativePath)
        && (entry.StudioReportSha256 is null || (entry.StudioReportSha256.Length == 64 && entry.StudioReportSha256.All(Uri.IsHexDigit)));
    private static bool IsFlatLibraryDirectory(string? name) => !string.IsNullOrWhiteSpace(name)
        && name == name.Trim().TrimEnd('.') && !name.StartsWith(".hd2modmanager", StringComparison.OrdinalIgnoreCase)
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && Path.GetFileName(name) == name;

    private static string RecoveryRoot(StoragePaths paths)
    {
        var managed = Path.Combine(paths.ModsDirectory, ".hd2modmanager");
        EnsurePlainDirectory(managed);
        var root = Path.Combine(managed, "import-recovery");
        EnsurePlainDirectory(root);
        return root;
    }

    private static FileStream AcquireLease(string root)
    {
        try { return new FileStream(Path.Combine(root, "writer.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) when (IsSharingViolation(error)) { throw new IOException("模组库正在导入或恢复中；请关闭使用同一库的其它管理器后重试。", error); }
    }

    private static async Task<FileStream> AcquireRecoveryLeaseAsync(string root, CancellationToken token)
    {
        // A Windows process can signal exit before teardown releases all of its file handles.
        // Allow an immediate relaunch, but never proceed while another writer still has the lease.
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { return AcquireLease(root); }
            catch (IOException ex) when (attempt < 10 && ex.InnerException is IOException share && IsSharingViolation(share))
            {
                await Task.Delay(100, token).ConfigureAwait(false);
            }
        }
    }

    private static bool IsSharingViolation(IOException error) => (error.HResult & 0xffff) is 32 or 33;

    private static bool PlainDirectoryExists(string path)
    {
        FileAttributes attrs;
        try { attrs = File.GetAttributes(path); }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != FileAttributes.Directory)
            throw new InvalidDataException($"导入恢复需要库内普通目录，未移动：{path}");
        return true;
    }

    private static void EnsurePlainDirectory(string path)
    {
        if (!PlainDirectoryExists(path)) Directory.CreateDirectory(path);
    }

    private static void WriteJournal(string directory, IReadOnlyList<TrackedDirectory> entries)
    {
        var path = Path.Combine(directory, JournalFileName);
        // The exclusive writer can overwrite its own abandoned .tmp, never the previous journal in place.
        using (var file = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, new ImportJournal(Version, entries), Json);
            file.Flush(flushToDisk: true);
        }
        File.Move(path + ".tmp", path, overwrite: true);
    }

    private static async Task<T> ReadAsync<T>(string file, CancellationToken token) where T : class
    {
        using var stream = File.OpenRead(file);
        return await JsonSerializer.DeserializeAsync<T>(stream, Json, token).ConfigureAwait(false)
            ?? throw new InvalidDataException($"导入恢复记录为空：{file}");
    }

    private sealed record TrackedDirectory(Guid NodeId, string RelativePath, string? StudioReportSha256 = null);
    private sealed record ImportJournal(int Version, IReadOnlyList<TrackedDirectory> Directories);
    private sealed record LegacyReceipt(int Version, string LibraryRoot, TrackedDirectory Directory);
}
