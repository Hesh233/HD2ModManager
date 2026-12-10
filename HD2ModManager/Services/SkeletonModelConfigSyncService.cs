using System.IO;
using System.Text;
using HD2ModCore.Domain;
using HD2ModCore.Infrastructure;

namespace HD2ModManager.Services;

/// <summary>
/// 配置页的本地同步：校验所选配置并刷新单骨架部件登记，不激活配置、不写游戏 data。
/// 旧配套还需要 R17/R18 回写；R29.3 的路由、物理和幻化按应用时最终生效的补丁生成。
/// </summary>
internal static class SkeletonModelConfigSyncService
{
	/// <summary>交付包 patch 的固定文件名；python <c>sync-r17/sync-r18</c> 只认这个名字。</summary>
	private const string DeliveryPatchName = "9ba626afa44a3aa3.patch_0";

	/// <summary>给界面看的结果。只统计配置页里那些交付包的改动。</summary>
	internal sealed record Result(string Message, int Models, int PhysicsAdded, int Patches, int Entries, bool Written);

	/// <summary>配置页里带交付 patch 的那些 Mod；同步只写它们。</summary>
	private sealed record SyncScope(IReadOnlySet<ModNodeId> NodeIds, string[] Names);

	/// <summary>一个模型节点 + 它在配置页里配上的那套骨架动画配套。</summary>
	private sealed record ModelPair(ModNode Model, ModNode Companion, string ModelDirectory, string ModelPayload, string CompanionDirectory, string ProfileId, bool HasPhysicsRig)
	{
		public string ModelName => Model.Metadata.Name;
		public string CompanionName => Companion.Metadata.Name;
	}

