using System.IO;
using HD2ModCore.Domain;
using HD2ModCore.Infrastructure;

namespace HD2ModManager.Services;

/// <summary>
/// 「单骨架动画附加」条目：一个**独立的库成员**，配置页里单独一条，载荷只有被替换的那几个动画。
/// <para>
/// <b>为什么不是基础配套目录里的一个更高序号 patch。</b>那种做法把两种东西塞进了同一个
/// Mod 目录：基础动画是全量烘培的产物，附加动画是这次上传的产物。用户想"撤销附加"时，
/// 只能靠管理器记住哪个文件是附加的；而从库的角度看，附加根本不是基础配套的一部分。
/// 做成独立条目之后，它在配置页里就是一条单独的成员，勾掉即失效、删掉即彻底消失。
/// </para>
/// <para>
/// <b>怎么做到覆盖。</b>部署时同一 archive 里的 patch 序号按配置页顺序连续分配
/// （见 <c>ApplyPlanner</c>），排在后面的成员拿到更大的序号、也就是更晚生效。
/// 所以这个条目必须排在基础配套**之后**——由
/// <see cref="ProfileService.PlaceEntryAfterAsync"/> 保证。
/// </para>
/// </summary>
internal static class SingleAnimationOverlayEntry
{
    /// <summary>找出这个配套已经有的附加条目：先看备注里记的 id，再按显示名兜底。</summary>
    internal static ModNode? Find(ModLibraryService library, string label, string? recordedNodeId)
    {
        if (!string.IsNullOrWhiteSpace(recordedNodeId)
            && Guid.TryParse(recordedNodeId, out var parsed)
            && library.Snapshot.Nodes.TryGetValue(new ModNodeId(parsed), out var recorded))
            return recorded;
        return library.Snapshot.Nodes.Values
            .FirstOrDefault(node => string.Equals(node.Metadata.Name, label, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>给这个附加条目挑一个不撞车的目录名。</summary>
    internal static string ResolveRelativePath(ModLibraryService library, string label)
    {
        var baseName = Sanitize(label);
        var used = library.Snapshot.Nodes.Values
            .Select(node => node.RelativePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidate = baseName;
        var index = 2;
        while (used.Contains(candidate)
            || Directory.Exists(Path.Combine(library.ModsRootDirectory, candidate)))
            candidate = $"{baseName}_{index++}";
        return candidate;
    }

    /// <summary>
    /// 把重烘出来的 patch 写进附加条目的目录，并写上 Mod 自己的设置文件
    /// （名字、备注、持久 id 都以它为准，搬库也不会丢）。
    /// </summary>
    internal static void WritePayload(string directory, string sourceDirectory, IReadOnlyList<string> fileNames,
        ModNodeId nodeId, string label, string? notes)
    {
        Directory.CreateDirectory(directory);
        var keep = new HashSet<string>(fileNames, StringComparer.OrdinalIgnoreCase);
        // 上一轮写下的 patch 名字可能和这一轮不同（换了 archive 或换了序号）；
        // 留在目录里会变成一次多余的部署，所以先清掉不在这一轮名单里的 patch。
        foreach (var path in Directory.EnumerateFiles(directory, "*.patch_*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(path);
            if (keep.Contains(name)) continue;
            TryDeleteFile(path);
        }
        foreach (var name in fileNames)
        {
            var source = Path.Combine(sourceDirectory, name);
            if (!File.Exists(source)) throw new FileNotFoundException("附加条目的 patch 没有产出：" + name, source);
            var target = Path.Combine(directory, name);
            File.Copy(source, target, true);
            File.SetAttributes(target, FileAttributes.Normal);
        }
        var failure = ModSettingsFile.TryWrite(directory, new ModSettingsFile.Document(
            ModSettingsFile.CurrentSchema,
            EnabledMaterialPatches: null,
            Id: nodeId.Value.ToString("N"),
            Name: label,
            Notes: notes));
        if (failure is not null) throw new IOException("附加条目的设置文件写不进去：" + failure);
    }

    /// <summary>把这个附加条目从所有配置页里摘掉，并从库里删掉（含目录）。</summary>
    internal static async Task<bool> RemoveAsync(ModLibraryService library, ProfileService profiles, ModNode node,
        Action<string>? stage, CancellationToken token)
    {
        stage?.Invoke($"撤销附加条目「{node.Metadata.Name}」");
        await profiles.RemoveEntryFromAllProfilesAsync(node.Id.Value.ToString("N"), token).ConfigureAwait(false);
        var deletion = await library.RemoveManyAsync([node.Id.Value.ToString("N")], token).ConfigureAwait(false);
        if (deletion.RemovedNodeIds.Count == 0)
        {
            var detail = deletion.Failures.FirstOrDefault()?.Detail;
            throw new IOException("附加条目没能从库里删除" + (detail is null ? string.Empty : "：" + detail));
        }
        return true;
    }

    /// <summary>附加条目的备注：写清楚它覆盖了谁、覆盖了几个动画。</summary>
    internal static string BuildNotes(string companionName, int animationCount) =>
        $"「{companionName}」的高位覆盖条目：只含 {animationCount} 个被替换的动画，"
        + "排在基础配套之后生效；取消该成员或删除本条目即可撤销。";

    private static string Sanitize(string value)
    {
        var result = value.Trim();
        foreach (var invalid in Path.GetInvalidFileNameChars()) result = result.Replace(invalid, '_');
        return string.IsNullOrWhiteSpace(result) ? "单骨架动画附加" : result;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LogService.Warn("删除旧的附加 patch 失败：" + path + "｜" + error.Message);
        }
    }
}
