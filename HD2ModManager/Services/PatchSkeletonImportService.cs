using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using HD2ModAdaptation.PatchReconstruction.UnitMesh;
using HD2ModCore.Domain;
using HD2ModCore.Infrastructure;
using HD2ModManager.ViewModels;
using PatchTocEntry = HD2ModAdaptation.PatchReconstruction.PatchTocEntry;
using PatchTocScanner = HD2ModAdaptation.PatchReconstruction.PatchTocScanner;

namespace HD2ModManager.Services;

internal sealed record PatchSkeletonImportBatch(IReadOnlyList<VpkProducedPackage> Packages,
    IReadOnlyList<PatchSkeletonModelBuildResult> Models);

/// <summary>ZIP/Patch front end. The committed model, target-armor application and animation package use the existing single route.</summary>
internal static class PatchSkeletonImportService
{
    internal static async Task<PatchSkeletonImportBatch> ConvertAsync(PatchSkeletonZipSource source,
        StoragePaths paths,Action<string>? onStage,CancellationToken token,
        Func<string,CancellationToken,Task<VpkModelDecision?>>? requestDecision=null,
        Func<string,CancellationToken,Task>? prepareSingleModel=null,
        GameDataAuthoritySnapshot? authority=null)
    {
        var interactive = requestDecision is null;
        prepareSingleModel ??= VpkAnimationBuildService.PrepareSingleModelAsync;
        var decisions=new Dictionary<PatchSkeletonZipGroup,VpkModelDecision>();
        var zipHash = new Lazy<string>(() => Hash(source.ZipPath));
        // Read recovery provenance at most once, and only for a single-skeleton Studio import.
        // All ownership checks still run on the selected batch before any model is prepared.
        var studioLibrary = new Lazy<Task<StudioLibraryState>>(() => ReadStudioLibraryAsync(source, paths, zipHash.Value, token));

        async Task<VpkOfflineBlinkPrompt.Choice?> ChooseStudioBlinkAsync(PatchSkeletonZipGroup group, double scale, CancellationToken ct)
        {
            var library = await studioLibrary.Value.ConfigureAwait(false);
            if (library.FindRecovery(group) is not null) return new(null);
            var probe = await StudioOfflineBlinkInput.FindAsync(group, source.ZipPath, scale, ct).ConfigureAwait(false);
            if (probe.NeedsSource)
            {
                var original = await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    var dialog = new OpenFileDialog { Title = "选择与 ZIP 匹配的原始 VPK（识别旧版眨眼通道）",
                        Filter = "Source VPK (*.vpk)|*.vpk", CheckFileExists = true, InitialDirectory = Path.GetDirectoryName(source.ZipPath) ?? string.Empty };
                    return dialog.ShowDialog() == true ? dialog.FileName : null;
                });
                ct.ThrowIfCancellationRequested();
                if (original is not null)
                    probe = await StudioOfflineBlinkInput.FindAsync(group, source.ZipPath, scale, ct, original).ConfigureAwait(false);
            }
            if (probe.Input is not { } input)
                return await VpkOfflineBlinkPrompt.ShowBindingUnsupportedAsync(group.Name, scale,
                    probe.Error!, ct).ConfigureAwait(false);
            var options = new VpkOfflineBlinkOptions(zipHash.Value, VpkOfflineBlinkOptions.DefaultInterval, HeadMergeIntoBody: false)
                { StudioInput = input };
            return await VpkOfflineBlinkPrompt.ShowStudioAsync(group.Name, options, ct).ConfigureAwait(false);
        }

        // Collect the WHOLE batch first. Cancel at any question means no conversion, no import, no fallback.
        foreach(var group in source.Groups.Where(g=>g.Scan.RequiresDecision))
        {
            token.ThrowIfCancellationRequested();
            // 倍率视界：Patch 路线在扫描阶段已有真实顶点，直接交给弹窗，开关关闭时不读取。
            using var scaleVision = ScaleVisionContext.Set(new ScaleVisionRequest(
                group.Name, ct => ScalePreviewLoader.FromPatchGroupAsync(group, ct)));
            var decision=await (requestDecision is not null ? requestDecision(group.Name,token)
                : PatchSkeletonDecisionPrompt.ShowAsync(group.Name,token,
                    (model,cancellation)=>VpkTargetArmorPrompt.RequestAsync(model,paths,cancellation),
                    chooseBlink: group.IsPhysBoneStudioExport && StudioOfflineBlinkInput.HasSidecar(group)
                        ? (scale, ct) => ChooseStudioBlinkAsync(group, scale, ct) : null)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if(decision is null) return new([],[]);
            if(!decision.BuildsSkeletonPackage && !decision.GenerateAnimation)
            {
                decisions.Add(group,VpkModelDecision.ForImportRoute(VpkImportRoute.OriginalFormat,1.0));
                continue;
            }
            if(!decision.BuildsSkeletonPackage || !decision.GenerateAnimation)
                throw new InvalidOperationException("Patch 护甲转换必须走单骨架配套，或明确选择原样导入。");
            if(!VpkModelScalePolicy.IsValid(decision.ModelScale)) throw new InvalidDataException("模型大小倍率必须大于 0 且不超过 10。");
            AnimationThreadCount.Validate(decision.AnimationThreads);decisions.Add(group,decision);
        }
        // All "No": pass the original ZIP exactly once to the normal importer, preserving its tree/metadata.
        // Do this before looking up game data or allocating converted model packages.
        if(decisions.Values.All(d=>!d.BuildsSkeletonPackage))
            return new([new(source.ZipPath,"original:"+Path.GetFileNameWithoutExtension(source.ZipPath),IsModel:false)],[]);
        var gameData=SettingsService.GetGameDataFolder();
        if(string.IsNullOrWhiteSpace(gameData) || !Directory.Exists(gameData))
            throw new InvalidDataException("请先设置正确的游戏 data 目录，再转换 Patch 护甲骨架。");
        authority ??= await ArmorAuthorityIndexReader.TryReadAsync(paths,token).ConfigureAwait(false);
        if (authority is null || !authority.Kits.Any(kit => kit.Pieces.Count != 0))
            throw new InvalidDataException("索引库里没有装备权威表：请先在设置页重建游戏资产索引，再转换；仍可原样导入。");
        var studioGroups = decisions.Where(d => d.Value.BuildsSkeletonPackage && d.Key.IsPhysBoneStudioExport)
            .Select(d => d.Key).ToArray();
        var zipSha = zipHash.Value;
        var recovery = new Dictionary<PatchSkeletonZipGroup, StudioModelRecovery>();
        if (studioGroups.Length != 0)
        {
            var state = await studioLibrary.Value.ConfigureAwait(false);
            foreach (var group in studioGroups)
                if (state.FindRecovery(group) is { } existing) recovery.Add(group, existing);
            await VerifyStudioUnitOwnershipAsync(source, paths, gameData, studioGroups, state.Snapshot, recovery, token).ConfigureAwait(false);
        }
        // Interactive choices already carry a validated input. Headless callers must opt in and
        // cannot supply a different sidecar or ZIP SHA. The chosen head route is validated when compiling and baking.
        // Recovery never bakes blink.
        if (!interactive)
        {
            foreach (var group in studioGroups.Where(group => !recovery.ContainsKey(group)))
            {
                var decision = decisions[group];
                if (decision.OfflineBlink is not { } requested) continue;
                if (!string.Equals(requested.SourceSha256, zipSha, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("形态键眨眼请求与本次 ZIP 不匹配。");
                var probe = await StudioOfflineBlinkInput.FindAsync(group, source.ZipPath, decision.ModelScale,
                    token, requested.StudioInput?.SourceVpkPath).ConfigureAwait(false);
                var input = probe.Input ?? throw new InvalidDataException(probe.Error);
                if (requested.StudioInput is { } selected && input != selected)
                    throw new InvalidDataException("Studio 眨眼载荷已变更，请重新导入。");
                decisions[group] = decision with { OfflineBlink = new VpkOfflineBlinkOptions(zipSha,
                    VpkOfflineBlinkOptions.ParseInterval(requested.Interval), requested.HeadMergeIntoBody) { StudioInput = input } };
            }
        }
        var uniformRootScale=SettingsService.GetPatchSkeletonUniformRootScale();
        var packages=new List<VpkProducedPackage>();var models=new List<PatchSkeletonModelBuildResult>();
        var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var group in source.Groups)
        {
            token.ThrowIfCancellationRequested();
            if(!group.Scan.RequiresDecision || !decisions[group].BuildsSkeletonPackage)
            {
                // Copy only this payload layer. Importing the extraction root would also re-import converted children.
                var ordinary=Path.Combine(source.StagingRoot,"ordinary",Unique(group.Name,used));
                Directory.CreateDirectory(ordinary);
                foreach(var file in Directory.EnumerateFiles(group.Directory)) File.Copy(file,Path.Combine(ordinary,Path.GetFileName(file)));
                if (group.BundledConfigPath is { } inherited && !File.Exists(Path.Combine(ordinary, "config.toml")))
                    File.Copy(inherited, Path.Combine(ordinary, "config.toml"));
                packages.Add(new(ordinary,"ordinary:"+group.Name,IsModel:false));continue;
            }
            var decision=decisions[group];
            var standard=group.BundledConfigPath ?? NativeSkeletonProjectService.ResolveConfig(group.Directory);
            var configSha=Hash(standard);
            if (recovery.TryGetValue(group, out var existing))
            {
                var existingDirectory = Path.Combine(paths.ModsDirectory, existing.Node.RelativePath);
                await VerifyRecoveryPayloadAsync(group, existing, existingDirectory, decision.ModelScale, configSha, token)
                    .ConfigureAwait(false);
                onStage?.Invoke($"继续导入已有模型「{existing.Node.Metadata.Name}」；保留模型，检查骨架动画配套。");
                packages.Add(new(existingDirectory, group.Name, IsModel: true, NativeModelDirectory: existingDirectory,
                    WantsNativeAnimation: true, SingleHd2Skeleton: true, AnimationThreads: decision.AnimationThreads)
                    { ExistingStudioModelId = existing.Node.Id, TargetArmor = decision.TargetArmor });
                continue;
            }
            // Direct/headless callers may have prepared the ZIP before an authority snapshot was
            // available. Re-scan once now so even those callers classify by the actual Unit key.
            var scan=group.IsPhysBoneStudioExport || group.Scan.IdentityIndex.HasAuthoritySnapshot
                ? group.Scan
                : await PatchArmorModelScanner.ScanAsync(group.Scan.PatchPaths,token,authority).ConfigureAwait(false);
            if(!group.IsPhysBoneStudioExport && (!scan.HasArmorModel || scan.UnresolvedUnits.Count != 0))
                throw new InvalidDataException(
                    $"{group.Name} 无法按 Unit ID 权威身份完成转换："
                    + string.Join("；", scan.UnresolvedUnits.Select(unit =>
                        $"0x{unit.Entry.AssetKey.FileId:x16} {unit.Reason}"))
                    + " 请先重建装备权威索引，或选择原样导入；未使用 Payload 名称兜底。");
            var name=Unique(VpkImportService.SingleModelPrefix+group.Name,used);
            var directory=Path.Combine(source.StagingRoot,"pkg",name);
            var payload=Path.Combine(directory,ModNodePayloadLayout.VpkPatchDirectoryName);
            var (result, bindScale, usesUniformScale) = group.IsPhysBoneStudioExport
                ? await PhysBoneStudioModelBuilder.BuildAsync(group,payload,gameData,authority,decision.ModelScale,onStage,token).ConfigureAwait(false)
                : (await PatchSkeletonModelBuilder.BuildAsync(scan,payload,group.Name,gameData,
                    decision.ModelScale,onStage,token,uniformRootScale).ConfigureAwait(false),
                    uniformRootScale ? decision.ModelScale : 1.0, uniformRootScale);
            File.Copy(standard,Path.Combine(payload,"config.toml"));
            onStage?.Invoke($"正在按 {group.Name} 的真实 bind 生成单骨架配置");
            await prepareSingleModel(payload,token).ConfigureAwait(false);
            // The input ZIP remains untouched and its path/SHA are recorded below.
            // Never nest the ZIP inside a converted package: archive discovery would import the old model again.
            var report=JsonSerializer.Serialize(new { version=1,sourceKind=group.IsPhysBoneStudioExport?"physbone-studio":"patch",sourceZip=source.ZipPath,sourceZipSha256=zipSha,
                sourceGroup=Path.GetRelativePath(source.ExtractedRoot,group.Directory),modelScale=decision.ModelScale,
                bindScale,uniformRootScale=usesUniformScale,scaleMode=usesUniformScale?"uniform-root-scaled-grounded":"source-sized-shared-bind",
                animationThreads=decision.AnimationThreads,targetArmor=decision.TargetArmor,
                standardConfigSource=standard,standardConfigSha256=configSha,model=result,
                route="single-skeleton",sourceArchiveImported=false,originalPayloadImported=false,attachmentLua=false,
                identityPolicy=group.IsPhysBoneStudioExport?"physbone-studio-custom-unit":"unit-id-authority",authorityFingerprint=authority.SourceFingerprint },new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true});
            await File.WriteAllTextAsync(Path.Combine(directory,"patch-skeleton-import.json"),report,token).ConfigureAwait(false);
            packages.Add(new(directory,group.Name,IsModel:true,NativeModelDirectory:directory,WantsNativeAnimation:true,
                SingleHd2Skeleton:true,AnimationThreads:decision.AnimationThreads)
                { TargetArmor=decision.TargetArmor, OfflineBlink=group.IsPhysBoneStudioExport ? decision.OfflineBlink : null });
            models.Add(result);
        }
        return new(packages,models);
    }

    private sealed record StudioModelRecovery(ModNode Node, double Scale, string? StandardConfigSha256);

    private static async Task VerifyStudioUnitOwnershipAsync(PatchSkeletonZipSource source, StoragePaths paths, string gameData,
        IReadOnlyList<PatchSkeletonZipGroup> studioGroups, LibrarySnapshot? snapshot,
        Dictionary<PatchSkeletonZipGroup, StudioModelRecovery> recovered, CancellationToken token)
    {
        var keys = studioGroups.SelectMany(g => UnitKeys(g.Scan.Entries)).ToHashSet();
        var indexService = new AssetArchiveIndexService(paths);
        var fingerprint = await indexService.GetFingerprintAsync(token).ConfigureAwait(false);
        if (fingerprint is null || fingerprint.ArchivesIndexed <= 0 || fingerprint.AssetKeysTotal <= 0
            || !string.Equals(Path.TrimEndingDirectorySeparator(fingerprint.GameDataDirectory),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameData)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("无法通过当前游戏的装备权威索引核对 PhysBoneStudio Unit ID；请重建游戏资产索引，或选择原样导入。");
        var matches = await indexService.FindAssetArchivesAsync(keys, token).ConfigureAwait(false);
        if (matches.Count != keys.Count)
            throw new InvalidDataException("装备权威索引在读取中改变；请重试或重建游戏资产索引。");
        if (matches.FirstOrDefault(match => match.Found) is { } gameMatch)
            throw new InvalidDataException($"PhysBoneStudio 的 Unit {gameMatch.AssetKey.FileId:x16} 属于游戏资源，不能原 ID 制作自定义模型。");

        var duplicates = source.Groups.SelectMany(g => g.Scan.Entries
            .Select(e => new AssetKey(e.AssetKey.TypeId, e.AssetKey.FileId)).Distinct())
            .Where(keys.Contains).GroupBy(key => key).FirstOrDefault(group => group.Count() > 1);
        if (duplicates is not null)
            throw new InvalidDataException($"ZIP 内有多组模型共用 Unit {duplicates.Key.FileId:x16}，不能同时原 ID 导入。请拆成独立包。");

        if (snapshot is null) return;
        var owned = recovered.ToDictionary(pair => pair.Value.Node.Id, pair => UnitKeys(pair.Key.Scan.Entries));
        var patchFiles = await new PatchFileIndexBuilder(new PatchFileNameParser())
            .BuildAsync(snapshot, paths.ModsDirectory, token).ConfigureAwait(false);
        var scanner = new PatchTocScanner();
        foreach (var file in patchFiles.FilesByNode.Values.SelectMany(files => files).Where(file => file.SidecarKind == PatchSidecarKind.Base))
        {
            token.ThrowIfCancellationRequested();
            IReadOnlyList<PatchTocEntry> entries;
            try { entries = await scanner.ScanEntriesAsync(file.FilePath, token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { continue; }
            owned.TryGetValue(file.NodeId, out var ownKeys);
            foreach (var collision in UnitKeys(entries).Where(key => keys.Contains(key) && ownKeys?.Contains(key) != true))
            {
                var node = snapshot.Nodes[file.NodeId];
                throw new InvalidDataException($"Unit {collision.FileId:x16} 已经存在于 Mod「{node.RelativePath}」。请先备份并移出旧版，或换空库导入；不会覆盖现有 Mod。");
            }
        }
    }

    private sealed record StudioLibraryState(LibrarySnapshot? Snapshot, ILookup<PatchSkeletonZipGroup, StudioModelRecovery> Recoveries)
    {
        internal StudioModelRecovery? FindRecovery(PatchSkeletonZipGroup group)
        {
            var matches = Recoveries[group];
            if (matches.Skip(1).Any())
                throw new InvalidDataException($"库中有多条来自同一 ZIP 的「{group.Name}」模型，无法确认应继续哪条；请先备份并整理重复来源。");
            return matches.SingleOrDefault();
        }
    }

    private static async Task<StudioLibraryState> ReadStudioLibraryAsync(PatchSkeletonZipSource source, StoragePaths paths,
        string zipSha, CancellationToken token)
    {
        var candidates = new List<(PatchSkeletonZipGroup Group, StudioModelRecovery Model)>();
        var snapshot = await CoreServices.CreateModLibraryStore(paths).TryLoadAsync(token).ConfigureAwait(false);
        if (snapshot is null) return new(null, candidates.ToLookup(pair => pair.Group, pair => pair.Model));
        // Look up provenance independently of the effective patch layer: Overwrite may already
        // contain a rekeyed model from the interrupted import. Never identify by name alone.
        var groupsByPath = source.Groups.Where(group => group.IsPhysBoneStudioExport).ToDictionary(g => Path.GetRelativePath(source.ExtractedRoot, g.Directory),
            StringComparer.OrdinalIgnoreCase);
        foreach (var node in snapshot.Nodes.Values.Where(n => n.Metadata.Kind == ModNodeKind.Standard))
        {
            token.ThrowIfCancellationRequested();
            var reportPath = Path.Combine(paths.ModsDirectory, node.RelativePath, "patch-skeleton-import.json");
            if (!File.Exists(reportPath)) continue;
            PatchSkeletonZipGroup group;
            StudioModelRecovery candidate;
            try
            {
                using var report = JsonDocument.Parse(await File.ReadAllTextAsync(reportPath, token).ConfigureAwait(false));
                var data = report.RootElement;
                if (StringProperty(data, "sourceKind") != "physbone-studio" || StringProperty(data, "route") != "single-skeleton"
                    || !string.Equals(StringProperty(data, "sourceZipSha256"), zipSha, StringComparison.OrdinalIgnoreCase)
                    || StringProperty(data, "sourceGroup") is not { } groupPath || !groupsByPath.TryGetValue(groupPath, out var matchingGroup)) continue;
                group = matchingGroup;
                var scale = data.TryGetProperty("modelScale", out var value) && value.ValueKind == JsonValueKind.Number
                    && value.TryGetDouble(out var parsed) ? parsed : double.NaN;
                candidate = new(node, scale, StringProperty(data, "standardConfigSha256"));
            }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
            {
                // Missing/unreadable metadata has no recovery privilege. The Unit check still applies.
                continue;
            }
            candidates.Add((group, candidate));
        }
        return new(snapshot, candidates.ToLookup(pair => pair.Group, pair => pair.Model));
    }

    private static async Task VerifyRecoveryPayloadAsync(PatchSkeletonZipGroup group, StudioModelRecovery existing,
        string directory, double modelScale, string configSha, CancellationToken token)
    {
        var label = existing.Node.Metadata.Name;
        if (!VpkModelScalePolicy.IsValid(existing.Scale))
            throw new InvalidDataException($"库里的「{label}」缺少有效的原倍率记录，不能自动恢复；不会覆盖现有 Mod。");
        if (existing.Scale != modelScale)
            throw new InvalidDataException($"库里的「{label}」来自同一 ZIP，但原倍率为 {existing.Scale:G}。请选择原倍率继续；如需更改倍率，请先备份并移出已有模型。");
        var payload = IndependentSkeletonWorkflowService.ModelPayload(directory);
        if (payload is null || !File.Exists(Path.Combine(payload, "sections.json")))
            throw new InvalidDataException($"库里的「{label}」缺少单骨架模型载荷，不能自动恢复；不会覆盖现有 Mod。");
        using var marker = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(payload, "single-skeleton.json"), token).ConfigureAwait(false));
        var data = marker.RootElement;
        var singleConfig = Path.Combine(payload, "single-config.toml");
        if (configSha != existing.StandardConfigSha256 || configSha != StringProperty(data, "standardConfigSha256")
            || configSha != Hash(NativeSkeletonProjectService.ResolveConfig(directory))
            || !File.Exists(singleConfig) || Hash(singleConfig) != StringProperty(data, "configSha256")
            || Hash(Path.Combine(payload, "single-hd2-bind.json")) != StringProperty(data, "bindSha256"))
            throw new InvalidDataException($"库里的「{label}」的 IK 配置或 bind 已改变，不能自动恢复；不会覆盖现有 Mod。");

        var units = new HashSet<AssetKey>();
        var scanner = new PatchTocScanner();
        foreach (var patch in Directory.EnumerateFiles(payload).Where(PatchArmorModelScanner.IsPatchFile))
            units.UnionWith(UnitKeys(await scanner.ScanEntriesAsync(patch, token).ConfigureAwait(false)));
        if (!units.SetEquals(UnitKeys(group.Scan.Entries)))
            throw new InvalidDataException($"库里的「{label}」的 Unit 与原 ZIP 不一致，不能自动恢复；不会覆盖现有 Mod。");
    }

    private static HashSet<AssetKey> UnitKeys(IEnumerable<PatchTocEntry> entries) => entries
        .Where(e => e.AssetKey.TypeId == PatchUnitMeshReader.UnitTypeId)
        .Select(e => new AssetKey(e.AssetKey.TypeId, e.AssetKey.FileId)).ToHashSet();

    private static string? StringProperty(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static string Unique(string name,ISet<string> used)
    {
        var safe=string.Concat(name.Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_' : c)).Trim().TrimEnd('.');
        if(safe.Length==0) safe="Patch护甲";
        var result=safe;var n=2;while(!used.Add(result)) result=safe+" ("+(n++)+")";return result;
    }
    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
