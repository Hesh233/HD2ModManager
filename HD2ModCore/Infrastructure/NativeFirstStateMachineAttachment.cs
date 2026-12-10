using System.Buffers.Binary;
using System.Security.Cryptography;
using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure;

/// <summary>
/// 给原生优先换甲的显示 Unit 写入状态机引用（<c>state_machine_ref</c>）。
/// <para>
/// 背景：extend 路线把 17 根弹簧 + 8 根 VRD 骨烘进动画通道（90 → 115），显示 Unit 的骨表也从 90
/// 涨到 115。原生 avatar 只有 107 骨、90 通道，多出来的 25 根骨在原生骨表里没有同名骨可 link，
/// 于是物理永远不动。真正能驱动它们的是同一套 115 通道动画——但引擎的
/// <c>Unit.set_animation_state_machine</c> 只对"Resources 里本来就带状态机"的 Unit 安全：
/// <c>state_machine_ref=0</c> 的 Unit 在引擎里没有 animator 对象，运行时 set 会在引擎内部
/// 空指针调用（2026-12-04 03:52 的 0xc0000005，执行地址 0x2，pcall 拦不住，进程直接退出）。
/// </para>
/// <para>
/// 所以改成部署期写资源：把 7 个显示 Unit 的 <c>state_machine_ref</c> 指向独立动画包的
/// <c>e1c600f3b8a3a585</c>（<c>18235e0c9ec0e636.patch_1</c> 里那份 115 通道状态机），
/// Unit 出生即带 animator，<c>has_animation_state_machine</c> 为真，自播分支才成立。
/// </para>
/// <para>
/// 只改 Unit 载荷里的 8 字节，其它字节原样保留，文件长度和 TOC 偏移都不变；改写结果写进
/// <c>.runtime</c> 缓存（按内容哈希分目录），库里的原件不动。已经有状态机的 Unit（离线眨眼
/// 的头件，眨眼 FSM 烘在它自己身上）一律跳过，免得把眨眼顶掉。
/// </para>
/// <para>
/// 2026-12-05：两个引用原本分别指向别的 patch 层——骨表在模型包的 <c>patch_2</c>，状态机在独立
/// 动画包的 <c>18235e0c9ec0e636.patch_7</c>（另一个 archive）。<c>World.spawn_unit</c> 在实例化
/// Unit 时解析不到就在引擎内部 AV（<c>+0x8860F5</c> 读 <c>[rax+0x20]</c>，pcall 拦不住）。
/// 因此这里把它们**复制进 Unit 所在的这份补丁**（<see cref="ChefPackageAppender"/>），引用改为
/// 同包自包含。id 保持不变：与别处的同 id 副本逐字节相同，重复也不会改变语义。
/// </para>
/// </summary>
internal static class NativeFirstStateMachineAttachment
{
	private const ulong Unit = 0xe0a48d0be9a7453f;
	private const ulong Bones = 0x18dead01056b72e9;
	private const ulong Machine = 0xa486d4045106165c;
	private const int BonesRefOffset = 0x08;
	private const int MachineRefOffset = 0x20;   // +0x08 bones_ref，+0x20 state_machine_ref
	private const int MinimumUnitLength = 0x28;
	private const uint MaximumPatchBytes = 64u * 1024u * 1024u;
	private const uint MaximumEmbeddedBytes = 48u * 1024u * 1024u;

