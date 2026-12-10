using System.IO.Compression;
using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure;

/// <summary>一次「配置页 → zip」的结果。</summary>
/// <param name="Directory">zip 落在哪个目录。</param>
/// <param name="Zips">写出的 zip 文件名（按传入的配置顺序）。</param>
/// <param name="FileCount">所有 zip 里的文件条目总数。</param>
/// <param name="Skipped">没有可部署 patch 的 Mod 及原因；不影响其它 Mod 导出。</param>
public sealed record ProfilePatchZipResult(
	string Directory,
	IReadOnlyList<string> Zips,
	int FileCount,
	IReadOnlyList<string> Skipped);

/// <summary>
/// 把一组 Mod（配置页顺序）各打一个 zip：内容是该 Mod <b>实际会部署</b>的那份 patch 与配图，
/// zip 文件名用节点的显示名。
///
/// <para>
/// 「实际会部署」直接借 <see cref="ModDeployableFiles.Resolve"/>——它和部署器共用同一套规则
/// （物化过的 Overwrite 独占、sectional 基底按名顶替、legacy 看根目录），所以 zip 里不会出现
/// "库里躺着但根本不会进游戏"的旧 patch。
/// </para>
/// <para>
/// 不写来源 <c>.vpk</c>、清单与管理器记账文件：那些既不进游戏，也不该让包看起来更大。
/// 配图只取节点根 / 基底 / Overwrite 的<b>顶层</b>——深处的图是模型资源，不是给人看的预览图。
/// </para>
/// </summary>
public static class ProfilePatchZipPacker
{
	/// <summary>算配图的扩展名；大小写不敏感。</summary>
	private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
	{
		".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif",
	};

	public static Task<ProfilePatchZipResult> PackAsync(
		LibrarySnapshot snapshot,
		IReadOnlyList<ModNodeId> orderedNodeIds,
		StoragePaths paths,
		string outputDirectory,
		Action<string>? stage = null,
		Action<double>? progress = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(snapshot);
		ArgumentNullException.ThrowIfNull(orderedNodeIds);
		ArgumentNullException.ThrowIfNull(paths);
		ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);

		var output = Path.GetFullPath(outputDirectory);
		Directory.CreateDirectory(output);

		var parser = CoreServices.CreatePatchFileNameParser();
		var zips = new List<string>();
		var skipped = new List<string>();
		var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var fileCount = 0;

		for (var index = 0; index < orderedNodeIds.Count; index++)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var position = index + 1;
			if (!snapshot.Nodes.TryGetValue(orderedNodeIds[index], out var node))
			{
				skipped.Add($"配置里第 {position} 项引用的 Mod 已不在库中，已跳过。");
				continue;
			}

			var display = string.IsNullOrWhiteSpace(node.Metadata.Name) ? node.RelativePath : node.Metadata.Name.Trim();
			stage?.Invoke($"正在导出 {position}/{orderedNodeIds.Count}：{display}");
			progress?.Invoke((double)index / orderedNodeIds.Count);

			string nodeDirectory;
			try
			{
				nodeDirectory = ResolveNodeDirectory(paths, node);
			}
			catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
			{
				skipped.Add($"「{display}」定位不到目录，已跳过：{error.Message}");
				continue;
			}

			var deployable = ModDeployableFiles.Resolve(nodeDirectory, parser);
			if (deployable.SkipReason is not null)
			{
				skipped.Add($"「{display}」没有可部署的 patch：{deployable.SkipReason}");
				continue;
			}

			var patches = deployable.FilesByName
				.Where(pair => IsPatchPayload(pair.Key))
				.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
				.ToList();
			// 没有基底 patch（只有 sidecar 或名字像 patch 的残留）就没有部署价值。
			if (!patches.Any(pair => parser.TryParse(pair.Key, out var info) && info?.SidecarKind == PatchSidecarKind.Base))
			{
				skipped.Add($"「{display}」解析不出可部署的 patch 本体，已跳过。");
				continue;
			}

