using HD2ModAdaptation.Analysis;
using HD2ModAdaptation.PatchReconstruction.UnitMesh;
using HD2ModCore.Domain;
using HD2ModCore.Infrastructure;

namespace HD2ModCore.Tests;

/// <summary>
/// 「目标只选到半边」要补成身体护甲，而不是让整份映射失败（2026-12-02 用户要求）。
/// <para>
/// 判定顺序照抄映射页的组合配对：先 (dlc, set_id)，再同一 dlc 下同名——同一套的护甲 kit 与头盔 kit
/// 经常带**不同的 set_id**（CM-09 护甲 3094076875 / 头盔 3551829063，DS-191、O-44 同）。
/// 另外 B-01 这类套把同一副外观按 dlc 重复登记了十几件（件表逐件相同），这时可以任取一件；
/// 有歧义（同套里件表不同的多件护甲）时不猜：部署期只跳过这一条并记警告。
/// </para>
/// </summary>
public sealed class NativeFirstArmorTargetResolutionTests
{
	private static readonly ulong UnitType = PatchUnitMeshReader.UnitTypeId;

	private static GameDataAuthorityPiece Piece(uint slot, ulong unit)
		=> new(
			RawBodyType: 3,
			BodyVariant: UnitMeshBodyVariant.Any,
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

	[Fact]
	public void TryResolveBodyArmor_KeepsBodyArmorTarget()
	{
		var snapshot = Snapshot(
			Kit(10, GameDataEquipmentKitKind.Armor, dlcId: 1, setId: 100, "B-01", Piece(2, 0xa1)),
			Kit(11, GameDataEquipmentKitKind.Helmet, dlcId: 1, setId: 100, "B-01", Piece(0, 0xb1)));

		Assert.Equal(10u, NativeFirstArmorTargetResolver.TryResolveBodyArmor(snapshot, targetItemId: 10));
	}

	[Fact]
	public void TryResolveBodyArmor_HelmetIsCompletedWithSameEditionArmor()
	{
		var snapshot = Snapshot(
			Kit(10, GameDataEquipmentKitKind.Armor, dlcId: 1, setId: 100, "B-01", Piece(2, 0xa1)),
			Kit(11, GameDataEquipmentKitKind.Helmet, dlcId: 1, setId: 100, "B-01", Piece(0, 0xb1)));

		Assert.Equal(10u, NativeFirstArmorTargetResolver.TryResolveBodyArmor(snapshot, targetItemId: 11));
	}

	[Fact]
	public void TryResolveBodyArmor_HelmetWithDifferentSetIdFallsBackToSameDlcName()
	{
		// CM-09：护甲 set=3094076875 / 头盔 set=3551829063，只有 dlc + 同名能配上。
		var snapshot = Snapshot(
			Kit(20, GameDataEquipmentKitKind.Armor, dlcId: 7, setId: 3094076875, "CM-09", Piece(2, 0xa2)),
			Kit(21, GameDataEquipmentKitKind.Helmet, dlcId: 7, setId: 3551829063, "CM-09", Piece(0, 0xb2)));

		Assert.Equal(20u, NativeFirstArmorTargetResolver.TryResolveBodyArmor(snapshot, targetItemId: 21));
	}

	[Fact]
	public void TryResolveBodyArmor_CapeIsCompletedWithSameSetArmor()
	{
		var snapshot = Snapshot(
			Kit(30, GameDataEquipmentKitKind.Armor, dlcId: 2, setId: 200, "CE-74", Piece(2, 0xa3)),
			Kit(31, GameDataEquipmentKitKind.Cape, dlcId: 2, setId: 200, "CE-74", Piece(0, 0xb3)));

		Assert.Equal(30u, NativeFirstArmorTargetResolver.TryResolveBodyArmor(snapshot, targetItemId: 31));
	}

	[Fact]
	public void TryResolveBodyArmor_DuplicateRegistrationsOfTheSameArmorAreInterchangeable()
	{
		// B-01 实测：同一副外观按 dlc 重复登记了 11 件，件表逐件相同。
		// 取"自己有同套头盔"的那件，部署期才能认证到头盔。
		var body = new[] { Piece(2, 0xa4), Piece(3, 0xa5) };
		var snapshot = Snapshot(
			Kit(40, GameDataEquipmentKitKind.Armor, dlcId: 900, setId: 400, "B-01", body),
			Kit(41, GameDataEquipmentKitKind.Armor, dlcId: 901, setId: 400, "B-01", body),
			Kit(42, GameDataEquipmentKitKind.Helmet, dlcId: 902, setId: 400, "B-01", Piece(0, 0xb4)),
			Kit(43, GameDataEquipmentKitKind.Helmet, dlcId: 900, setId: 400, "B-01", Piece(0, 0xb5)));

		Assert.Equal(40u, NativeFirstArmorTargetResolver.TryResolveBodyArmor(snapshot, targetItemId: 42));
	}

	[Fact]
	public void TryResolveBodyArmor_DominantDuplicateRegistrationWins()
	{
		// B-01 实测分布：11 件护甲里 7 件件表完全相同，另外几件是共用同一 set_id 的别的款式。
		// 占多数的那一组才是这套的常规外观。
		var mainstream = new[] { Piece(2, 0xa8), Piece(3, 0xa9) };
		var snapshot = Snapshot(
			Kit(70, GameDataEquipmentKitKind.Armor, dlcId: 910, setId: 700, "B-01", mainstream),
			Kit(71, GameDataEquipmentKitKind.Armor, dlcId: 911, setId: 700, "B-01", mainstream),
			Kit(72, GameDataEquipmentKitKind.Armor, dlcId: 912, setId: 700, "B-01", mainstream),
			Kit(73, GameDataEquipmentKitKind.Armor, dlcId: 913, setId: 700, "B-01", Piece(2, 0xaa)),
			Kit(74, GameDataEquipmentKitKind.Helmet, dlcId: 910, setId: 700, "B-01", Piece(0, 0xb8)),
			Kit(75, GameDataEquipmentKitKind.Helmet, dlcId: 999, setId: 700, "B-01", Piece(0, 0xb9)));

		Assert.Equal(70u, NativeFirstArmorTargetResolver.TryResolveBodyArmor(snapshot, targetItemId: 75));
	}

	[Fact]
	public void TryResolveBodyArmor_DifferentArmorsInOneSetAreNotGuessed()
	{
		var snapshot = Snapshot(
			Kit(50, GameDataEquipmentKitKind.Armor, dlcId: 3, setId: 500, "FS-05", Piece(2, 0xa6)),
			Kit(51, GameDataEquipmentKitKind.Armor, dlcId: 4, setId: 500, "FS-05", Piece(2, 0xa7)),
			Kit(52, GameDataEquipmentKitKind.Helmet, dlcId: 5, setId: 500, "FS-05", Piece(0, 0xb6)));

		Assert.Null(NativeFirstArmorTargetResolver.TryResolveBodyArmor(snapshot, targetItemId: 52));
	}

	[Fact]
	public void TryResolveBodyArmor_HelmetWithoutAnyArmorReturnsNull()
	{
		var snapshot = Snapshot(Kit(61, GameDataEquipmentKitKind.Helmet, dlcId: 2, setId: 600, "SC-30", Piece(0, 0xb7)));

		Assert.Null(NativeFirstArmorTargetResolver.TryResolveBodyArmor(snapshot, targetItemId: 61));
	}

	[Fact]
	public void TryResolveBodyArmor_UnknownTargetReturnsNull()
	{
		var snapshot = Snapshot(Kit(10, GameDataEquipmentKitKind.Armor, dlcId: 1, setId: 100, "B-01", Piece(2, 0xa1)));

		Assert.Null(NativeFirstArmorTargetResolver.TryResolveBodyArmor(snapshot, targetItemId: 999));
	}

	[Fact]
	public void HeadUnits_ReturnsOnlySlotZeroUnits()
	{
		var helmet = Kit(70, GameDataEquipmentKitKind.Helmet, dlcId: 6, setId: 700, "头盔",
			Piece(0, 0xc1),
			Piece(0, 0xc1),
			Piece(0, 0xc2),
			new GameDataAuthorityPiece(
				3, UnitMeshBodyVariant.Any, 0, UnitMeshPartKind.Helmet, 0, 0, 0,
				new AssetKey(0x1111111111111111, 0xc3),
				Array.Empty<GameDataAuthorityResourceReference>()),
			Piece(2, 0xc4));

		Assert.Equal(new[] { 0xc1ul, 0xc2ul }, NativeFirstArmorTargetResolver.HeadUnits(helmet));
	}
}