	private static async ValueTask<byte[]> ReadPayloadAsync(
		DeploymentPatchMapping map, PatchTocEntry entry, CancellationToken token)
	{
		await using var file = new FileStream(map.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
			bufferSize: 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
		file.Position = checked((long)entry.TocDataOffset);
		var payload = new byte[entry.TocDataSize];
		await file.ReadExactlyAsync(payload, token).ConfigureAwait(false);
		return payload;
	}

	/// <summary>
	/// <paramref name="attach"/>：显示 Unit id → 要写入的状态机 id。<paramref name="cacheRoot"/>
	/// 是缓存根目录（下面按改写后内容的 SHA-256 分子目录）。
	/// </summary>
	internal static async ValueTask<(ApplyPlan Plan, IReadOnlyList<CoreIssue> Issues)> PrepareAsync(
		ApplyPlan plan, IReadOnlyDictionary<ulong, ulong> attach, string cacheRoot, CancellationToken token)
	{
		if (attach.Count == 0 || plan.Issues.Any(i => i.Severity == CoreIssueSeverity.Error)) return (plan, []);
		var scanner = new PatchTocScanner();
		// 同一个 Unit 可能在多份补丁里出现（模型 patch_0 与离线眨眼的头件）。取最终生效的那一份：
		// 同归档内后装覆盖前装；跨归档无法判定顺序，宁可整次不改也不要写进一个被盖掉的副本。
		var winners = new Dictionary<ulong, (DeploymentPatchMapping Map, PatchTocEntry Entry)>();
		foreach (var map in plan.PatchMappings.Where(m => m.SidecarKind == PatchSidecarKind.Base)
			.OrderBy(m => m.TargetPatchIndex))
		{
			token.ThrowIfCancellationRequested();
			IReadOnlyList<PatchTocEntry> entries;
			try { entries = await scanner.ScanEntriesAsync(map.SourcePath, token).ConfigureAwait(false); }
			catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { continue; }
			foreach (var entry in entries)
			{
				if (entry.AssetKey.TypeId != Unit || !attach.ContainsKey(entry.AssetKey.FileId)) continue;
				if (winners.TryGetValue(entry.AssetKey.FileId, out var previous))
				{
					if (previous.Map.ArchiveHex16 != map.ArchiveHex16)
						throw new InvalidDataException($"显示 Unit {entry.AssetKey.FileId:x16} 存在跨归档覆盖，无法确定最终生效的骨架。");
					if (previous.Map.TargetPatchIndex >= map.TargetPatchIndex) continue;
				}
				winners[entry.AssetKey.FileId] = (map, entry);
			}
		}
		if (winners.Count == 0) return (plan, []);
		// 被引用资源的载荷位置：115 骨表与 115 通道状态机原本各在别的补丁层里。
		// 同包自包含要把它们复制进显示 Unit 所在的这份补丁，引用才不需要跨包解析。
		var sources = new Dictionary<(ulong FileId, ulong TypeId), (DeploymentPatchMapping Map, PatchTocEntry Entry)>();
		foreach (var map in plan.PatchMappings.Where(m => m.SidecarKind == PatchSidecarKind.Base))
		{
			token.ThrowIfCancellationRequested();
			IReadOnlyList<PatchTocEntry> entries;
			try { entries = await scanner.ScanEntriesAsync(map.SourcePath, token).ConfigureAwait(false); }
			catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { continue; }
			foreach (var entry in entries)
				if (entry.AssetKey.TypeId is Bones or Machine)
					sources.TryAdd((entry.AssetKey.FileId, entry.AssetKey.TypeId), (map, entry));
		}
		var payloads = new Dictionary<(ulong FileId, ulong TypeId), byte[]>();
		var replacement = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		var issues = new List<CoreIssue>();
		foreach (var group in winners.GroupBy(pair => pair.Value.Map))
		{
			token.ThrowIfCancellationRequested();
			var map = group.Key;
			var length = new FileInfo(map.SourcePath).Length;
			if (length <= 0 || length > MaximumPatchBytes)
				throw new InvalidDataException($"显示骨架补丁 {Path.GetFileName(map.SourcePath)} 的大小超出部署期改写上限。");
			var bytes = await File.ReadAllBytesAsync(map.SourcePath, token).ConfigureAwait(false);
			var changed = false;
			var boneIds = new HashSet<ulong>();
			var machineIds = new HashSet<ulong>();
			foreach (var (id, (_, entry)) in group)
			{
				if (entry.TocDataSize < MinimumUnitLength || entry.TocDataOffset > (ulong)bytes.Length
					|| entry.TocDataSize > (ulong)bytes.Length - entry.TocDataOffset)
					throw new InvalidDataException($"显示 Unit {id:x16} 的载荷区间越界，无法写入状态机引用。");
				var unitAt = checked((int)entry.TocDataOffset);
				var at = unitAt + MachineRefOffset;
				var wanted = attach[id];
				var current = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(at, 8));
				if (current == 0)
				{
					BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(at, 8), wanted);
					machineIds.Add(wanted);
					changed = true;
				}
				else if (current != wanted)
				{
					// 自带状态机的件（离线眨眼的头件）绝不覆盖：眨眼 FSM 就在那里面。
					issues.Add(new CoreIssue(CoreIssueSeverity.Info, "NativeFirstMachineRefKept",
						$"显示 Unit {id:x16} 已自带状态机，保留原值（眨眼等自带动画件）。", map.SourcePath, map.NodeId));
				}
				else machineIds.Add(current);
				var bones = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(unitAt + BonesRefOffset, 8));
				if (bones != 0) boneIds.Add(bones);
			}
			var pending = new List<ChefAppendEntry>(boneIds.Count + machineIds.Count);
			foreach (var (id, typeId) in boneIds.Select(x => (FileId: x, TypeId: Bones))
				.Concat(machineIds.Select(x => (FileId: x, TypeId: Machine))))
			{
				if (!sources.TryGetValue((id, typeId), out var source))
				{
					issues.Add(new CoreIssue(CoreIssueSeverity.Warning, "NativeFirstRefSourceMissing",
						$"被引用资源 {id:x16} 不在本次部署计划里，无法内联；显示件仍会跨包引用它。", map.SourcePath, map.NodeId));
					continue;
				}
				if (!payloads.TryGetValue((id, typeId), out var payload))
				{
					if (source.Entry.TocDataSize == 0 || source.Entry.TocDataSize > MaximumEmbeddedBytes)
					{
						issues.Add(new CoreIssue(CoreIssueSeverity.Warning, "NativeFirstRefTooLarge",
							$"被引用资源 {id:x16} 的载荷大小超出内联上限，保持跨包引用。", source.Map.SourcePath, source.Map.NodeId));
						continue;
					}
					if (source.Entry.GpuResourceSize > 0 || source.Entry.StreamSize > 0)
					{
						// 旁车偏移是绝对地址，追加会牵动所有既有条目；这条路留作下一步，不在这里冒险。
						issues.Add(new CoreIssue(CoreIssueSeverity.Warning, "NativeFirstRefSidecarKept",
							$"被引用资源 {id:x16} 带 GPU/Stream 数据，暂不内联，保持跨包引用。", source.Map.SourcePath, source.Map.NodeId));
						continue;
					}
					payload = await ReadPayloadAsync(source.Map, source.Entry, token).ConfigureAwait(false);
					payloads[(id, typeId)] = payload;
				}
				pending.Add(new ChefAppendEntry(id, typeId, payload));
			}
			if (pending.Count > 0)
			{
				var combined = ChefPackageAppender.Append(bytes, pending, out var added);
				if (added.Count > 0)
				{
					bytes = combined;
					changed = true;
					issues.Add(new CoreIssue(CoreIssueSeverity.Info, "NativeFirstRefEmbedded",
						$"显示骨架补丁内联了 {added.Count} 份被引用资源（骨表/状态机），引用改为同包自包含。",
						map.SourcePath, map.NodeId));
				}
			}
			if (!changed) continue;
			var digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
			var folder = Directory.CreateDirectory(Path.Combine(cacheRoot, digest)).FullName;
			var target = Path.Combine(folder, Path.GetFileName(map.SourcePath));
			if (!File.Exists(target))
			{
				var scratch = Path.Combine(folder, $"{Guid.NewGuid():N}.tmp");
				try
				{
					await File.WriteAllBytesAsync(scratch, bytes, token).ConfigureAwait(false);
					try { File.Move(scratch, target, overwrite: false); }
					catch (IOException) when (File.Exists(target)) { }
				}
				finally { File.Delete(scratch); }
			}
			await using (var file = File.OpenRead(target))
				if (!Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false))
					.Equals(digest, StringComparison.OrdinalIgnoreCase))
					throw new InvalidDataException("显示骨架的部署缓存与内容哈希不符；请清理 .runtime 后重新应用。");
			replacement[map.SourcePath] = target;
		}
		if (replacement.Count == 0) return (plan, issues);
		return (plan with
		{
			Operations = plan.Operations.Select(o => o.Kind == ApplyOperationKind.DeployPatch && o.SourcePath is { } source
				&& replacement.TryGetValue(source, out var path) ? o with { SourcePath = path } : o).ToArray(),
			PatchMappings = plan.PatchMappings.Select(m => replacement.TryGetValue(m.SourcePath, out var path)
				? m with { SourcePath = path } : m).ToArray(),
		}, issues);
	}
}