	/// <summary>把配置页里的模型和骨架按名字配对；任何一个配不上就整批拒绝，不写任何文件。</summary>
	private static IReadOnlyList<ModelPair> CollectPairs(ModLibraryService library, Profile selected, bool mdl3)
	{
		var enabled = selected.Entries.Select(entry => entry.NodeId).ToHashSet();
		var pairs = new List<ModelPair>();
		var problems = new List<string>();

		foreach (var entry in selected.Entries.OrderBy(item => item.LoadOrder))
		{
			if (!library.Snapshot.Nodes.TryGetValue(entry.NodeId, out var model)) continue;
			string modelDirectory;
			try { modelDirectory = IndependentSkeletonWorkflowService.DirectoryOf(library, model); }
			catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { continue; }
			// 只有单骨架模型才有模型/骨架配置可同步；普通 Mod 不参与。
			var payload = IndependentSkeletonWorkflowService.ModelPayload(modelDirectory);
			if (payload is null) continue;

			var companions = IndependentSkeletonWorkflowService.FindCompanions(library, model);
			var chosen = companions.Where(candidate => enabled.Contains(candidate.Id)).ToArray();
			if (chosen.Length == 0)
			{
				var hint = companions.Count == 0
					? "库里也没有它的骨架动画配套"
					: $"库里有配套（{string.Join("、", companions.Select(item => $"「{item.Metadata.Name}」"))}）但配置页里没启用";
				problems.Add($"模型「{model.Metadata.Name}」没有可用的骨架动画配套：{hint}");
				continue;
			}
			if (chosen.Length > 1)
			{
				problems.Add($"模型「{model.Metadata.Name}」在配置页里启用了多套骨架动画配套（{string.Join("、", chosen.Select(item => $"「{item.Metadata.Name}」"))}），无法确定同步哪一套");
				continue;
			}

			var companion = chosen[0];
			string companionDirectory;
			try { companionDirectory = IndependentSkeletonWorkflowService.DirectoryOf(library, companion); }
			catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
			{
				problems.Add($"模型「{model.Metadata.Name}」的骨架动画配套「{companion.Metadata.Name}」目录读不到：{error.Message}");
				continue;
			}
			// 方案 A（同 id 覆盖主动画）配套没有独立 ID 命名空间与路由 profile：
			// 它的物理已在动画通道里、avatar 由覆盖包整份顶替，这里没有可同步的东西。
			if (IndependentSkeletonWorkflowService.IsAvatarOverride(companionDirectory)) continue;
			if (!PrimarySkeletonService.IsCompanion(companionDirectory))
			{
				problems.Add($"模型「{model.Metadata.Name}」的骨架动画配套「{companion.Metadata.Name}」不是完整的独立动画配套（缺 independent-animation.json 或动画 patch）");
				continue;
			}

			if (!mdl3 && !ProfileNameAlignment.TryAlign(model.Metadata.Name, companion.Metadata.Name, out var misalignment))
			{
				problems.Add($"模型「{model.Metadata.Name}」↔ 骨架动画「{companion.Metadata.Name}」{misalignment}");
				continue;
			}

			// 物理 rig 是「骨架和物理配置」里 physical 那一半的数据源：
			// spring/driver 只有一半时追加出来的配置是残缺的，宁可停在这里也不写。
			var hasSpring = File.Exists(Path.Combine(payload, "physbone-rig.bin"));
			var hasDriver = File.Exists(Path.Combine(payload, "physbone-driver-rig.bin"));
			if (hasSpring != hasDriver)
			{
				problems.Add($"模型「{model.Metadata.Name}」的物理 rig 不完整：physbone-rig.bin 与 physbone-driver-rig.bin 必须同时存在（现在"
					+ (hasSpring ? "只有 spring" : "只有 driver") + "）");
				continue;
			}

			var profileId = SkeletonPhysicsConfigService.ReadProfile(companionDirectory);
			if (string.IsNullOrWhiteSpace(profileId))
			{
				problems.Add($"骨架动画「{companion.Metadata.Name}」缺少 profile 登记。");
				continue;
			}
			pairs.Add(new ModelPair(model, companion, modelDirectory, payload, companionDirectory, profileId, hasSpring));
		}

		// Only the legacy writeback shares a global profile namespace. MDL3 associates the
		// local registration by model identity, not by the option's label or a shared alias.
		if (!mdl3)
			foreach (var shared in pairs.GroupBy(pair => pair.ProfileId, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1))
				problems.Add($"模型 {DescribeNames(shared.Select(pair => pair.ModelName).ToArray())} 共用同一个骨架登记；请先只启用其中一套再同步。");

		if (problems.Count > 0)
		{
			var message = new StringBuilder();
			message.Append("配置页里的模型和骨架配对没通过，已停止同步、没有写入任何文件：");
			foreach (var problem in problems) message.Append("\n  · ").Append(problem);
			if (!mdl3)
				message.Append("\n两边改成同一个标识（例如「[单骨架模型]test01」配「[单骨架动画](test01)」）后再点。");
			throw new InvalidOperationException(message.ToString());
		}
		return pairs;
	}

	/// <summary>配置页里哪些 Mod 自带交付 patch；只有这些包会被写。</summary>
	private static SyncScope CollectScope(ModLibraryService library, Profile selected)
	{
		var ids = new HashSet<ModNodeId>();
		var names = new List<string>();
		foreach (var entry in selected.Entries.OrderBy(item => item.LoadOrder))
		{
			if (!library.Snapshot.Nodes.TryGetValue(entry.NodeId, out var node)) continue;
			string directory;
			try { directory = IndependentSkeletonWorkflowService.DirectoryOf(library, node); }
			catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { continue; }
			if (!File.Exists(Path.Combine(directory, DeliveryPatchName))) continue;
			if (!ids.Add(node.Id)) continue;
			names.Add(node.Metadata.Name);
		}
		return new SyncScope(ids, names.ToArray());
	}

