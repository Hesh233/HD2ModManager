using HD2ModAdaptation.Analysis;
using HD2ModAdaptation.PatchReconstruction.UnitMesh;
using HD2ModCore.Domain;
using HD2ModCore.Infrastructure;
using Xunit;

namespace HD2ModCore.Tests;

/// <summary>
/// Patch 单骨架的装备身份来自 Unit 资源键（Blender Z_ObjectID 的 C# 对应物），
/// 而不是可能被换键复制污染的 Payload 字符串。选件保留真实 (slot, pieceType, body)。
/// </summary>
public sealed class PatchSkeletonBodyIdentityTests
{
    private const ulong UnitType = 0xe0a48d0be9a7453f;
    private const string Any = "HelldiverCustomizationBodyType_Any";
    private const string Stocky = "HelldiverCustomizationBodyType_Stocky";
    private const string Slim = "HelldiverCustomizationBodyType_Slim";
    private static readonly UnitCustomizationInfo StalePayload = new(
        Slim, "HelldiverCustomizationSlot_Torso", "0", "HelldiverCustomizationPieceType_Undergarment");

    [Fact]
    public void KnownUnitIdOverridesStalePayloadBodySlotAndLayer()
    {
        var index = Index(Piece(0x1001, UnitMeshBodyVariant.Stocky, ArmorPart.Torso, 1, weight: 2));

        var identity = Assert.Single(index.ResolveAll(UnitType, 0x1001));

        Assert.Equal(UnitMeshBodyVariant.Stocky, identity.Body);
        Assert.Equal(2u, identity.Slot);
        Assert.Equal(1u, identity.PieceType);
        Assert.Equal(0u, identity.RegistryBody);
        Assert.Equal("Heavy", identity.Weight);
        Assert.Equal("unit-id-authority", identity.Source);
        Assert.Equal("HelldiverCustomizationWeight_Heavy", identity.Customization.Weight);
    }

    [Theory]
    [InlineData(0u, "Helmet")]
    [InlineData(2u, "Torso")]
    [InlineData(3u, "Hip")]
    [InlineData(4u, "LeftLeg")]
    [InlineData(5u, "RightLeg")]
    [InlineData(6u, "LeftArm")]
    [InlineData(7u, "RightArm")]
    public void AuthoritativeCustomizationUsesNativeSlotTokensNotDisplayAliases(uint slot, string nativeName)
    {
        var identity = new PatchArmorUnitIdentity(UnitMeshBodyVariant.Any, slot, 1, "Medium", "unit-id-authority");

        Assert.Equal("HelldiverCustomizationSlot_" + nativeName, identity.Customization.Slot);
        if (slot == 3) Assert.Equal("Hips", identity.SlotName);
    }

    [Fact]
    public void UnknownUnitIdIsUnresolvedNeverPayloadClassified()
    {
        var index = Index(Piece(0x1001, UnitMeshBodyVariant.Stocky, ArmorPart.Torso, 1));

        Assert.Empty(index.ResolveAll(UnitType, 0xffff));
        Assert.False(index.Contains(UnitType, 0xffff));
    }

    [Fact]
    public void SamePayloadOnDifferentUnitIdsKeepsTheirDistinctAuthoritativeBodies()
    {
        var index = Index(
            Piece(0x1001, UnitMeshBodyVariant.Stocky, ArmorPart.Torso, 1),
            Piece(0x1002, UnitMeshBodyVariant.Slim, ArmorPart.Torso, 1));

        var stocky = Assert.Single(index.ResolveAll(UnitType, 0x1001));
        var slim = Assert.Single(index.ResolveAll(UnitType, 0x1002));

        Assert.Equal(0u, stocky.RegistryBody);
        Assert.Equal(1u, slim.RegistryBody);
    }

    [Fact]
    public void SharedAuthorityUnitExpandsIntoBothBodyIdentities()
    {
        var index = Index(
            Piece(0x1001, UnitMeshBodyVariant.Stocky, ArmorPart.Torso, 1),
            Piece(0x1001, UnitMeshBodyVariant.Slim, ArmorPart.Torso, 1));

        var identities = index.ResolveAll(UnitType, 0x1001);

        Assert.Equal(new[] { 0u, 1u }, identities.Select(identity => identity.RegistryBody));
        var selected = PatchSkeletonModelBuilder.SelectPieceIdentities([
            Candidate("0000000000001001", UnitMeshBodyVariant.Stocky),
            Candidate("0000000000001001", UnitMeshBodyVariant.Slim),
        ]);
        Assert.Equal(2, selected.Count);
        Assert.All(selected, piece => Assert.Equal("0000000000001001", piece.SourceUnit));
    }

    [Fact]
    public void ConflictingAuthorityWeightForOneUnitIsRejected()
    {
        var index = Index(
            Piece(0x1001, UnitMeshBodyVariant.Stocky, ArmorPart.Torso, 1, weight: 0),
            Piece(0x1001, UnitMeshBodyVariant.Slim, ArmorPart.Torso, 1, weight: 2));

        Assert.Throws<InvalidDataException>(() => index.ResolveAll(UnitType, 0x1001));
    }

