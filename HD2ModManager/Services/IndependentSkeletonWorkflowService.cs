using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using HD2ModCore.Application;
using HD2ModCore.Domain;
using HD2ModCore.Infrastructure;

namespace HD2ModManager.Services;

/// <summary>One explicit model/animation/profile workflow. Nothing is applied to the game here.</summary>
internal static class IndependentSkeletonWorkflowService
{
    internal static readonly string[] CompanionMetadataFiles = ["independent-animation.json", "animation-route-profile.json",
        "single-skeleton.json", "single-config.toml", "standard-input.toml", "build-report.json", "manifest.json"];
    internal sealed record Result(ModNodeId ModelId, ModNodeId AnimationId, bool Rebaked, string StagingRoot, string? BackupDirectory);
    internal sealed record ImportSynchronization(bool HasCompanions, IReadOnlySet<string> SupersededIds);
    internal sealed record CompanionRuntimeSynchronization(bool HasPhysicsRig, int PhysicsAdded, SkeletonR17DeliverySyncService.SyncResult Delivery);

    internal static string? ModelPayload(string directory) => ModNodePayloadLayout.EnumeratePayloadDirectories(directory).Reverse()
        .FirstOrDefault(path => File.Exists(Path.Combine(path, "single-skeleton.json")) && File.Exists(Path.Combine(path, "single-hd2-bind.json")));

    internal static string DirectoryOf(ModLibraryService library, ModNode node)
    {
        var root = Path.GetFullPath(library.ModsRootDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(root, node.RelativePath));
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("模型不在当前受管理库内。");
        return path;
    }

