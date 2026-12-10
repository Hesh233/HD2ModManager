using System.Buffers.Binary;
using HD2ModAdaptation.Analysis;
using HD2ModAdaptation.PatchReconstruction.UnitMesh;
using HD2ModCore.Domain;
using HD2ModCore.Infrastructure;

namespace HD2ModCore.Tests;

/// <summary>
/// 原生骨架来源（直接改写原生护甲 unit 的 Mod，如「转换2」）必须出现在护甲映射的视觉来源里。
/// <para>
/// 这类 Mod 没有 <c>custom-model.json</c>，以前映射页完全看不到它；扫描器按"它改写的 Unit
/// 全部属于同一套原生装备"来判定，并用那套原生件当模板。判定之外的 Mod（自定义 Unit、
/// 跨多套、自带素体文件）一律不登记——来源错比来源少更难查。
/// </para>
/// </summary>
public sealed class NativeSkeletonSourceCatalogTests
{
	private static readonly ulong UnitType = PatchUnitMeshReader.UnitTypeId;

	private static GameDataAuthorityPiece Piece(uint slot, ulong unit, UnitMeshBodyVariant body = UnitMeshBodyVariant.Any)
		=> new(
			RawBodyType: body == UnitMeshBodyVariant.Stocky ? 0u : 1u,
			BodyVariant: body,
			Slot: slot,
			PartKind: slot == 0 ? UnitMeshPartKind.Helmet : UnitMeshPartKind.Torso,
			PieceType: 0,
			Weight: 0,
			ToneVariations: 0,
			UnitAssetKey: new AssetKey(UnitType, unit),
			Resources: Array.Empty<GameDataAuthorityResourceReference>());

	private static GameDataAuthorityKit Kit(
		uint itemId,
		GameDataEquipmentKitKind kind,
		uint dlcId,
		uint setId,
		string name,
		params GameDataAuthorityPiece[] pieces)
		=> new(itemId, dlcId, setId, kind, $"archive{itemId:x8}", name, pieces);

	private static GameDataAuthoritySnapshot Snapshot(params GameDataAuthorityKit[] kits)
		=> new(
			GameDataAuthoritySourceKind.IndexDatabase,
			"asset-index.sqlite",
			"fingerprint",
			DateTimeOffset.UnixEpoch,
			kits,
			Array.Empty<CoreIssue>());

