using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure;

/// <summary>一次原生骨架来源与工作区的对账结果。</summary>
public sealed record NativeSkeletonSourceSyncReport(
	int Added,
	int Updated,
	int Removed,
	int DissolvedMappings,
	string? BlockedReason)
{
	public static readonly NativeSkeletonSourceSyncReport Empty = new(0, 0, 0, 0, null);

	public bool Changed => Added != 0 || Updated != 0 || Removed != 0 || DissolvedMappings != 0;

	public string? Describe()
	{
		if (BlockedReason is not null) return "原生骨架来源未登记：" + BlockedReason;
		if (!Changed) return null;
		var parts = new List<string>();
		if (Added != 0) parts.Add($"登记 {Added} 个");
		if (Updated != 0) parts.Add($"更新 {Updated} 个");
		if (Removed != 0) parts.Add($"移除 {Removed} 个");
		if (DissolvedMappings != 0) parts.Add($"解除 {DissolvedMappings} 条映射");
		return "原生骨架来源：" + string.Join("、", parts) + "。";
	}
}

/// <summary>
/// 把 <see cref="NativeSkeletonSourceCatalog"/> 找到的原生骨架 Mod 同步进工作区的素体表。
/// <para>
/// 这些素体的"文件"就是 Mod 目录本身（没有 <c>custom-model.json</c>），所以它们的生命周期
/// 不能交给 <see cref="CustomModelReconciler"/>：那边只认 <c>custom-model.json</c>，会把它们
/// 当成"磁盘上没有归属"的孤儿删掉。这里按扫描结果增删，并且<b>扫描不可信时一个都不删</b>。
/// </para>
/// </summary>
public static class NativeSkeletonSourceService
{
	public static async ValueTask<NativeSkeletonSourceSyncReport> SyncAsync(
		RuntimeArmorRegistryService registry,
		StoragePaths paths,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(registry);
		ArgumentNullException.ThrowIfNull(paths);

		var scan = await NativeSkeletonSourceCatalog.ScanAsync(paths, cancellationToken).ConfigureAwait(false);
		if (!scan.Usable)
			return new NativeSkeletonSourceSyncReport(0, 0, 0, 0, scan.BlockedReason);

		var snapshot = await registry.ReadSnapshotAsync(cancellationToken).ConfigureAwait(false);
		var document = snapshot.Document;
		var existing = document.ModelDefinitions
			.Where(model => NativeSkeletonSourceCatalog.IsNativeModelKey(model.Key))
			.ToArray();
		if (existing.Length == 0 && scan.Sources.Count == 0)
			return NativeSkeletonSourceSyncReport.Empty;

		// 两个 Mod 目录带同一个 Mod id（整包复制）时 key 会撞：保留先扫到的那个，
		// 不能让 ToDictionary 直接抛，也不能把两条同 key 的模型都写进工作区（校验会拒绝）。
		var desired = new Dictionary<string, RuntimeArmorRegistryModel>(StringComparer.Ordinal);
		foreach (var source in scan.Sources)
			desired.TryAdd(source.Model.Key, source.Model);
		var failed = scan.FailedKeys.ToHashSet(StringComparer.Ordinal);
		var models = new List<RuntimeArmorRegistryModel>(document.ModelDefinitions.Count);
		var removedKeys = new HashSet<string>(StringComparer.Ordinal);
		var keptKeys = new HashSet<string>(StringComparer.Ordinal);
		var added = 0;
		var updated = 0;
		foreach (var model in document.ModelDefinitions)
		{
			if (!NativeSkeletonSourceCatalog.IsNativeModelKey(model.Key))
			{
				models.Add(model);
				continue;
			}
			if (!desired.TryGetValue(model.Key, out var replacement))
			{
				// 读不出来的目录这一轮保持原样：看不清不等于不存在。
				if (failed.Contains(model.Key))
				{
					models.Add(model);
					keptKeys.Add(model.Key);
					continue;
				}
				removedKeys.Add(model.Key);
				continue;
			}
			keptKeys.Add(model.Key);
			if (SameDefinition(model, replacement))
			{
				models.Add(model);
				continue;
			}
			models.Add(replacement);
			updated++;
		}
		foreach (var model in desired.Values)
		{
			if (!keptKeys.Add(model.Key)) continue;
			models.Add(model);
			added++;
		}

		var mappings = removedKeys.Count == 0
			? document.Mappings
			: document.Mappings
				.Where(mapping => mapping.ModelKey is null || !removedKeys.Contains(mapping.ModelKey))
				.ToArray();
		var dissolved = document.Mappings.Count - mappings.Count;
		if (added == 0 && updated == 0 && removedKeys.Count == 0 && dissolved == 0)
			return NativeSkeletonSourceSyncReport.Empty;

		var merged = new RuntimeArmorRegistryDocument(
			document.Revision,
			document.Enabled,
			mappings,
			models,
			document.PieceOverrideDefinitions,
			document.TargetModeDefinitions,
			document.CompositionMode);
		// known = 这次载入时见过的全部 key（含要移除的）；否则 Preserving 会把它们当成
		// "别人刚加的外部素体"又并回来，等于没删。
		var known = document.ModelDefinitions.Select(model => model.Key).ToHashSet(StringComparer.Ordinal);
		await registry.SaveWorkspacePreservingExternalModelsAsync(merged, known, cancellationToken)
			.ConfigureAwait(false);

		return new NativeSkeletonSourceSyncReport(added, updated, removedKeys.Count, dissolved, null);
	}

	private static bool SameDefinition(RuntimeArmorRegistryModel left, RuntimeArmorRegistryModel right)
	{
		if (left.SourceItemId != right.SourceItemId) return false;
		if (!string.Equals(left.Name?.Trim(), right.Name?.Trim(), StringComparison.Ordinal)) return false;
		var leftPieces = left.Pieces ?? [];
		var rightPieces = right.Pieces ?? [];
		if (leftPieces.Count != rightPieces.Count) return false;
		for (var index = 0; index < leftPieces.Count; index++)
		{
			var a = leftPieces[index];
			var b = rightPieces[index];
			if (a.Body != b.Body || a.Slot != b.Slot || a.PieceType != b.PieceType
				|| a.Enabled != b.Enabled
				|| !string.Equals(a.Unit, b.Unit, StringComparison.OrdinalIgnoreCase)) return false;
		}
		return true;
	}
}