    internal static bool TryResolveModel(ModLibraryService library, ModNode node, out ModNode model)
    {
        model = node;
        try
        {
            var directory = DirectoryOf(library, node);
            if (ModelPayload(directory) is not null) return true;
            var metadata = ReadMetadata(directory);
            if (metadata is null) return false;
            using (metadata)
            {
                var root = metadata.RootElement;
                if (root.TryGetProperty("sourceModelNodeId", out var id) && Guid.TryParse(id.GetString(), out var guid))
                {
                    if (!library.Snapshot.Nodes.TryGetValue(new ModNodeId(guid), out var source)) return false;
                    if (ModelPayload(DirectoryOf(library, source)) is null) return false;
                    model = source; return true;
                }
                if (!root.TryGetProperty("routeModelDirectory", out var route) || string.IsNullOrWhiteSpace(route.GetString())) return false;
                var original = Path.GetFullPath(route.GetString()!);
                var matches = library.Snapshot.Nodes.Values.Where(candidate =>
                    DirectoryOf(library, candidate).Equals(original, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length != 1 || ModelPayload(DirectoryOf(library, matches[0])) is null) return false;
                model = matches[0]; return true;
            }
        }
        catch (Exception error) when (error is IOException or JsonException or ArgumentException or InvalidOperationException) { return false; }
    }

    private static JsonDocument? ReadMetadata(string directory)
    {
        var path = Path.Combine(directory, "independent-animation.json");
        return File.Exists(path) ? JsonDocument.Parse(File.ReadAllText(path)) : null;
    }

    internal static IReadOnlyList<ModNode> FindCompanions(ModLibraryService library, ModNode model)
    {
        var result = new List<ModNode>();
        foreach (var node in library.Snapshot.Nodes.Values)
            if (node.Id != model.Id && TryResolveModel(library, node, out var source) && source.Id == model.Id
                && File.Exists(Path.Combine(DirectoryOf(library, node), "independent-animation.json"))) result.Add(node);
        return result;
    }

    private static ModNode? ChooseCompanion(IReadOnlyList<ModNode> candidates, ProfileService profiles)
    {
        if (candidates.Count <= 1) return candidates.FirstOrDefault();
        var active = candidates.Where(node => profiles.ActiveProfile?.Entries.Any(entry => entry.NodeId == node.Id) == true).ToArray();
        if (active.Length == 1) return active[0];
        throw new InvalidDataException("该模型有多套独立动画配套，请先仅启用一套再更新；不会猜测或删除历史配套。");
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>
    /// 方案 A（同 id 覆盖）声明：没有独立 ID 命名空间与路由 profile。分支构建时本文件会被
    /// manager/_physics-bake-source-20261203/Services 的归档副本整份覆盖，这里保留同名实现，
    /// 只为了让工作区单独编译也成立。
    /// </summary>
    internal static bool IsAvatarOverride(string animationDirectory)
    {
        try
        {
            using var metadata = JsonDocument.Parse(File.ReadAllText(Path.Combine(animationDirectory, "independent-animation.json")));
            return metadata.RootElement.TryGetProperty("avatarOverride", out var flag)
                && flag.ValueKind == JsonValueKind.True;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    internal static bool CanReuse(string modelDirectory, string animationDirectory)
    {
        if (IsAvatarOverride(animationDirectory)) return false;
        try
        {
            var payload = ModelPayload(modelDirectory)!;
            using var marker = JsonDocument.Parse(File.ReadAllText(Path.Combine(payload, "single-skeleton.json")));
            using var metadata = JsonDocument.Parse(File.ReadAllText(Path.Combine(animationDirectory, "independent-animation.json")));
            using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(animationDirectory, "build-report.json")));
            var bind = Hash(Path.Combine(payload, "single-hd2-bind.json"));
            return bind == marker.RootElement.GetProperty("bindSha256").GetString()
                && bind == metadata.RootElement.GetProperty("bindSha256").GetString()
                && Hash(Path.Combine(animationDirectory, "single-config.toml")) == metadata.RootElement.GetProperty("configSha256").GetString()
                && Hash(Path.Combine(payload, "single-config.toml")) == (metadata.RootElement.TryGetProperty("sourceModelConfigSha256", out var sourceConfig)
                    ? sourceConfig.GetString() : marker.RootElement.GetProperty("configSha256").GetString())
                && Hash(NativeSkeletonProjectService.ResolveConfig(modelDirectory)) == report.RootElement.GetProperty("standardConfigSha256").GetString();
        }
        catch (Exception error) when (error is IOException or JsonException or KeyNotFoundException or InvalidOperationException) { return false; }
    }

    internal static Task<Result> UpdateAsync(ModLibraryService library, ProfileService profiles, IModInformationCenter informationCenter,
        ModNode selected, Action<string>? stage, CancellationToken token)
        => UpdateCoreAsync(library, profiles, informationCenter, selected, stage, token, reuseOnly: false);

    private static async Task<Result> UpdateCoreAsync(ModLibraryService library, ProfileService profiles, IModInformationCenter informationCenter,
        ModNode selected, Action<string>? stage, CancellationToken token, bool reuseOnly)
    {
        if (!TryResolveModel(library, selected, out var model)) throw new InvalidDataException("当前节点没有可更新的独立骨架模型或有效来源关联。");
        var modelDirectory = DirectoryOf(library, model);
        var provenancePath = Path.Combine(ModelPayload(modelDirectory)!, "patch-skeleton-conversion.json");
        if (File.Exists(provenancePath))
        {
            using var provenance = JsonDocument.Parse(File.ReadAllText(provenancePath));
            if (!provenance.RootElement.TryGetProperty("skeletonAlignmentPolicy", out var alignment)
                || alignment.GetString() != "helmet-armor-world-positions-native-fingers-r2")
                throw new InvalidDataException("该 Patch 模型仍使用旧骨架基准。请从原 ZIP 按 Helmet_Armor 重新转换成套模型/动画，不能只刷新旧动画或 profile。");
        }
        var candidates = FindCompanions(library, model);
        var companion = selected.Id != model.Id ? selected : ChooseCompanion(candidates, profiles);
        var existing = companion is null ? null : DirectoryOf(library, companion);
        var reuse = existing is not null && CanReuse(modelDirectory, existing);
        if (reuseOnly && !reuse) throw new InvalidDataException("模型缺少匹配配套，或 bind/config 已变化；请先点击“更新独立骨架”，导出不会自动重烘。");
        var staging = Path.Combine(Path.GetTempPath(), "hd2-independent-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var output = Path.Combine(staging, "build");
        string runtime;
        if (reuse)
        {
            stage?.Invoke("复用现有完整动画，按真实模型/换甲层同步登记和 profile");
            runtime = await VpkAnimationBuildService.SynchronizeIndependentProfileAsync(modelDirectory, existing!, output,
                model.Id.Value.ToString("N"), stage, token).ConfigureAwait(false);
        }
        else
        {
            stage?.Invoke("按当前模型真实 bind/config 更新全量独立骨架；完成前不替换旧配套");
            runtime = await VpkAnimationBuildService.BuildSingleAsync(modelDirectory, output,
                (text, _, _, _) => stage?.Invoke(text), token, sourceModelNodeId: model.Id.Value.ToString("N")).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        string? backup = null;
        ModNodeId animationId;
        if (companion is not null)
        {
            // Keep the library node/package identity and user presentation; replace only generated companion files.
            if (File.Exists(Path.Combine(existing!, "manifest.json"))) File.Copy(Path.Combine(existing!, "manifest.json"), Path.Combine(runtime, "manifest.json"), true);
            stage?.Invoke("原子替换独立动画与登记/profile 元数据，保留原节点和备份");
            backup = await library.ReplaceStoredFilesAsync(companion.Id, runtime, token, CompanionMetadataFiles,
                notifyContentChange: false).ConfigureAwait(false);
            animationId = companion.Id;
        }
        else
        {
            var importer = new ImportService(library, informationCenter: informationCenter);
            var ids = await importer.ImportPathAsync(runtime, token, notifyLibraryChanged: false,
                refreshDerivedData: false, allowVpkConversion: false).ConfigureAwait(false);
            if (ids.Count != 1 || !Guid.TryParse(ids[0], out var id)) throw new InvalidDataException("独立骨架入库没有产生唯一配套节点；已生成的工程保留供检查。");
            animationId = new ModNodeId(id);
            await library.RefreshCommittedContentAsync([animationId], notifyContentChange: false,
                cancellationToken: token).ConfigureAwait(false);
        }
        // Physics is source data, not a mandatory Patch sidecar. A model with neither
        // spring nor driver rig still gets its avatar/profile delivery synchronized.
        var animationDirectory = DirectoryOf(library, library.Snapshot.Nodes[animationId]);
        var activeNodeIds = profiles.ActiveProfile?.Entries.Select(entry => entry.NodeId).ToHashSet();
        var runtimeSync = await SynchronizeCompanionRuntimeAsync(library, library.Snapshot.Nodes[animationId], model,
            activeNodeIds, stage, CancellationToken.None).ConfigureAwait(false);
        if (runtimeSync.PhysicsAdded > 0)
            stage?.Invoke($"已同步物理配置到 R17/R15 骨架 Lua（新增 {runtimeSync.PhysicsAdded} 条）。");
        if (runtimeSync.Delivery.Changed > 0)
            stage?.Invoke($"已同步 avatar{(runtimeSync.HasPhysicsRig ? "/物理" : string.Empty)}数据到交付包（R17/R18，{runtimeSync.Delivery.Changed} 个包、{runtimeSync.Delivery.Entries} 项）。");
        // No cancellation after committing: finish the paired profile registration, not a half update.
        await profiles.ReloadFromLibraryAsync(CancellationToken.None).ConfigureAwait(false);
        await profiles.SynchronizeIndependentCompanionAsync(model.Id.Value.ToString("N"), animationId.Value.ToString("N"),
            candidates.Where(node => node.Id != animationId).Select(node => node.Id.Value.ToString("N")).ToArray(),
            addToSelectedIfModelEnabled: !reuseOnly, cancellationToken: CancellationToken.None).ConfigureAwait(false);
        if(!reuseOnly)
            await IndependentTargetMappingService.SynchronizeCurrentAsync(library,model,stage,CancellationToken.None).ConfigureAwait(false);
        stage?.Invoke("独立骨架、登记及 profile 已同步；待你手动应用到游戏");
        return new(model.Id, animationId, !reuse, staging, backup);
    }

    internal static async Task<CompanionRuntimeSynchronization> SynchronizeCompanionRuntimeAsync(
        ModLibraryService library, ModNode animation, ModNode model, IReadOnlySet<ModNodeId>? activeNodeIds,
        Action<string>? stage, CancellationToken token)
    {
        var animationDirectory = DirectoryOf(library, animation);
        var payload = ModelPayload(DirectoryOf(library, model))
            ?? throw new InvalidDataException("独立骨架来源模型缺少真实 bind/config。");
        var spring = Path.Combine(payload, "physbone-rig.bin");
        var driver = Path.Combine(payload, "physbone-driver-rig.bin");
        var hasSpring = File.Exists(spring);
        var hasDriver = File.Exists(driver);
        if (hasSpring != hasDriver)
            throw new InvalidDataException("单骨架模型物理 rig 不完整：spring/driver 必须同时存在或同时缺失。");
        var hasPhysicsRig = hasSpring && hasDriver;
        var physicsAdded = 0;
        if (hasPhysicsRig)
        {
            var physics = await SkeletonPhysicsConfigService.AppendPhysicsAsync(animationDirectory, token).ConfigureAwait(false);
            physicsAdded = physics.Added;
        }
        else
        {
            stage?.Invoke("来源模型没有物理 rig；跳过 physical/physics，仅同步 avatar/profile。");
        }
        var delivery = await SkeletonR17DeliverySyncService.SyncAsync(library, animationDirectory, token,
            activeNodeIds).ConfigureAwait(false);
        return new(hasPhysicsRig, physicsAdded, delivery);
    }

    internal static async Task SynchronizeAfterTargetChangeAsync(ModLibraryService library,ProfileService profiles,
        IModInformationCenter informationCenter,ModNode selected,string targetArchive,Action<string>? stage,CancellationToken token)
    {
        if(!TryResolveModel(library,selected,out var model))return;
        // A target change must never rebake. Changed bind/config is an explicit update action, not a hidden side effect.
        await UpdateCoreAsync(library,profiles,informationCenter,model,stage,token,reuseOnly:true).ConfigureAwait(false);
        await IndependentTargetMappingService.SynchronizeAsync(library,[(model,targetArchive)],stage,CancellationToken.None).ConfigureAwait(false);
    }

    internal static async Task<ImportSynchronization> SynchronizeImportedAsync(ModLibraryService library, ProfileService profiles,
        IReadOnlyList<string> importedIds, CancellationToken token, bool synchronizeRuntime = true)
    {
        var links = new List<(ModNode Animation, ModNode Model)>();
        foreach (var value in importedIds)
            if (Guid.TryParse(value, out var id) && library.Snapshot.Nodes.TryGetValue(new ModNodeId(id), out var node)
                && File.Exists(Path.Combine(DirectoryOf(library, node), "independent-animation.json"))
                && TryResolveModel(library, node, out var model))
            {
                VpkAnimationBuildService.ValidateStoredIndependentCompanion(DirectoryOf(library, node));
                links.Add((node, model));
            }
        if (links.Count == 0) return new(false, new HashSet<string>());
        await profiles.ReloadFromLibraryAsync(token).ConfigureAwait(false);
        var superseded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // A batch can update one model more than once. Keep only its final imported companion enabled.
        var companions = links.GroupBy(link => link.Model.Id).Select(group => group.Last()).ToArray();
        foreach (var (animation, model) in companions)
        {
            var stale = FindCompanions(library, model).Where(node => node.Id != animation.Id).Select(node => node.Id.Value.ToString("N")).ToArray();
            superseded.UnionWith(stale);
            await profiles.SynchronizeIndependentCompanionAsync(model.Id.Value.ToString("N"), animation.Id.Value.ToString("N"), stale,
                cancellationToken: token).ConfigureAwait(false);
        }
        if (!synchronizeRuntime) return new(true, superseded);
        // The model need not be part of this import. A companion imported on its own
        // still owns the model's current wardrobe target and delivery synchronization.
        var targets = new List<(ModNode Model, string TargetArchive)>();
        foreach (var model in companions.Select(link => link.Model).DistinctBy(node => node.Id))
        {
            var wardrobe = await VpkModWardrobeService.ReadAsync(DirectoryOf(library, model), token).ConfigureAwait(false);
            targets.Add((model, wardrobe.TargetArmorArchiveId ?? string.Empty));
        }
        await IndependentTargetMappingService.SynchronizeAsync(library, targets, null, token).ConfigureAwait(false);
        var activeNodeIds = profiles.ActiveProfile?.Entries.Select(entry => entry.NodeId).ToHashSet();
        foreach (var (animation, model) in companions)
            await SynchronizeCompanionRuntimeAsync(library, animation, model, activeNodeIds, null, token).ConfigureAwait(false);
        return new(true, superseded);
    }

    internal static async Task<(string TemporaryPath, string TargetPath)?> ExportCompanionAsync(ModLibraryService library, ProfileService profiles,
        IModInformationCenter informationCenter, ModNodeId nodeId, string modelZip, Action<string>? stage, CancellationToken token)
    {
        if (!library.Snapshot.Nodes.TryGetValue(nodeId, out var selected) || !TryResolveModel(library, selected, out _)) return null;
        var target = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(modelZip))!, Path.GetFileNameWithoutExtension(modelZip) + "-独立骨架.zip");
        if (File.Exists(target)) throw new IOException("配套 ZIP 已存在，请改用新的导出文件名：" + target);
        var result = await UpdateCoreAsync(library, profiles, informationCenter, selected, stage, token, reuseOnly: true).ConfigureAwait(false);
        var directory = DirectoryOf(library, library.Snapshot.Nodes[result.AnimationId]);
        var temp = target + ".partial-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await Task.Run(() =>
        {
            using var zip = ZipFile.Open(temp, ZipArchiveMode.Create);
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                token.ThrowIfCancellationRequested();
                if (!Path.GetFileName(file).StartsWith('.')) zip.CreateEntryFromFile(file, Path.GetFileName(file), CompressionLevel.Fastest);
            }
        }, token).ConfigureAwait(false);
        return (temp, target);
    }
}