	/// <summary>写一个只有 TOC 的 patch 文件：numTypes=0 时条目紧跟在 60 字节头后面。</summary>
	private static void WritePatch(string directory, params ulong[] units)
	{
		Directory.CreateDirectory(directory);
		var data = new byte[60 + units.Length * 80];
		BinaryPrimitives.WriteUInt32LittleEndian(data, 0xf0000011);
		BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 0);
		BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), (uint)units.Length);
		for (var index = 0; index < units.Length; index++)
		{
			var offset = 60 + index * 80;
			BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(offset), units[index]);
			BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(offset + 8), UnitType);
		}
		File.WriteAllBytes(Path.Combine(directory, "0badc0de00000000.patch_0"), data);
	}

	private static string NewLibrary()
	{
		var root = Directory.CreateTempSubdirectory("HD2-native-source-").FullName;
		return root;
	}

	[Fact]
	public async Task Scan_RegistersModThatRewritesOneNativeSet()
	{
		var mods = NewLibrary();
		try
		{
			var armor = Kit(100, GameDataEquipmentKitKind.Armor, dlcId: 7, setId: 70, "TG-8",
				Piece(1, 0xa1),
				Piece(2, 0xa2),
				Piece(8, 0xa8, UnitMeshBodyVariant.Slim));
			var helmet = Kit(101, GameDataEquipmentKitKind.Helmet, dlcId: 7, setId: 70, "TG-8",
				Piece(0, 0xb0),
				Piece(1, 0xb1));
			var mod = Path.Combine(mods, "转换2");
			WritePatch(mod, 0xa1, 0xa2, 0xa8, 0xb0);
			File.WriteAllText(Path.Combine(mod, ".hd2modmanager-mod.json"),
				"""{"schema":"hd2mod.mod/1","id":"3dbc04e5f7d242ffa1f55faf8fd88dfe","name":"转换2"}""");

			var scan = await NativeSkeletonSourceCatalog.ScanAsync(
				Snapshot(armor, helmet), mods, libraryPath: null);

			var source = Assert.Single(scan.Sources);
			Assert.True(scan.Usable);
			Assert.Equal("native-skel-3dbc04e5f7d242ffa1f55faf8fd88dfe", source.Model.Key);
			Assert.Equal("转换2", source.Model.Name);
			Assert.Equal(100u, source.BaseItemId);
			Assert.Equal(100u, source.Model.SourceItemId);
			// 披风槽（slot 1）不进素体件表：读取时会被当成旧版头盔挪到 slot 0，和真头盔撞车。
			Assert.DoesNotContain(source.Model.Pieces!, piece => piece.Slot == 1);
			Assert.Equal(
				new[] { 0u, 2u, 8u },
				source.Model.Pieces!.Select(piece => piece.Slot).Order().ToArray());
			Assert.Equal("00000000000000b0", source.Model.Pieces!.Single(piece => piece.Slot == 0).Unit);
		}
		finally
		{
			Directory.Delete(mods, recursive: true);
		}
	}

	[Fact]
	public async Task Scan_SkipsModThatAlreadyHasCustomModel()
	{
		var mods = NewLibrary();
		try
		{
			var armor = Kit(100, GameDataEquipmentKitKind.Armor, dlcId: 7, setId: 70, "TG-8", Piece(2, 0xa2));
			var mod = Path.Combine(mods, "单骨架模型");
			WritePatch(mod, 0xa2);
			File.WriteAllText(Path.Combine(mod, "custom-model.json"), "{}");

			var scan = await NativeSkeletonSourceCatalog.ScanAsync(Snapshot(armor), mods, libraryPath: null);

			Assert.Empty(scan.Sources);
			// 仍然要报告"这个目录看过了"，否则对账会把它的登记当成"Mod 没了"删掉。
			Assert.Single(scan.SeenKeys);
		}
		finally
		{
			Directory.Delete(mods, recursive: true);
		}
	}

	[Fact]
	public async Task Scan_SkipsModWithCustomUnits()
	{
		var mods = NewLibrary();
		try
		{
			var armor = Kit(100, GameDataEquipmentKitKind.Armor, dlcId: 7, setId: 70, "TG-8", Piece(2, 0xa2));
			WritePatch(Path.Combine(mods, "自定义模型"), 0xa2, 0xdead);

			var scan = await NativeSkeletonSourceCatalog.ScanAsync(Snapshot(armor), mods, libraryPath: null);

			Assert.Empty(scan.Sources);
		}
		finally
		{
			Directory.Delete(mods, recursive: true);
		}
	}

	[Fact]
	public async Task Scan_SkipsModThatTouchesTwoDifferentSets()
	{
		var mods = NewLibrary();
		try
		{
			var first = Kit(100, GameDataEquipmentKitKind.Armor, dlcId: 7, setId: 70, "TG-8", Piece(2, 0xa2));
			var second = Kit(200, GameDataEquipmentKitKind.Armor, dlcId: 8, setId: 80, "B-01", Piece(2, 0xb2));
			WritePatch(Path.Combine(mods, "两套一起改"), 0xa2, 0xb2);

			var scan = await NativeSkeletonSourceCatalog.ScanAsync(Snapshot(first, second), mods, libraryPath: null);

			Assert.Empty(scan.Sources);
		}
		finally
		{
			Directory.Delete(mods, recursive: true);
		}
	}

	[Fact]
	public async Task Scan_ReportsFailedDirectoryInsteadOfRemovingIt()
	{
		var mods = NewLibrary();
		try
		{
			var armor = Kit(100, GameDataEquipmentKitKind.Armor, dlcId: 7, setId: 70, "TG-8", Piece(2, 0xa2));
			var mod = Path.Combine(mods, "损坏的补丁");
			Directory.CreateDirectory(mod);
			File.WriteAllBytes(Path.Combine(mod, "0badc0de00000000.patch_0"), [0, 1, 2, 3]);

			var scan = await NativeSkeletonSourceCatalog.ScanAsync(Snapshot(armor), mods, libraryPath: null);

			Assert.Empty(scan.Sources);
			Assert.Single(scan.FailedKeys);
			Assert.True(scan.Usable);
		}
		finally
		{
			Directory.Delete(mods, recursive: true);
		}
	}

	[Fact]
	public void IsNativeModelKey_OnlyAcceptsRegisteredPrefix()
	{
		Assert.True(NativeSkeletonSourceCatalog.IsNativeModelKey("native-skel-abc"));
		Assert.False(NativeSkeletonSourceCatalog.IsNativeModelKey("custom-abc"));
		Assert.False(NativeSkeletonSourceCatalog.IsNativeModelKey(null));
	}
}
