using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using AdaptAddition = HD2ModAdaptation.PatchReconstruction.PatchArchiveAdditionalEntry;
using AdaptEntry = HD2ModAdaptation.PatchReconstruction.PatchTocEntry;
using AdaptKey = HD2ModAdaptation.PatchReconstruction.AssetKey;
using AdaptPayload = HD2ModAdaptation.PatchReconstruction.PatchEntryPayload;
using AdaptPayloadReader = HD2ModAdaptation.PatchReconstruction.PatchEntryPayloadReader;
using AdaptScanner = HD2ModAdaptation.PatchReconstruction.PatchTocScanner;
using AdaptWriter = HD2ModAdaptation.PatchReconstruction.PatchArchiveWriter;
using UnitMeshReader = HD2ModAdaptation.PatchReconstruction.UnitMesh.PatchUnitMeshReader;

namespace HD2ModCore.Infrastructure;

/// <summary>
/// 方案 A 的收尾补丁：把离线眨眼补丁里的头件 Unit <b>跟着 rekey 换到目标 Unit 键上</b>。
///
/// <para>
/// <b>为什么必须有这一步。</b>离线眨眼是在<b>导入时</b>生成的，它顶替的是模型自己的头件 Unit
/// （例如 test01 的 <c>0ba0e12c16f90001</c>）。方案 A 的 rekey 在<b>打包收尾</b>才把模型的 7 个
/// Unit 换到目标护甲自己的键上（同内容、新 file_id，例如 <c>8a026ed4c1830deb</c>）。
/// 眨眼补丁没有跟着换键，部署后那份 146 节点的头件就成了<b>没有任何引用的孤儿</b>：
/// 补丁序号最高、文件也确实进了游戏，但游戏按目标护甲的 Unit id 取头件，永远取不到它 ——
/// 表现就是「打包了眨眼，进游戏完全不眨眼」。
/// </para>
///
/// <para>
/// <b>为什么按内容匹配而不是按部位名猜。</b>rekey 只改 TOC 的 file_id，payload 逐字节不变
/// （<c>DirectSourceUnitReuse</c>）。所以「重键前的头件 payload」与「Overwrite 里的目标 Unit payload」
/// 必然完全相同。按 SHA-256 对上就是同一个头件；同一块几何被复制到多个身形格时会有多个目标 id，
/// 这时每一个都要写一份眨眼副本，否则某个身形下又不眨眼。
/// </para>
///
/// <para>
/// <b>幂等。</b>眨眼 Unit 的 id 已经在 Overwrite 的目标集合里就什么都不做；
/// 找不到对应目标时<b>保留原条目并告警</b>，绝不静默删掉眨眼。
/// </para>
/// </summary>
public static class BlinkRekeyAlignmentService
{
	/// <summary>眨眼补丁的相对目录（<c>offline_blink.py</c> 的产出位置）。</summary>
	private const string BlinkDirectoryName = "offline-blink";

	/// <summary>重键前的来源目录（模型自己的 Unit 键）。</summary>
	private const string SourceDirectoryName = "sectional";

	private const string ManifestFileName = "blink.json";

	public sealed record Result(bool Applied, int RemappedUnits, int AddedEntries, IReadOnlyList<string> Warnings)
	{
		public static Result Nothing { get; } = new(false, 0, 0, Array.Empty<string>());
	}

