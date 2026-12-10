using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HD2ModCore.Application;
using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure;

// 作用：将单个 mod 目录内同 hex 的 patch 文件按原编号规整为 patch_0..N，sidecar 跟随 base patch。
// Purpose: Normalizes patch files inside one mod directory to patch_0..N per archive hex, keeping sidecars with their base patch.
internal sealed class PatchFileNormalizer
{
	private readonly IPatchFileNameParser _parser;
	private sealed record PlannedMove(string Source, string Destination);
	private sealed record PreparedJson(string Path, byte[] Bytes, byte[] OriginalBytes);

	public PatchFileNormalizer(IPatchFileNameParser parser)
	{
		_parser = parser ?? throw new ArgumentNullException(nameof(parser));
	}

	public void NormalizeDirectory(string directoryPath, CancellationToken cancellationToken = default)
	{
		if (!Directory.Exists(directoryPath))
		{
			return;
		}

		var files = Directory.EnumerateFiles(directoryPath, "*", SearchOption.TopDirectoryOnly)
			.Select(path => new { Path = path, Name = Path.GetFileName(path), Parsed = TryParse(path) })
			.Where(x => x.Parsed is not null)
			.Select(x => (x.Path, x.Name, Info: x.Parsed!))
			.ToList();

		var plannedMoves = new List<PlannedMove>();
		var renamedFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var hexGroup in files.GroupBy(x => x.Info.ArchiveHex16, StringComparer.OrdinalIgnoreCase))
		{
			cancellationToken.ThrowIfCancellationRequested();
			var orderedBaseIndexes = hexGroup
				.Where(x => x.Info.SidecarKind == PatchSidecarKind.Base)
				.Select(x => x.Info.PatchIndex)
				.Distinct()
				.OrderBy(x => x)
				.ToList();

			var sourceToNormalized = orderedBaseIndexes
				.Select((source, normalized) => new { source, normalized })
				.ToDictionary(x => x.source, x => x.normalized);

			foreach (var file in hexGroup.OrderBy(x => x.Info.PatchIndex).ThenBy(x => x.Info.SidecarKind))
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (!sourceToNormalized.TryGetValue(file.Info.PatchIndex, out var normalizedIndex))
				{
					continue;
				}

				var desiredName = BuildFileName(file.Info.ArchiveHex16, normalizedIndex, file.Info.SidecarKind);
				if (string.Equals(file.Name, desiredName, StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}

				plannedMoves.Add(new PlannedMove(file.Path, Path.Combine(directoryPath, desiredName)));
				renamedFiles[file.Name] = desiredName;
			}
		}

		if (plannedMoves.Count == 0)
		{
			ValidateIndependentAnimationConsumers(directoryPath);
			return;
		}

		// Validate the complete post-rename layout before touching any source file. A bad
		// consumer/report must leave the original sparse names intact and be retryable.
		var futureFiles = Directory.EnumerateFiles(directoryPath, "*", SearchOption.TopDirectoryOnly)
			.ToDictionary(path => Path.GetFileName(path)!, path => path, StringComparer.OrdinalIgnoreCase);
		foreach (var move in plannedMoves)
		{
			var sourceName = Path.GetFileName(move.Source);
			var destinationName = Path.GetFileName(move.Destination);
			if (!futureFiles.Remove(sourceName)) throw new InvalidDataException("待规整 Patch 源文件已变化：" + sourceName);
			if (futureFiles.ContainsKey(destinationName)) throw new InvalidDataException("Patch 规整目标已被占用：" + destinationName);
			futureFiles[destinationName] = move.Source;
		}
		var preparedJson = PrepareIndependentAnimationReferences(directoryPath, renamedFiles, cancellationToken);
		var metadataOverride = preparedJson.FirstOrDefault(item =>
			string.Equals(Path.GetFileName(item.Path), "independent-animation.json", StringComparison.OrdinalIgnoreCase))?.Bytes;
		var reportOverride = preparedJson.FirstOrDefault(item =>
			string.Equals(Path.GetFileName(item.Path), "build-report.json", StringComparison.OrdinalIgnoreCase))?.Bytes;
		ValidateIndependentAnimationConsumers(directoryPath, futureFiles, metadataOverride, reportOverride);