    [Fact]
    public void AuthorityPartAndSlotMustAgree()
    {
        var index = Index(Piece(0x1001, UnitMeshBodyVariant.Stocky, ArmorPart.Torso, 1, slot: 3));

        Assert.Throws<InvalidDataException>(() => index.ResolveAll(UnitType, 0x1001));
    }

    [Fact]
    public void IdenticalGeometryDoesNotCollapseStockyAndSlim()
    {
        var selected = PatchSkeletonModelBuilder.SelectPieceIdentities([
            Candidate("0000000000000002", UnitMeshBodyVariant.Slim, geometry: "same"),
            Candidate("0000000000000001", UnitMeshBodyVariant.Stocky, geometry: "same"),
        ]);

        Assert.Equal(2, selected.Count);
        Assert.Equal(new[] { 0u, 1u }, selected.Select(piece => piece.Identity.RegistryBody).OrderBy(body => body));
        Assert.Single(selected.Select(piece => piece.Identity.Cell).Distinct());
    }

    [Fact]
    public void DuplicateGeometryIsDeduplicatedOnlyInsideOneBodyCell()
    {
        var selected = PatchSkeletonModelBuilder.SelectPieceIdentities([
            Candidate("0000000000000002", UnitMeshBodyVariant.Slim, geometry: "same"),
            Candidate("0000000000000001", UnitMeshBodyVariant.Slim, geometry: "same"),
        ]);

        var piece = Assert.Single(selected);
        Assert.Equal("0000000000000001", piece.SourceUnit);
        Assert.Equal(1u, piece.Identity.RegistryBody);
    }

    [Fact]
    public void DifferentGeometryInOneBodyCellIsRejectedInsteadOfGuessingByNameOrSize()
    {
        Assert.Throws<InvalidDataException>(() => PatchSkeletonModelBuilder.SelectPieceIdentities([
            Candidate("0000000000000001", UnitMeshBodyVariant.Slim, geometry: "one"),
            Candidate("0000000000000002", UnitMeshBodyVariant.Slim, geometry: "two"),
        ]));
    }

    [Fact]
    public void ConcreteBodyHelmetKeepsItsAuthoritativeBodyAndLayer()
    {
        var selected = PatchSkeletonModelBuilder.SelectPieceIdentities([
            Candidate("0000000000000001", UnitMeshBodyVariant.Stocky, slot: 0, pieceType: 0, geometry: "helmet"),
            Candidate("0000000000000002", UnitMeshBodyVariant.Stocky, slot: 2, geometry: "torso"),
        ]);

        Assert.Equal(2, selected.Count);
        var helmet = selected.Single(piece => piece.Identity.Slot == 0);
        Assert.Equal(0u, helmet.Identity.RegistryBody);
        Assert.Equal(0u, helmet.Identity.PieceType);
        Assert.Equal("Undergarment", helmet.Identity.PieceTypeName);
        Assert.Equal(0u, selected.Single(piece => piece.Identity.Slot == 2).Identity.RegistryBody);
    }

    [Fact]
    public void UnknownSourceBodyIsRejected()
    {
        Assert.Throws<InvalidDataException>(() => PatchSkeletonModelBuilder.SelectPieceIdentities([
            Candidate("0000000000000001", UnitMeshBodyVariant.Unknown),
        ]));
    }

    private static PatchSkeletonPieceCandidate Candidate(
        string sourceUnit,
        UnitMeshBodyVariant body,
        uint slot = 2,
        uint pieceType = 1,
        string geometry = "same")
        => new(sourceUnit, geometry, new PatchArmorUnitIdentity(body, slot, pieceType, "0", "unit-id-authority"));

    private static PatchArmorUnitIdentityIndex Index(params GameDataAuthorityPiece[] pieces)
        => PatchArmorUnitIdentityIndex.FromSnapshot(new GameDataAuthoritySnapshot(
            GameDataAuthoritySourceKind.IndexDatabase,
            "asset-index.sqlite",
            "test-fingerprint",
            DateTimeOffset.UnixEpoch,
            [new GameDataAuthorityKit(1, 0, 1, GameDataEquipmentKitKind.Armor, "archive", "test", pieces)],
            Array.Empty<CoreIssue>()));

    private static GameDataAuthorityPiece Piece(
        ulong fileId,
        UnitMeshBodyVariant body,
        ArmorPart part,
        uint pieceType,
        uint? slot = null,
        uint weight = 0)
        => new(
            ArmorStructure.ToRawBody(body) ?? throw new InvalidDataException("测试身材未知。"),
            body,
            slot ?? ArmorStructure.SlotOf(part) ?? throw new InvalidDataException("测试部位未知。"),
            ArmorStructure.ToPartKind(part),
            pieceType,
            weight,
            0,
            new AssetKey(UnitType, fileId),
            Array.Empty<GameDataAuthorityResourceReference>());
}