	/// <summary>
	/// 把 <c>offline-blink/</c> 下眨眼补丁的 Unit 键对齐到 <paramref name="overwriteDirectory"/> 的目标键。
	/// </summary>
	/// <param name="payloadDirectory">模型 payload 目录（含 <c>sectional/</c> 与 <c>offline-blink/</c>）。</param>
	/// <param name="overwriteDirectory">rekey 产物目录（含目标护甲的 Unit 键）。</param>
	public static async Task<Result> AlignAsync(string modelDirectory, string payloadDirectory,
		string overwriteDirectory, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(modelDirectory);
		ArgumentException.ThrowIfNullOrWhiteSpace(payloadDirectory);
		ArgumentException.ThrowIfNullOrWhiteSpace(overwriteDirectory);

		if (!Directory.Exists(overwriteDirectory)) return Result.Nothing;

		var scanner = new AdaptScanner();
		var reader = new AdaptPayloadReader();
		var warnings = new List<string>();
		var remappedUnits = 0;
		var addedEntries = 0;

		foreach (var blinkDirectory in ResolveBlinkDirectories(modelDirectory, payloadDirectory))
		{
			cancellationToken.ThrowIfCancellationRequested();
			var patches = Directory.GetFiles(blinkDirectory, "*.patch_*")
				.Where(IsTocPath)
				.OrderBy(path => path, StringComparer.Ordinal)
				.ToArray();
			if (patches.Length == 0) continue;
			var manifestPath = Path.Combine(blinkDirectory, ManifestFileName);

			foreach (var patchPath in patches)
			{
				cancellationToken.ThrowIfCancellationRequested();
				var blinkUnits = (await scanner.ScanEntriesAsync(patchPath, cancellationToken).ConfigureAwait(false))
					.Where(entry => entry.AssetKey.TypeId == UnitMeshReader.UnitTypeId)
					.ToArray();
				if (blinkUnits.Length == 0) continue;

				// 目标集合优先取同归档名的 Overwrite patch：跨归档的同 id 覆盖没有意义。
				var sameArchivePatch = Path.Combine(overwriteDirectory, Path.GetFileName(patchPath));
				var targetPatches = File.Exists(sameArchivePatch)
					? new[] { sameArchivePatch }
					: Directory.GetFiles(overwriteDirectory, "*.patch_*").Where(IsTocPath).ToArray();
				if (targetPatches.Length == 0) continue;

				var targets = await ReadUnitPayloadsAsync(targetPatches, scanner, reader, cancellationToken)
					.ConfigureAwait(false);
				if (targets.Count == 0) continue;
				var targetIds = targets.SelectMany(pair => pair.Value).ToHashSet();

				var stale = blinkUnits
					.Where(entry => !targetIds.Contains(entry.AssetKey.FileId))
					.ToArray();
				if (stale.Length == 0) continue;

				var sourcePath = Path.Combine(payloadDirectory, SourceDirectoryName, Path.GetFileName(patchPath));
				if (!File.Exists(sourcePath))
				{
					warnings.Add($"眨眼补丁 {Path.GetFileName(patchPath)} 找不到重键前来源（sectional 同名 patch），保留原样。");
					continue;
				}

				var sourceEntries = await scanner.ScanEntriesAsync(sourcePath, cancellationToken).ConfigureAwait(false);
				var sourceUnits = sourceEntries
					.Where(entry => entry.AssetKey.TypeId == UnitMeshReader.UnitTypeId)
					.ToDictionary(entry => entry.AssetKey.FileId);
				var sourcePayloads = new Dictionary<ulong, AdaptPayload>();
				foreach (var unit in sourceUnits.Values)
					sourcePayloads[unit.AssetKey.FileId] =
						await reader.ReadPayloadAsync(unit, cancellationToken).ConfigureAwait(false);

				var additions = new List<AdaptAddition>();
				var removed = new List<AdaptEntry>();
				var remap = new Dictionary<ulong, IReadOnlyList<ulong>>();
				foreach (var entry in stale)
				{
					if (!sourcePayloads.TryGetValue(entry.AssetKey.FileId, out var sourcePayload))
					{
						warnings.Add($"眨眼头件 0x{entry.AssetKey.FileId:x16} 在重键前来源里不存在，保留原样。");
						continue;
					}

					var signature = Hash(sourcePayload.TocData);
					if (!targets.TryGetValue(signature, out var mapped) || mapped.Count == 0)
					{
						warnings.Add($"眨眼头件 0x{entry.AssetKey.FileId:x16} 在目标护甲里找不到同内容 Unit，保留原样。");
						continue;
					}

					var blinkPayload = await reader.ReadPayloadAsync(entry, cancellationToken).ConfigureAwait(false);
					foreach (var fileId in mapped)
					{
						additions.Add(new AdaptAddition(
							new AdaptKey(UnitMeshReader.UnitTypeId, fileId),
							blinkPayload.TocData,
							blinkPayload.StreamData,
							blinkPayload.GpuResourceData,
							entry.Unknown1,
							entry.Unknown2,
							entry.Unknown3,
							entry.Unknown4));
					}

					removed.Add(entry);
					remap[entry.AssetKey.FileId] = mapped;

					if (mapped.Count > 1)
						warnings.Add($"眨眼头件 0x{entry.AssetKey.FileId:x16} 映射到 {mapped.Count} 个身形目标，已逐个写入。");
				}

				if (removed.Count == 0) continue;

				await RewriteAsync(patchPath, additions, removed, cancellationToken).ConfigureAwait(false);
				UpdateManifest(manifestPath, remap, patchPath);
				remappedUnits += remap.Count;
				addedEntries += additions.Count;
			}
		}

		if (remappedUnits == 0)
			return new Result(false, 0, 0, warnings);

		return new Result(true, remappedUnits, addedEntries, warnings);
	}

	private static bool IsTocPath(string path)
		=> !path.EndsWith(".stream", StringComparison.OrdinalIgnoreCase)
			&& !path.EndsWith(".gpu_resources", StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// 眨眼补丁的候选目录。方案 A 的眨眼产在<b>配套动画 Mod</b> 里（<c>[单骨架动画替换主动画](name)</c>），
	/// 和模型目录是兄弟，所以先看模型自身，再按 <see cref="ProfileNameAlignment"/> 找配套目录。
	/// </summary>
	private static IEnumerable<string> ResolveBlinkDirectories(string modelDirectory, string payloadDirectory)
	{
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var directory in new[]
		{
			Path.Combine(payloadDirectory, BlinkDirectoryName),
			Path.Combine(modelDirectory, BlinkDirectoryName),
		})
		{
			if (Directory.Exists(directory) && seen.Add(Path.GetFullPath(directory)))
				yield return directory;
		}

		var root = Path.GetDirectoryName(Path.GetFullPath(modelDirectory));
		if (root is null || !Directory.Exists(root)) yield break;
		var modelName = Path.GetFileName(modelDirectory);
		foreach (var candidate in Directory.GetDirectories(root).OrderBy(path => path, StringComparer.Ordinal))
		{
			var blink = Path.Combine(candidate, BlinkDirectoryName);
			if (!Directory.Exists(blink)) continue;
			if (!ProfileNameAlignment.TryAlign(modelName, Path.GetFileName(candidate), out _)) continue;
			if (seen.Add(Path.GetFullPath(blink))) yield return blink;
		}
	}

