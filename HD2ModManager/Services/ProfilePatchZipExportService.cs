using System.IO;
using HD2ModCore.Infrastructure;

namespace HD2ModManager.Services;

/// <summary>
/// 设置页「导出 zip 文件夹」：确认有活动配置后，把配置顺序交给
/// <see cref="ProfilePatchZipPacker"/> 逐个 Mod 打包。
///
/// <para>
/// 这里只负责"配置页有谁、按什么顺序"；「实际会部署哪份 patch」的判定在 Core 里
/// （与部署器同一套规则），这样导出与真正部署不会各说各话。
/// </para>
/// </summary>
internal static class ProfilePatchZipExportService
{
	internal static async Task<ProfilePatchZipResult> RunAsync(
		ModLibraryService library,
		ProfileService profiles,
		StoragePaths paths,
		string outputDirectory,
		Action<string>? stage,
		Action<double>? progress,
		CancellationToken token)
	{
		var active = profiles.ActiveProfile
			?? throw new InvalidOperationException("当前没有活动配置。先把要导出的配置设为活动配置，再点这个按钮。");
		var ordered = active.Entries
			.OrderBy(entry => entry.LoadOrder)
			.ThenBy(entry => entry.AddedUtc)
			.ThenBy(entry => entry.NodeId.Value)
			.Select(entry => entry.NodeId)
			.ToList();
		if (ordered.Count == 0)
			throw new InvalidOperationException($"活动配置「{active.Name}」里没有启用任何 Mod，没有可导出的 patch。");

		return await ProfilePatchZipPacker
			.PackAsync(library.Snapshot, ordered, paths, outputDirectory, stage, progress, token)
			.ConfigureAwait(false);
	}
}