		var completedMoves = new List<PlannedMove>();
		var writtenJson = new List<PreparedJson>();
		try
		{
			foreach (var move in plannedMoves)
			{
				cancellationToken.ThrowIfCancellationRequested();
				MoveViaTemp(move.Source, move.Destination);
				completedMoves.Add(move);
			}
			foreach (var item in preparedJson)
			{
				cancellationToken.ThrowIfCancellationRequested();
				writtenJson.Add(item);
				WriteJsonBytesAtomically(item.Path, item.Bytes, cancellationToken);
			}
			ValidateIndependentAnimationConsumers(directoryPath);
		}
		catch
		{
			Exception? rollbackFailure = null;
			foreach (var item in writtenJson.AsEnumerable().Reverse())
			{
				try { WriteJsonBytesAtomically(item.Path, item.OriginalBytes, CancellationToken.None); }
				catch (Exception error) { rollbackFailure = error; }
			}
			foreach (var move in completedMoves.AsEnumerable().Reverse())
			{
				try { MoveViaTemp(move.Destination, move.Source); }
				catch (Exception error) { rollbackFailure = error; }
			}
			if (rollbackFailure is not null)
				throw new InvalidOperationException("Patch 规整失败且回滚未完成；请保留目录检查。", new AggregateException(rollbackFailure));
			throw;
		}
	}

	private static List<PreparedJson> PrepareIndependentAnimationReferences(string directoryPath,
		IReadOnlyDictionary<string, string> renamedFiles, CancellationToken cancellationToken)
	{
		var metadataPath = Path.Combine(directoryPath, "independent-animation.json");
		var reportPath = Path.Combine(directoryPath, "build-report.json");
		byte[]? metadataBytes = null;
		byte[]? metadataOriginal = null;
		byte[]? reportOriginal = null;
		JsonNode? report = null;
		var reportChanged = false;
		if (File.Exists(metadataPath))
		{
			cancellationToken.ThrowIfCancellationRequested();
			metadataOriginal = File.ReadAllBytes(metadataPath);
			var metadata = JsonNode.Parse(metadataOriginal) ?? throw new InvalidDataException("独立骨架元数据不是有效 JSON。");
			if (RewriteReferences(metadata, renamedFiles))
				metadataBytes = SerializeJson(metadata);
		}
		if (File.Exists(reportPath))
		{
			cancellationToken.ThrowIfCancellationRequested();
			reportOriginal = File.ReadAllBytes(reportPath);
			report = JsonNode.Parse(reportOriginal) ?? throw new InvalidDataException("独立骨架构建报告不是有效 JSON。");
			reportChanged = RewriteReferences(report, renamedFiles);
			if (metadataBytes is not null)
				reportChanged |= UpdateMetadataHash(report, metadataBytes);
		}

		var prepared = new List<PreparedJson>();
		if (metadataBytes is not null)
			prepared.Add(new PreparedJson(metadataPath, metadataBytes, metadataOriginal!));
		if (reportChanged && report is not null)
			prepared.Add(new PreparedJson(reportPath, SerializeJson(report), reportOriginal!));
		return prepared;
	}

	private static bool RewriteReferences(JsonNode? node, IReadOnlyDictionary<string, string> renamedFiles)
	{
		var changed = false;
		switch (node)
		{
			case JsonObject obj:
				foreach (var property in obj.ToArray())
				{
					if (property.Value is JsonValue scalar && scalar.TryGetValue<string>(out var text)
						&& renamedFiles.TryGetValue(text, out var replacement))
					{
						obj[property.Key] = JsonValue.Create(replacement);
						changed = true;
					}
					else
					{
						changed |= RewriteReferences(property.Value, renamedFiles);
					}
				}
				break;
			case JsonArray array:
				for (var index = 0; index < array.Count; index++)
				{
					if (array[index] is JsonValue scalar && scalar.TryGetValue<string>(out var text)
						&& renamedFiles.TryGetValue(text, out var replacement))
					{
						array[index] = JsonValue.Create(replacement);
						changed = true;
					}
					else
					{
						changed |= RewriteReferences(array[index], renamedFiles);
					}
				}
				break;
		}
		return changed;
	}

	private static bool UpdateMetadataHash(JsonNode? report, byte[] metadataBytes)
	{
		if (report is not JsonObject root || !root.TryGetPropertyValue("files", out var files) || files is not JsonArray rows)
			return false;
		var hash = HashBytes(metadataBytes);
		foreach (var row in rows)
		{
			if (row is not JsonObject file
				|| !file.TryGetPropertyValue("name", out var nameNode)
				|| nameNode?.GetValue<string>() is not string name
				|| !string.Equals(name, "independent-animation.json", StringComparison.OrdinalIgnoreCase)) continue;
			file["sha256"] = hash;
			return true;
		}
		return false;
	}

	private static byte[] SerializeJson(JsonNode document)
		=> new UTF8Encoding(false).GetBytes(document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

	private static string HashBytes(byte[] bytes)
		=> Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

	private static void ValidateIndependentAnimationConsumers(string directoryPath,
		IReadOnlyDictionary<string, string>? futureFiles = null, byte[]? metadataOverride = null, byte[]? reportOverride = null)
	{
		var files = futureFiles ?? Directory.EnumerateFiles(directoryPath, "*", SearchOption.TopDirectoryOnly)
			.ToDictionary(path => Path.GetFileName(path)!, path => path, StringComparer.OrdinalIgnoreCase);
		var metadataPath = Path.Combine(directoryPath, "independent-animation.json");
		if (metadataOverride is null && !File.Exists(metadataPath)) return;
		using var metadataDocument = JsonDocument.Parse(metadataOverride ?? File.ReadAllBytes(metadataPath));
		var metadata = metadataDocument.RootElement;
		var referenceNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var key in new[] { "extraSkeletonPatch", "profilePatch", "autoLuaPatch" })
		{
			if (!metadata.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) continue;
			var name = value.GetString();
			if (string.IsNullOrWhiteSpace(name) || Path.GetFileName(name) != name
				|| !files.TryGetValue(name, out var path) || !File.Exists(path))
				throw new InvalidDataException($"独立骨架元数据消费者缺失或文件名无效：{key}={name}");
			referenceNames[key] = name;
		}
		if (!referenceNames.ContainsKey("extraSkeletonPatch") || !referenceNames.ContainsKey("profilePatch"))
			throw new InvalidDataException("独立骨架元数据缺少 extraSkeletonPatch/profilePatch 消费者。");

		var reportPath = Path.Combine(directoryPath, "build-report.json");
		if (reportOverride is null && !File.Exists(reportPath)) return;
		using var reportDocument = JsonDocument.Parse(reportOverride ?? File.ReadAllBytes(reportPath));
		var report = reportDocument.RootElement;
		var reportedFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var file in report.GetProperty("files").EnumerateArray())
		{
			var name = file.GetProperty("name").GetString();
			var sha = file.GetProperty("sha256").GetString();
			if (string.IsNullOrWhiteSpace(name) || Path.GetFileName(name) != name
				|| string.IsNullOrWhiteSpace(sha) || !reportedFiles.TryAdd(name, sha))
				throw new InvalidDataException("独立骨架消费者报告文件名无效或重复。");
			if (!files.TryGetValue(name, out var path) || !File.Exists(path))
				throw new InvalidDataException("独立骨架消费者文件缺失：" + name);
			var actualHash = metadataOverride is not null
				&& string.Equals(name, "independent-animation.json", StringComparison.OrdinalIgnoreCase)
				? HashBytes(metadataOverride)
				: HashFile(path);
			if (!actualHash.Equals(sha, StringComparison.OrdinalIgnoreCase))
				throw new InvalidDataException("独立骨架消费者文件 SHA 不匹配：" + name);
		}
		foreach (var (key, name) in referenceNames)
			if (!reportedFiles.ContainsKey(name))
				throw new InvalidDataException($"独立骨架报告没有登记元数据消费者：{key}={name}");
		if (report.TryGetProperty("independentResources", out var resources) && resources.ValueKind == JsonValueKind.Object)
			foreach (var (key, name) in referenceNames)
			{
				if (!resources.TryGetProperty(key, out var value) || value.GetString() != name)
					throw new InvalidDataException($"独立骨架报告与元数据消费者不一致：" + key);
			}
	}

	private static string HashFile(string path)
	{
		using var stream = File.OpenRead(path);
		return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
	}

	private static void WriteJsonBytesAtomically(string path, byte[] bytes, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var tempPath = path + ".hd2tmp-" + Guid.NewGuid().ToString("N");
		var attributes = File.GetAttributes(path);
		try
		{
			if ((attributes & FileAttributes.ReadOnly) != 0)
				File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
			File.WriteAllBytes(tempPath, bytes);
			File.Move(tempPath, path, overwrite: true);
		}
		finally
		{
			if (File.Exists(tempPath)) File.Delete(tempPath);
			if ((attributes & FileAttributes.ReadOnly) != 0 && File.Exists(path))
				File.SetAttributes(path, attributes);
		}
	}

	private PatchFileNameInfo? TryParse(string path)
		=> _parser.TryParse(Path.GetFileName(path), out var info) ? info : null;

	private static string BuildFileName(string hex, int index, PatchSidecarKind kind)
	{
		var suffix = kind switch
		{
			PatchSidecarKind.Base => string.Empty,
			PatchSidecarKind.Stream => ".stream",
			PatchSidecarKind.GpuResources => ".gpu_resources",
			_ => string.Empty,
		};

		return $"{hex}.patch_{index}{suffix}";
	}

	private static void MoveViaTemp(string sourcePath, string destinationPath)
	{
		if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destinationPath), StringComparison.OrdinalIgnoreCase))
		{
			return;
		}

		var tempPath = sourcePath + ".hd2tmp-" + Guid.NewGuid().ToString("N");
		if (File.Exists(destinationPath)) throw new IOException("Patch 规整目标已被占用：" + destinationPath);
		File.Move(sourcePath, tempPath);
		try
		{
			File.Move(tempPath, destinationPath);
		}
		catch
		{
			if (File.Exists(tempPath)) File.Move(tempPath, sourcePath);
			throw;
		}
	}
}