	private static async Task<Dictionary<string, List<ulong>>> ReadUnitPayloadsAsync(
		IEnumerable<string> patches, AdaptScanner scanner, AdaptPayloadReader reader, CancellationToken cancellationToken)
	{
		var result = new Dictionary<string, List<ulong>>(StringComparer.Ordinal);
		foreach (var patch in patches)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var entries = await scanner.ScanEntriesAsync(patch, cancellationToken).ConfigureAwait(false);
			foreach (var entry in entries.Where(item => item.AssetKey.TypeId == UnitMeshReader.UnitTypeId))
			{
				var payload = await reader.ReadPayloadAsync(entry, cancellationToken).ConfigureAwait(false);
				var signature = Hash(payload.TocData);
				if (!result.TryGetValue(signature, out var list))
					result[signature] = list = new List<ulong>();
				if (!list.Contains(entry.AssetKey.FileId)) list.Add(entry.AssetKey.FileId);
			}
		}
		return result;
	}

	private static async Task RewriteAsync(string patchPath, IReadOnlyList<AdaptAddition> additions,
		IReadOnlyList<AdaptEntry> removed, CancellationToken cancellationToken)
	{
		var directory = Path.GetDirectoryName(Path.GetFullPath(patchPath))!;
		var stage = Path.Combine(directory, ".blink-rekey-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(stage);
		try
		{
			await new AdaptWriter().WriteAsync(
				patchPath,
				stage,
				edits: Array.Empty<HD2ModAdaptation.PatchReconstruction.PatchUnitMeshEditResult>(),
				additionalEntries: additions,
				removedEntries: removed,
				overwriteExisting: true,
				preserveOriginalStream: true,
				cancellationToken: cancellationToken).ConfigureAwait(false);

			var name = Path.GetFileName(patchPath);
			foreach (var suffix in new[] { "", ".stream", ".gpu_resources" })
			{
				var produced = Path.Combine(stage, name + suffix);
				var target = patchPath + suffix;
				if (File.Exists(produced))
				{
					File.Move(produced, target, overwrite: true);
					continue;
				}

				// 写入器不会为「空 stream」产文件，但部署把三件套当一个整体看：
				// 缺 .stream 会让链接断掉（旧文件的符号链接直接失效）。
				if (suffix == ".stream")
				{
					File.WriteAllBytes(target, Array.Empty<byte>());
					continue;
				}

				if (File.Exists(target)) File.Delete(target);
			}
		}
		finally
		{
			if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
		}
	}

	private static void UpdateManifest(string manifestPath, IReadOnlyDictionary<ulong, IReadOnlyList<ulong>> remap,
		string patchPath)
	{
		if (!File.Exists(manifestPath)) return;

		JsonObject root;
		try
		{
			root = JsonNode.Parse(File.ReadAllText(manifestPath)) as JsonObject ?? new JsonObject();
		}
		catch (JsonException)
		{
			return;
		}

		if (root["headUnits"] is JsonArray heads)
		{
			foreach (var node in heads)
			{
				if (node is not JsonObject head) continue;
				if (!TryParseFileId(head["fileId"]?.GetValue<string>(), out var fileId)) continue;
				if (!remap.TryGetValue(fileId, out var targets) || targets.Count == 0) continue;
				head["fileId"] = Hex(targets[0]);
				head["rekeyedFileIds"] = new JsonArray(targets
					.Select(id => JsonValue.Create(Hex(id)))
					.Where(value => value is not null)
					.ToArray());
			}
		}

		if (root["files"] is JsonObject files)
		{
			foreach (var suffix in new[] { "", ".stream", ".gpu_resources" })
			{
				var path = patchPath + suffix;
				var key = Path.GetFileName(patchPath) + suffix;
				if (File.Exists(path))
					files[key] = Hash(File.ReadAllBytes(path));
			}
		}

		File.WriteAllText(manifestPath, root.ToJsonString(new JsonSerializerOptions
		{
			WriteIndented = true,
			Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
		}));
	}

	private static bool TryParseFileId(string? text, out ulong fileId)
	{
		fileId = 0;
		return !string.IsNullOrWhiteSpace(text)
			&& ulong.TryParse(text, System.Globalization.NumberStyles.HexNumber,
				System.Globalization.CultureInfo.InvariantCulture, out fileId);
	}

	private static string Hex(ulong fileId)
		=> fileId.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);

	private static string Hash(byte[] data)
		=> Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}
