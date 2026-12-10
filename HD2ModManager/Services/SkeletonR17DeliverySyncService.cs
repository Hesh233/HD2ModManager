using System.IO;
using System.Text;
using System.Text.Json;
using HD2ModCore.Domain;
using HD2ModCore.Infrastructure;

namespace HD2ModManager.Services;

/// <summary>
/// Sync a single-skeleton animation companion's avatar route profile, machine ids,
/// certified spring/driver rig and native-skeleton variants into the Chef delivery Mod
/// that is already in the managed library.
/// R17 keeps its data inline; R18 stores it in five headerless config resources and is
/// refreshed through <c>sync-r18</c>. Both helpers edit only that Mod's
/// 9ba626afa44a3aa3.patch_0, idempotently, and are dispatched per detected patch.
/// </summary>
internal static class SkeletonR17DeliverySyncService
{
    private const string PatchName = "9ba626afa44a3aa3.patch_0";
    private static readonly byte[] R17AvatarModule = Encoding.ASCII.GetBytes("mods/hd2modmanager/armor_animation_route_r17");
    private static readonly byte[] R17VrdModule = Encoding.ASCII.GetBytes("mods/hd2modmanager/physbone_vrd_r17");
    private static readonly byte[] R17Version = Encoding.ASCII.GetBytes("2.3.21-test.r17-vrd-perf");
    private static readonly byte[] R18AvatarModule = Encoding.ASCII.GetBytes("mods/hd2modmanager/armor_animation_route_r18");
    private static readonly byte[] R18VrdModule = Encoding.ASCII.GetBytes("mods/hd2modmanager/physbone_vrd_r18");
    private static readonly byte[] R18Version = Encoding.ASCII.GetBytes("2.3.21-test.r18-config-split");
    private static readonly SemaphoreSlim SyncGate = new(1, 1);

    internal sealed record SyncResult(int Packages, int Changed, int Entries);

    /// <param name="restrictToNodeIds">
    /// 只刷新这些库节点的交付包；null 表示全库（「切换护甲」后必须全库同步：哪个包都可能被部署）。
    /// 设置页的手动同步用它把范围钉在配置页里的 Mod 上。
    /// </param>
    internal static async Task<SyncResult> SyncAsync(ModLibraryService library, string animationDirectory,
        CancellationToken token, IReadOnlySet<ModNodeId>? activeNodeIds = null,
        IReadOnlySet<ModNodeId>? restrictToNodeIds = null, bool replaceLayouts = false)
    {
        if (!PrimarySkeletonService.IsCompanion(animationDirectory)) return new(0, 0, 0);
        var targets = new List<(ModNodeId Id, string Patch, bool R18, bool Active)>();
        foreach (var node in library.Snapshot.Nodes.Values)
        {
            if (restrictToNodeIds is not null && !restrictToNodeIds.Contains(node.Id)) continue;
            string directory;
            try { directory = IndependentSkeletonWorkflowService.DirectoryOf(library, node); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { continue; }
            var patch = Path.Combine(directory, PatchName);
            if (!File.Exists(patch)) continue;
            var active = activeNodeIds?.Contains(node.Id) == true;
            if (IsR18Patch(patch)) targets.Add((node.Id, patch, true, active));
            else if (IsR17Patch(patch)) targets.Add((node.Id, patch, false, active));
        }
        // The active profile's delivery node is authoritative when duplicate package
        // nodes exist. Still refresh inactive copies so a later profile switch is safe.
        targets = targets.OrderByDescending(row => row.Active).ThenBy(row => row.Patch, StringComparer.OrdinalIgnoreCase).ToList();
        if (targets.Count == 0) return new(0, 0, 0);

        await SyncGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var changed = 0;
            var entries = 0;
            var changedIds = new List<ModNodeId>();
            foreach (var (id, patch, r18, _) in targets)
            {
                var result = await RunJsonAsync([
                    r18 ? "sync-r18" : "sync-r17",
                    "--animation-dir", animationDirectory,
                    "--target-patch", patch,
                    "--apply",
                    .. (replaceLayouts ? new[] { "--replace-layouts" } : Array.Empty<string>())
                ], r18 ? "同步 R18 交付包配置" : "同步 R17 交付包", token).ConfigureAwait(false);
                using var json = JsonDocument.Parse(result);
                var root = json.RootElement;
                if (!root.TryGetProperty("changed", out var flag) || !flag.GetBoolean()) continue;
                changed++;
                if (root.TryGetProperty("changeCount", out var count)) entries += count.GetInt32();
                changedIds.Add(id);
            }
            foreach (var id in changedIds.Distinct())
                await library.RefreshCommittedContentAsync([id], notifyContentChange: false, cancellationToken: token).ConfigureAwait(false);
            return new(targets.Count, changed, entries);
        }
        finally
        {
            SyncGate.Release();
        }
    }

    private static bool IsR17Patch(string patch)
    {
        try
        {
            var raw = File.ReadAllBytes(patch);
            return Contains(raw, R17AvatarModule) && Contains(raw, R17VrdModule) && Contains(raw, R17Version);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool IsR18Patch(string patch)
    {
        try
        {
            var raw = File.ReadAllBytes(patch);
            return Contains(raw, R18AvatarModule) && Contains(raw, R18VrdModule) && Contains(raw, R18Version);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool Contains(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length) return false;
        for (var i = 0; i <= haystack.Length - needle.Length; i++)
        {
            var matched = true;
            for (var j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] == needle[j]) continue;
                matched = false;
                break;
            }
            if (matched) return true;
        }
        return false;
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
