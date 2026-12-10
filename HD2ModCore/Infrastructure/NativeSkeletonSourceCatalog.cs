using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure;

/// <param name="Model">可以登记进工作区的素体定义；件表就是它改写的那套原生装备。</param>
/// <param name="BaseItemId">被改写的原生护甲（或头盔/披风）ItemId，用来确认来源身份与显示类型。</param>
/// <param name="ModDirectory">产出它的 Mod 目录（只读，用于诊断）。</param>
public sealed record NativeSkeletonSource(
	RuntimeArmorRegistryModel Model,
	uint BaseItemId,
	string ModDirectory);

/// <summary>
/// 一次"从 Mod 库找原生骨架来源"的结果。
/// <para>
/// <see cref="Usable"/> 为 false 时<b>不允许据此删除任何已登记的原生骨架来源</b>：
/// 资产索引缺失、库目录读不出来，都只能说明"这次没看清"，不能说明"这些 Mod 没了"。
/// </para>
/// </summary>
public sealed record NativeSkeletonSourceScan(
	IReadOnlyList<NativeSkeletonSource> Sources,
	IReadOnlyList<string> SeenKeys,
	IReadOnlyList<string> FailedKeys,
	string? BlockedReason)
{
	public static readonly NativeSkeletonSourceScan Unusable = new([], [], [], null);

	public static NativeSkeletonSourceScan Blocked(string reason) => new([], [], [], reason);

	public bool Usable => BlockedReason is null;
}

/// <summary>
/// 把"直接改写原生护甲 unit 的 Mod"（原生骨架转换产物，如 <c>转换2</c>）识别成护甲映射的视觉来源。
/// <para>
/// <b>为什么需要它。</b>这类 Mod 没有 <c>custom-model.json</c>：它不新建 Unit，而是把自己的网格
/// 直接写进某套原生护甲（例如 O-3「自由之魂」）的 Unit ID 上。护甲映射页的视觉来源此前只列
/// 「原生护甲目录」和「自定义素体」，于是用户在来源里找不到「转换2」这一项——他只能凭记忆
/// 认出它替换的是 O-3，映射功能等于缺失。
/// </para>
/// <para>
/// <b>怎么做。</b>扫描 Mod 载荷里的 Unit 键，全部能归到<b>同一套</b>原生装备（同一 <c>(dlc, set)</c>）
/// 时，就登记一份"来源物品 = 那套原生护甲、件表 = 那套原生件"的素体。映射编译走
/// <see cref="WardrobeLinkCompiler"/> 的既有分支（素体没有自定义 Unit 时用模板护甲），
/// 运行时的行为与"映射到 O-3"完全一致，不需要改协议或运行时。
/// </para>
/// <para>
/// <b>不猜。</b>Unit 归不到原生装备（自定义 Unit）、跨了多套装备、或有文件读不出来时，
/// 这个 Mod 不登记；已经登记的也只在"库确实扫到了、它确实不再符合"时才移除。
/// </para>
/// </summary>
public static class NativeSkeletonSourceCatalog
{
	/// <summary>原生骨架来源的模型键前缀；工作区对账靠它区分"这不是 custom-model.json 产物"。</summary>
	public const string ModelKeyPrefix = "native-skel-";

	private const ulong UnitTypeId = 0xe0a48d0be9a7453f;
	private const string DefinitionFileName = "custom-model.json";
	private const string SingleBindFileName = "single-hd2-bind.json";
	private const string LegacyManifestFileName = "source-skeleton.json";

	// 只缓存"这个 patch 文件里有哪些 Unit"。键含长度与最后写入时间，文件一变就重读。
	private static readonly ConcurrentDictionary<string, (string Stamp, ulong[] Units)> UnitCache =
		new(StringComparer.OrdinalIgnoreCase);

	/// <summary>是不是本类登记的原生骨架来源。</summary>
	public static bool IsNativeModelKey(string? key)
		=> !string.IsNullOrEmpty(key) && key.StartsWith(ModelKeyPrefix, StringComparison.Ordinal);