			var images = CollectImages(nodeDirectory);
			var zipPath = MakeUniqueZipPath(output, display, usedNames);
			fileCount += WriteZip(zipPath, patches, images, cancellationToken);
			zips.Add(Path.GetFileName(zipPath));
		}

		progress?.Invoke(1d);
		return Task.FromResult(new ProfilePatchZipResult(output, zips, fileCount, skipped));
	}

	/// <summary>patch 本体 <c>x.patch_0</c> 与 sidecar（<c>.stream</c>/<c>.gpu_resources</c>）都算载荷。</summary>
	private static bool IsPatchPayload(string fileName)
		=> fileName.Contains(".patch_", StringComparison.OrdinalIgnoreCase);

	/// <summary>节点目录：与其它导出/部署一致，恒在库根之下，路径逃逸直接拒绝。</summary>
	private static string ResolveNodeDirectory(StoragePaths paths, ModNode node)
	{
		var libraryRoot = Path.GetFullPath(paths.ModsDirectory)
			.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
		var relative = (node.RelativePath ?? string.Empty).Replace('\\', '/').Trim('/');
		if (relative.Length == 0) throw new InvalidDataException($"节点 {node.Id} 没有物理存储路径。");
		var segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
		if (segments.Any(segment => segment is "." or "..")) throw new InvalidDataException($"不安全的相对路径：{node.RelativePath}");

		var directory = Path.GetFullPath(Path.Combine(libraryRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
		if (!string.Equals(libraryRoot, directory, StringComparison.OrdinalIgnoreCase)
			&& !directory.StartsWith(libraryRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
			&& !directory.StartsWith(libraryRoot + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
			throw new InvalidDataException($"节点 {node.Id} 的路径逃出了 Mod 库：{node.RelativePath}");
		if (!Directory.Exists(directory)) throw new DirectoryNotFoundException($"节点目录不存在：{directory}");
		return directory;
	}

	/// <summary>配图只在三处的顶层找；根目录优先（Overwrite 换过图时，那份才是用户现在看到的）。</summary>
	private static List<(string FullPath, string Name)> CollectImages(string nodeDirectory)
	{
		var directories = new List<string> { nodeDirectory };
		if (ModNodePayloadLayout.TryGetExistingVpkPatchDirectory(nodeDirectory) is { } payload
			&& !string.Equals(payload, nodeDirectory, StringComparison.OrdinalIgnoreCase))
			directories.Add(payload);
		var overwrite = ModNodePayloadLayout.GetOverwriteDirectory(nodeDirectory);
		if (Directory.Exists(overwrite)) directories.Add(overwrite);

		var byName = new Dictionary<string, (string FullPath, string Name)>(StringComparer.OrdinalIgnoreCase);
		foreach (var directory in directories)
		{
			foreach (var file in EnumerateTopLevel(directory))
			{
				var name = Path.GetFileName(file);
				if (!ImageExtensions.Contains(Path.GetExtension(name))) continue;
				byName.TryAdd(name, (file, name));
			}
		}
		return byName.Values.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToList();
	}

	private static IReadOnlyList<string> EnumerateTopLevel(string directory)
	{
		try
		{
			return Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
				.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
				.ToArray();
		}
		catch (Exception error) when (error is IOException or UnauthorizedAccessException)
		{
			return Array.Empty<string>();
		}
	}

	/// <summary>
	/// 配置页的名字 → 合法 zip 文件名。
	/// <para>
	/// 同一批里撞名（两个 Mod 都叫同一个名字）才加 <c> (2)</c>；上一次导出留下的同名包会被
	/// 直接刷新，而不是堆成 <c>xxx (2).zip</c>——否则每点一次就多一个包，目录很快没法看。
	/// </para>
	/// </summary>
	private static string MakeUniqueZipPath(string directory, string displayName, HashSet<string> used)
	{
		var baseName = SafeFileName(displayName);
		for (var suffix = 1; ; suffix++)
		{
			var candidate = suffix == 1 ? baseName : $"{baseName} ({suffix})";
			if (!used.Add(candidate)) continue;
			return Path.Combine(directory, candidate + ".zip");
		}
	}

	private static char[] InvalidNameCharacters { get; } =
		Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).Distinct().ToArray();

	private static string SafeFileName(string name)
	{
		var value = (name ?? string.Empty).Trim();
		foreach (var character in InvalidNameCharacters) value = value.Replace(character, '_');
		value = value.Trim().TrimEnd('.');
		if (string.IsNullOrWhiteSpace(value)) value = "Mod";
		return value.Length <= 120 ? value : value[..120];
	}

	/// <summary>写一个 zip：先写 .tmp 再改名，中途失败不会留下半个包。</summary>
	private static int WriteZip(
		string zipPath,
		IReadOnlyList<KeyValuePair<string, string>> patches,
		IReadOnlyList<(string FullPath, string Name)> images,
		CancellationToken cancellationToken)
	{
		var temporaryPath = zipPath + ".tmp";
		if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
		var count = 0;
		var entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		try
		{
			using (var zip = ZipFile.Open(temporaryPath, ZipArchiveMode.Create))
			{
				foreach (var patch in patches)
				{
					cancellationToken.ThrowIfCancellationRequested();
					// 不同层级可能给出同一个文件名（按名顶替）；zip 里只留一份。
					if (!entries.Add(patch.Key)) continue;
					zip.CreateEntryFromFile(patch.Value, patch.Key, CompressionLevel.Optimal);
					count++;
				}
				foreach (var image in images)
				{
					cancellationToken.ThrowIfCancellationRequested();
					if (!entries.Add(image.Name)) continue;
					zip.CreateEntryFromFile(image.FullPath, image.Name, CompressionLevel.Optimal);
					count++;
				}
			}

			if (File.Exists(zipPath)) File.Delete(zipPath);
			File.Move(temporaryPath, zipPath);
			return count;
		}
		finally
		{
			if (File.Exists(temporaryPath))
			{
				try { File.Delete(temporaryPath); } catch (IOException) { }
			}
		}
	}
}