	private static async Task<Profile?> FindMdl3ProfileAsync(ModLibraryService library, Profile selected, CancellationToken token)
	{
		if (!NativeFirstArmorMode.Enabled) return null;
		var snapshot = library.Snapshot;
		var effective = ProfileEffectiveProfileResolver.Resolve(selected, snapshot, library.GetOptionActivationSnapshot());
		var ids = effective.Entries.Select(entry => entry.NodeId).ToHashSet();
		var scoped = snapshot with { Nodes = snapshot.Nodes.Where(node => ids.Contains(node.Key)).ToDictionary() };
		// Read the same effective patch layer that Apply consumes (including enabled options).
		// This does not build a deployment plan or materialize anything in the library/game.
		var index = await CoreServices.CreatePatchFileIndexBuilder()
			.BuildAsync(scoped, library.ModsRootDirectory, token).ConfigureAwait(false);
		foreach (var patch in index.FilesByNode.Values.SelectMany(files => files).Where(file =>
			file.SidecarKind == PatchSidecarKind.Base && file.ArchiveHex16 == R29Mdl3Companion.ArchiveHex16))
			if (await R29Mdl3Companion.IsTemplateAsync(patch.FilePath, token).ConfigureAwait(false)) return effective;
		return null;
	}

	internal static async Task<Result> RunAsync(ModLibraryService library, Profile selected,
		Action<string>? stage, CancellationToken token)
	{
		if (selected.Entries.Count == 0)
			throw new InvalidOperationException($"所选配置「{selected.Name}」里没有启用任何 Mod。");

		stage?.Invoke("识别所选配置中的骨架与物理配套");
		var mdl3Profile = await FindMdl3ProfileAsync(library, selected, token).ConfigureAwait(false);
		var mdl3 = mdl3Profile is not null;
		const string mdl3ApplyHint = "幻化、路由和物理数据将在「应用到游戏」时按最终生效补丁生成。";

		// 先核对所有独立模型和动画登记，再写任何文件；原版格式模型不需要这一步。
		token.ThrowIfCancellationRequested();
		stage?.Invoke($"检查所选配置「{selected.Name}」里的模型与骨架配对");
		var pairs = CollectPairs(library, mdl3Profile ?? selected, mdl3);
		if (pairs.Count == 0)
			return new Result(mdl3
				? $"已识别 R29.3 配套；当前没有需要刷新的单骨架登记。{mdl3ApplyHint}"
				: "当前配置没有单骨架模型需要回写。若已启用 R27 免扫描配套，原版模型的物理清单会在「应用到游戏」时按最终生效补丁生成。",
				0, 0, 0, 0, false);

		SyncScope? scope = null;
		if (!mdl3)
		{
			stage?.Invoke("在本地库里定位配置页 Mod 的交付包");
			scope = CollectScope(library, selected);
			if (scope.NodeIds.Count == 0)
				throw new InvalidOperationException(
					$"配置页「{selected.Name}」里的 Mod 在本地库里都没有交付包（{DeliveryPatchName}）。先把要同步的模型转换成带独立骨架的交付包，再点这个按钮。");
		}

		var selectedNodeIds = selected.Entries.Select(entry => entry.NodeId).ToHashSet();
		var physicsAdded = 0;
		var patches = 0;
		var entries = 0;
		var changed = new List<string>();
		var unchanged = new List<string>();

		for (var index = 0; index < pairs.Count; index++)
		{
			token.ThrowIfCancellationRequested();
			var pair = pairs[index];
			var progress = $"（{index + 1}/{pairs.Count}）";
			var routeChanged = false;
			var physicsChanged = 0;
			var deliveryChanged = 0;
			try
			{
				stage?.Invoke($"刷新模型「{pair.ModelName}」的骨架部件登记{progress}");
				routeChanged = await VpkAnimationBuildService.RefreshStoredLayoutsAsync(pair.ModelDirectory,
					pair.ModelPayload, pair.CompanionDirectory, pair.Model.Id.Value.ToString("N"), token).ConfigureAwait(false);
				if (routeChanged)
					await library.RefreshCommittedContentAsync([pair.Companion.Id], notifyContentChange: false,
						cancellationToken: CancellationToken.None).ConfigureAwait(false);

				// R29.3 carries the winning physics data in the generated host; do not write
				// the obsolete shared R15/R17 Lua or pass its placeholder to the R17/R18 writer.
				if (scope is not null && pair.HasPhysicsRig)
				{
					stage?.Invoke($"同步骨架物理配置「{pair.ModelName}」{progress}");
					var physics = await SkeletonPhysicsConfigService.AppendPhysicsAsync(pair.CompanionDirectory, token, replaceLayouts: true).ConfigureAwait(false);
					physicsChanged = physics.Added;
					physicsAdded += physicsChanged;
				}

				if (scope is not null)
				{
					stage?.Invoke($"同步模型路由「{pair.ModelName}」{progress}");
					var delivery = await SkeletonR17DeliverySyncService
						.SyncAsync(library, pair.CompanionDirectory, token, selectedNodeIds, scope.NodeIds, replaceLayouts: true)
						.ConfigureAwait(false);
					if (delivery.Packages == 0)
						throw new InvalidOperationException(
							$"配置页里的交付包既不是 R17 也不是 R18 交付包，无法同步：{DescribeNames(scope.Names)}。"
							+ "这些包多半是旧格式，先用「更新独立骨架」重出交付包，再点这个按钮。");
					patches = Math.Max(patches, delivery.Packages);
					entries += delivery.Entries;
					deliveryChanged = delivery.Changed;
				}
			}
			catch (Exception error) when (error is InvalidDataException or IOException
				or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
			{
				// 每次同步都是幂等的，「切换护甲」也是逐个包写；所以前面已经写成功的模型不回退，
				// 但必须说清楚断在哪个模型、后面哪些还没同步，不能只说"失败了"。
				var tail = index == 0
					? "尚未完成任何模型的整套同步；请排查本条错误后重试。"
					: $"前 {index} 个模型已同步进库，剩下的 {pairs.Count - index} 个未完成整套同步。";
				throw new InvalidOperationException(
					$"同步模型「{pair.ModelName}」（骨架「{pair.CompanionName}」）失败：{error.Message}。{tail}", error);
			}
			(routeChanged || physicsChanged > 0 || deliveryChanged > 0 ? changed : unchanged).Add(pair.ModelName);
		}

		if (scope is null)
			return new Result($"已识别 R29.3 配套；检查了 {pairs.Count} 个单骨架登记，刷新 {changed.Count} 个。未回写交付包。{mdl3ApplyHint}",
				pairs.Count, 0, 0, 0, changed.Count > 0);

		// 4) 收尾：写过的包已经由 SyncAsync 刷新过库内派生内容，这里只汇总结果。
		// 物理配置写在随包骨架 Lua 上，和交付包是否改动是两件事，分开说，避免"未写入"和
		// "新增 36 条物理配置"同时出现时自相矛盾。
		var physicsClause = physicsAdded > 0 ? $"；骨架 Lua 刷新 {physicsAdded} 条物理配置" : string.Empty;
		var skippedNote = scope.NodeIds.Count > patches
			? $"；另有 {scope.NodeIds.Count - patches} 个包不是 R17/R18 交付包，没有同步"
			: string.Empty;
		if (changed.Count == 0)
			return new Result($"配置页 {pairs.Count} 个模型的配置都已是当前状态；本地库 {patches} 个交付包无需改动{skippedNote}{physicsClause}。若使用 R27 免扫描版，仍需「应用到游戏」生成部署清单。",
				pairs.Count, physicsAdded, patches, entries, false);

		var detail = unchanged.Count == 0
			? $"{changed.Count} 个模型都有改动"
			: $"{changed.Count} 个有改动、{unchanged.Count} 个已是当前状态";
		return new Result(
			$"已同步本地库的骨架登记与交付包（检查 {patches} 个交付包）：{detail}，共 {entries} 项 avatar/物理配置{skippedNote}{physicsClause}。点「应用到游戏」后生效；R27 免扫描清单会按实际部署顺序生成。",
			pairs.Count, physicsAdded, patches, entries, true);
	}

	/// <summary>提示里最多列 5 个名字，剩下的用「等」收掉，避免 14 个 Mod 的配置页把提示撑成一段墙。</summary>
	private static string DescribeNames(IReadOnlyList<string> names) =>
		names.Count <= 5 ? string.Join("、", names) : string.Join("、", names.Take(5)) + $" 等 {names.Count} 个";
}