	public static async ValueTask<NativeSkeletonSourceScan> ScanAsync(
		StoragePaths paths,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(paths);
		var mods = paths.ModsDirectory;
		if (string.IsNullOrWhiteSpace(mods) || !Directory.Exists(mods))
			return NativeSkeletonSourceScan.Blocked("Mod 库目录不存在，本次不扫描原生骨架来源。");

		GameDataAuthoritySnapshot? authority;
		try
		{
			authority = await ArmorAuthorityIndexReader.TryReadAsync(paths, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception exception) when (exception is IOException
			or UnauthorizedAccessException
			or Microsoft.Data.Sqlite.SqliteException)
		{
			return NativeSkeletonSourceScan.Blocked("资产索引读不出来：" + exception.Message);
		}
		if (authority is null || authority.Kits.Count == 0)
			return NativeSkeletonSourceScan.Blocked("资产索引缺失或为空，无法判断原生骨架 Mod 替换的是哪套装备。");

		return await ScanAsync(authority, mods, paths.LibraryPath, cancellationToken).ConfigureAwait(false);
	}

	internal static async ValueTask<NativeSkeletonSourceScan> ScanAsync(
		GameDataAuthoritySnapshot authority,
		string modsDirectory,
		string? libraryPath,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(authority);
		if (string.IsNullOrWhiteSpace(modsDirectory) || !Directory.Exists(modsDirectory))
			return NativeSkeletonSourceScan.Blocked("Mod 库目录不存在，本次不扫描原生骨架来源。");

		string[] directories;
		try
		{
			directories = Directory.GetDirectories(modsDirectory);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return NativeSkeletonSourceScan.Blocked("Mod 库目录读不出来：" + exception.Message);
		}

		var libraryNames = ReadLibraryNames(libraryPath);
		var owners = BuildUnitOwners(authority);
		var sources = new List<NativeSkeletonSource>();
		var seen = new List<string>();
		var failed = new List<string>();
		foreach (var directory in directories.OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
		{
			cancellationToken.ThrowIfCancellationRequested();
			var directoryName = Path.GetFileName(directory);
			if (directoryName.StartsWith(".", StringComparison.Ordinal)) continue;

			var identity = ReadModIdentity(directory);
			var key = BuildModelKey(identity, directoryName);
			seen.Add(key);

			// 自定义素体 / 单骨架 / 旧原生骨架路线都有自己的登记方式，不能重复登记成模板来源。
			if (HasDefinition(directory)) continue;

			ulong[] units;
			try
			{
				units = await CollectUnitsAsync(directory, cancellationToken).ConfigureAwait(false);
			}
			catch (Exception exception) when (exception is IOException
				or UnauthorizedAccessException
				or InvalidDataException)
			{
				failed.Add(key);
				continue;
			}
			if (units.Length == 0) continue;

			var ownerKits = new List<GameDataAuthorityKit>();
			var native = true;
			foreach (var unit in units)
			{
				if (!owners.TryGetValue(unit, out var kits))
				{
					// 有 Unit 不在原生装备表里 ⇒ 这是自定义 Unit 的模型，不属于"原生骨架来源"。
					native = false;
					break;
				}
				foreach (var kit in kits)
					if (!ownerKits.Any(existing => existing.ItemId == kit.ItemId)) ownerKits.Add(kit);
			}
			if (!native || ownerKits.Count == 0) continue;

			// 跨多套装备（同一 Mod 改了不止一套）无法用单一条来源表达，宁可不出现在来源里，
			// 也不要把两套的件混进同一份素体——那会在映射时把不相干的槽位一起换掉。
			var groups = ownerKits.Select(kit => (kit.DlcId, kit.SetId)).Distinct().ToArray();
			if (groups.Length != 1) continue;

			var pieces = BuildPieces(ownerKits);
			if (pieces.Count == 0) continue;
			var baseKit = ownerKits
				.OrderBy(kit => kit.Kind == GameDataEquipmentKitKind.Armor ? 0 : 1)
				.ThenBy(kit => kit.ItemId)
				.First();
			var name = LookupName(libraryNames, directoryName)
				?? identity.Name
				?? directoryName;
			sources.Add(new NativeSkeletonSource(
				new RuntimeArmorRegistryModel(key, baseKit.ItemId, pieces, name),
				baseKit.ItemId,
				directory));
		}

		return new NativeSkeletonSourceScan(sources, seen, failed, null);
	}

	private static Dictionary<ulong, List<GameDataAuthorityKit>> BuildUnitOwners(GameDataAuthoritySnapshot authority)
	{
		var owners = new Dictionary<ulong, List<GameDataAuthorityKit>>();
		foreach (var kit in authority.Kits)
		foreach (var piece in kit.Pieces)
		{
			if (piece.UnitAssetKey.TypeId != UnitTypeId || piece.UnitAssetKey.FileId == 0) continue;
			if (!owners.TryGetValue(piece.UnitAssetKey.FileId, out var kits))
				owners[piece.UnitAssetKey.FileId] = kits = [];
			if (!kits.Any(existing => existing.ItemId == kit.ItemId)) kits.Add(kit);
		}
		return owners;
	}

	/// <summary>
	/// 来源的件表：被改写的那几套 kit 的全部 Unit 件。
	/// <para>
	/// 用<b>整套</b>而不是"只被打过的 Unit"：只改躯干的 Mod 作为来源时，其余部位应保持这套
	/// 原生护甲本来的样子，而不是因为来源缺槽位把目标件全部隐藏。
	/// </para>
	/// </summary>
	private static IReadOnlyList<RuntimeArmorRegistryModelPiece> BuildPieces(
		IReadOnlyList<GameDataAuthorityKit> kits)
	{
		var pieces = new List<RuntimeArmorRegistryModelPiece>();
		var keys = new HashSet<(uint Body, uint Slot, uint PieceType)>();
		foreach (var kit in kits
			.OrderBy(item => item.Kind == GameDataEquipmentKitKind.Armor ? 0 : 1)
			.ThenBy(item => item.ItemId))
		foreach (var piece in kit.Pieces)
		{
			if (piece.UnitAssetKey.TypeId != UnitTypeId || piece.UnitAssetKey.FileId == 0) continue;
			// 素体件表表达不了披风槽：读取时 `NormalizeLegacyHelmetSlots` 会把 body=Any 的
			// slot 1 当成旧版头盔挪到 slot 0，和真正的头盔件撞车（后者被去重丢掉）。
			// 单骨架素体同样不带 slot 1；这里保持一致，披风由原生件保留原样。
			if (piece.Slot == 1) continue;
			var body = RawBodyCode(piece.BodyVariant);
			if (!keys.Add((body, piece.Slot, piece.PieceType))) continue;
			pieces.Add(new RuntimeArmorRegistryModelPiece(
				body,
				piece.UnitAssetKey.FileId.ToString("x16", CultureInfo.InvariantCulture),
				piece.Slot,
				piece.PieceType));
		}
		return pieces;
	}

	/// <summary>注册表件表用的原始编码：0=Stocky、1=Slim、3=Any（见 <see cref="RuntimeArmorRegistryModelPiece"/>）。</summary>
	private static uint RawBodyCode(HD2ModAdaptation.Analysis.UnitMeshBodyVariant variant) => variant switch
	{
		HD2ModAdaptation.Analysis.UnitMeshBodyVariant.Slim => 1u,
		HD2ModAdaptation.Analysis.UnitMeshBodyVariant.Stocky => 0u,
		HD2ModAdaptation.Analysis.UnitMeshBodyVariant.Any => 3u,
		_ => 3u,
	};

	private static bool HasDefinition(string directory)
		=> ExistsInPayload(directory, DefinitionFileName)
			|| ExistsInPayload(directory, SingleBindFileName)
			|| ExistsInPayload(directory, LegacyManifestFileName)
			|| File.Exists(Path.Combine(directory, DefinitionFileName));

	private static bool ExistsInPayload(string directory, string fileName)
		=> ModNodePayloadLayout.EnumeratePayloadDirectories(directory)
			.Any(payload => File.Exists(Path.Combine(payload, fileName)));

	/// <summary>扫描这个 Mod 载荷里的 Unit 键；文件没变时直接复用上次结果。</summary>
	private static async ValueTask<ulong[]> CollectUnitsAsync(string directory, CancellationToken cancellationToken)
	{
		var parser = new PatchFileNameParser();
		var files = new List<string>();
		foreach (var payload in ModNodePayloadLayout.EnumeratePayloadDirectories(directory))
		{
			if (!Directory.Exists(payload)) continue;
			foreach (var path in Directory.EnumerateFiles(payload, "*.patch_*", SearchOption.TopDirectoryOnly))
			{
				if (!parser.TryParse(Path.GetFileName(path), out var info)
					|| info!.SidecarKind != PatchSidecarKind.Base) continue;
				files.Add(path);
			}
		}
		if (files.Count == 0) return [];

		var stamp = string.Join("|", files
			.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
			.Select(path =>
			{
				var file = new FileInfo(path);
				return $"{file.FullName}:{file.Length}:{file.LastWriteTimeUtc.Ticks}";
			}));
		var cacheKey = Path.GetFullPath(directory);
		if (UnitCache.TryGetValue(cacheKey, out var cached)
			&& string.Equals(cached.Stamp, stamp, StringComparison.Ordinal)) return cached.Units;

		var scanner = new PatchTocScanner();
		var units = new HashSet<ulong>();
		foreach (var path in files)
		{
			var entries = await scanner.ScanEntriesAsync(path, cancellationToken).ConfigureAwait(false);
			foreach (var entry in entries)
				if (entry.AssetKey.TypeId == UnitTypeId && entry.AssetKey.FileId != 0)
					units.Add(entry.AssetKey.FileId);
		}
		var result = units.Order().ToArray();
		UnitCache[cacheKey] = (stamp, result);
		return result;
	}

	private static (string? Id, string? Name) ReadModIdentity(string directory)
	{
		var path = Path.Combine(directory, ".hd2modmanager-mod.json");
		if (!File.Exists(path)) return (null, null);
		try
		{
			using var document = JsonDocument.Parse(File.ReadAllText(path));
			if (document.RootElement.ValueKind != JsonValueKind.Object) return (null, null);
			var id = document.RootElement.TryGetProperty("id", out var idElement)
				&& idElement.ValueKind == JsonValueKind.String
					? idElement.GetString()
					: null;
			var name = document.RootElement.TryGetProperty("name", out var nameElement)
				&& nameElement.ValueKind == JsonValueKind.String
					? nameElement.GetString()
					: null;
			return (string.IsNullOrWhiteSpace(id) ? null : id.Trim(),
				string.IsNullOrWhiteSpace(name) ? null : name.Trim());
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			return (null, null);
		}
	}

	private static string BuildModelKey((string? Id, string? Name) identity, string directoryName)
	{
		// 优先用库里的 Mod id：Mod 改名不会换 key，映射不会因此断掉。
		var token = identity.Id;
		if (string.IsNullOrWhiteSpace(token))
		{
			var bytes = System.Security.Cryptography.SHA256.HashData(
				System.Text.Encoding.UTF8.GetBytes(directoryName.ToLowerInvariant()));
			token = Convert.ToHexString(bytes)[..16].ToLowerInvariant();
		}
		var clean = new string(token
			.Where(character => char.IsLetterOrDigit(character) || character is '-' or '_')
			.ToArray());
		if (clean.Length > 40) clean = clean[..40];
		return ModelKeyPrefix + (clean.Length == 0 ? "unknown" : clean);
	}

	private static IReadOnlyDictionary<string, string> ReadLibraryNames(string? libraryPath)
	{
		var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		if (string.IsNullOrWhiteSpace(libraryPath) || !File.Exists(libraryPath)) return names;
		try
		{
			using var document = JsonDocument.Parse(File.ReadAllText(libraryPath));
			if (!document.RootElement.TryGetProperty("nodes", out var nodes)) return names;
			if (nodes.ValueKind != JsonValueKind.Object) return names;
			foreach (var node in nodes.EnumerateObject())
			{
				if (node.Value.ValueKind != JsonValueKind.Object) continue;
				if (!node.Value.TryGetProperty("relativePath", out var path)
					|| path.ValueKind != JsonValueKind.String) continue;
				if (!node.Value.TryGetProperty("metadata", out var metadata)
					|| metadata.ValueKind != JsonValueKind.Object
					|| !metadata.TryGetProperty("name", out var name)
					|| name.ValueKind != JsonValueKind.String) continue;
				var relative = path.GetString();
				var display = name.GetString();
				if (string.IsNullOrWhiteSpace(relative) || string.IsNullOrWhiteSpace(display)) continue;
				names[relative.Trim().Replace('\\', '/')] = display.Trim();
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			// 名字只用于显示；读不出来就退回目录名，不影响识别本身。
		}
		return names;
	}

	private static string? LookupName(IReadOnlyDictionary<string, string> names, string directoryName)
		=> names.TryGetValue(directoryName, out var name) ? name : null;
}
