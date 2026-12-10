using HD2ModAdaptation.Analysis;
using HD2ModAdaptation.PatchReconstruction;
using HD2ModAdaptation.PatchReconstruction.UnitMesh;
using HD2ModAdaptation.PatchReconstruction.UnitMesh.SingleSkeleton;
using HD2ModCore.Domain;
using AdaptationEntry = HD2ModAdaptation.PatchReconstruction.PatchTocEntry;

namespace HD2ModCore.Infrastructure;

public sealed record PatchArmorModelScan(IReadOnlyList<string> PatchPaths,
    IReadOnlyList<AdaptationEntry> Entries, IReadOnlyList<PatchUnitMesh> ArmorUnits,
    IReadOnlyList<AdaptationEntry> HiddenArmorUnits, IReadOnlyList<AdaptationEntry> OtherUnits,
    IReadOnlyList<PatchUnresolvedUnit> UnresolvedUnits)
{
    public PatchArmorUnitIdentityIndex IdentityIndex { get; init; } = PatchArmorUnitIdentityIndex.Empty;
    public bool HasArmorModel => ArmorUnits.Count != 0;
    public bool RequiresDecision => HasArmorModel || UnresolvedUnits.Count != 0;
}

/// <summary>A Unit resource key absent from the equipment authority index. Its payload is never an identity fallback.</summary>
public sealed record PatchUnresolvedUnit(AdaptationEntry Entry, string Reason);

/// <summary>
/// A Unit's equipment identity. The resource key (the Blender <c>Z_ObjectID</c> equivalent)
/// is authoritative when the installed-game index knows it; object/mesh names never participate.
/// </summary>
public sealed record PatchArmorUnitIdentity(
    UnitMeshBodyVariant Body,
    uint Slot,
    uint PieceType,
    string Weight,
    string Source)
{
    public ArmorPart Part => ArmorStructure.FromSlot(Slot);
    public ArmorCell Cell => ArmorCell.FromRegistryCoordinates((int)Slot, (int)PieceType);
    public bool IsKnown => Body is UnitMeshBodyVariant.Slim or UnitMeshBodyVariant.Stocky or UnitMeshBodyVariant.Any
        && Part != ArmorPart.Unknown
        && PieceType <= ArmorStructure.MaxPieceType;
    public bool IsArmor => IsKnown && Part != ArmorPart.Cape;
    public uint RegistryBody => Body switch
    {
        UnitMeshBodyVariant.Stocky => 0u,
        UnitMeshBodyVariant.Slim => 1u,
        UnitMeshBodyVariant.Any => 3u,
        _ => throw new InvalidDataException("护甲模型身形未知。")
    };
    public string SlotName => Part.ToString();
    public string PieceTypeName => PieceType switch
    {
        0 => "Undergarment",
        1 => "Armor",
        2 => "Accessory",
        _ => string.Empty
    };
    public string BodyName => Body switch
    {
        UnitMeshBodyVariant.Stocky => "Stocky",
        UnitMeshBodyVariant.Slim => "Slim",
        UnitMeshBodyVariant.Any => "Any",
        _ => string.Empty
    };

    public UnitCustomizationInfo Customization => new(
        $"HelldiverCustomizationBodyType_{BodyName}",
        $"HelldiverCustomizationSlot_{(Part == ArmorPart.Hips ? "Hip" : SlotName)}",
        $"HelldiverCustomizationWeight_{Weight}",
        $"HelldiverCustomizationPieceType_{PieceTypeName}");
}

/// <summary>
/// Resolves equipment identity strictly by Unit resource key (Blender Z_ObjectID). A shared key
/// expands into every authoritative body cell; stale payload strings never participate.
/// </summary>
public sealed class PatchArmorUnitIdentityIndex
{
    public static PatchArmorUnitIdentityIndex Empty { get; } = new(null, null, false);
    public bool HasAuthoritySnapshot { get; }
    public string? SourceFingerprint { get; }

    private readonly IReadOnlyDictionary<(ulong TypeId, ulong FileId), IReadOnlyList<GameDataAuthorityPiece>>? piecesByUnit;

    private PatchArmorUnitIdentityIndex(
        IReadOnlyDictionary<(ulong TypeId, ulong FileId), IReadOnlyList<GameDataAuthorityPiece>>? piecesByUnit,
        string? sourceFingerprint,
        bool hasAuthoritySnapshot)
    {
        this.piecesByUnit = piecesByUnit;
        SourceFingerprint = sourceFingerprint;
        HasAuthoritySnapshot = hasAuthoritySnapshot;
    }

    public static PatchArmorUnitIdentityIndex FromSnapshot(GameDataAuthoritySnapshot? snapshot)
    {
        if (snapshot is null) return Empty;
        var grouped = snapshot.Kits
            .SelectMany(kit => kit.Pieces)
            .GroupBy(piece => (piece.UnitAssetKey.TypeId, piece.UnitAssetKey.FileId))
            .ToDictionary(group => group.Key, group => (IReadOnlyList<GameDataAuthorityPiece>)group.ToArray());
        return new(grouped, snapshot.SourceFingerprint, true);
    }

    public bool Contains(ulong typeId, ulong fileId)
        => piecesByUnit is not null && piecesByUnit.ContainsKey((typeId, fileId));

    /// <summary>Returns an empty list only for an unknown key; malformed known authority rows fail closed.</summary>
    public IReadOnlyList<PatchArmorUnitIdentity> ResolveAll(ulong typeId, ulong fileId)
    {
        if (piecesByUnit is null || !piecesByUnit.TryGetValue((typeId, fileId), out var pieces) || pieces.Count == 0)
            return Array.Empty<PatchArmorUnitIdentity>();

        var weights = pieces.Select(piece => piece.Weight).Distinct().OrderBy(weight => weight).ToArray();
        if (weights.Length != 1 || weights[0] > 2)
            throw new InvalidDataException(
                $"Unit 0x{fileId:x16} 的权威重量冲突或未知（[{string.Join(',', weights)}]）；"
                + "同一资源键不能序列化成多个重量身份。");
        var weight = weights[0] switch
        {
            0 => "Light",
            1 => "Medium",
            2 => "Heavy",
            _ => throw new InvalidDataException($"Unit 0x{fileId:x16} 的权威重量未知。")
        };

        return pieces
            .Select(piece =>
            {
                var body = piece.BodyVariant;
                var expectedPart = ArmorStructure.FromPartKind(piece.PartKind);
                var expectedSlot = ArmorStructure.SlotOf(expectedPart);
                if (expectedSlot != piece.Slot || expectedPart == ArmorPart.Unknown)
                    throw new InvalidDataException($"Unit 0x{fileId:x16} 的权威部位与槽位不一致。");
                var rawBody = ArmorStructure.ToRawBody(body);
                if (rawBody is null || rawBody != piece.RawBodyType || piece.PieceType > ArmorStructure.MaxPieceType)
                    throw new InvalidDataException($"Unit 0x{fileId:x16} 的权威身材或层号未知/不一致。");
                return new PatchArmorUnitIdentity(body, piece.Slot, piece.PieceType, weight, "unit-id-authority");
            })
            .Distinct()
            .OrderBy(identity => identity.RegistryBody)
            .ThenBy(identity => identity.Slot)
            .ThenBy(identity => identity.PieceType)
            .ToArray();
    }
}

/// <summary>Read actual Unit customization/geometry; ZIP names and archive names alone are not armor evidence.</summary>
public static class PatchArmorModelScanner
{
    public static async Task<PatchArmorModelScan> ScanAsync(IEnumerable<string> paths,
        CancellationToken token = default, GameDataAuthoritySnapshot? authority = null)
    {
        var patches = paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(PatchOrdinal).ThenBy(p => p,StringComparer.OrdinalIgnoreCase).ToArray();
        var scanner = new HD2ModAdaptation.PatchReconstruction.PatchTocScanner();
        var all = new List<AdaptationEntry>();
        foreach (var patch in patches) all.AddRange(await scanner.ScanEntriesAsync(patch,token).ConfigureAwait(false));
        // The same winner rule as ordinary import: later numeric Patch index wins a resource key.
        var winners = all.GroupBy(e => e.AssetKey).Select(g => g.Last()).ToArray();
        var identities = PatchArmorUnitIdentityIndex.FromSnapshot(authority);
        var reader = new PatchUnitMeshReader(); var payloadReader = new HD2ModAdaptation.PatchReconstruction.PatchEntryPayloadReader(); var armor = new List<PatchUnitMesh>();
        var hidden = new List<AdaptationEntry>(); var other = new List<AdaptationEntry>(); var unresolved = new List<PatchUnresolvedUnit>();
        foreach (var entry in winners.Where(e => e.AssetKey.TypeId == PatchUnitMeshReader.UnitTypeId))
        {
            token.ThrowIfCancellationRequested();
            // The TOC resource key is the Unit identity (Blender Z_ObjectID). Resolve it BEFORE
            // reading/classifying geometry, and never use stale payload strings as a fallback.
            var authoritative = identities.ResolveAll(entry.AssetKey.TypeId,entry.AssetKey.FileId);
            if (authoritative.Count == 0)
            {
                unresolved.Add(new(entry, identities.HasAuthoritySnapshot
                    ? "装备权威索引没有此 Unit 资源键。"
                    : "装备权威索引不可用。"));
                continue;
            }
            if (authoritative.Any(identity => identity.IsArmor) && authoritative.Any(identity => !identity.IsArmor))
                throw new InvalidDataException(
                    $"Unit 0x{entry.AssetKey.FileId:x16} 同时具有护甲与非护甲权威身份，拒绝猜测转换用途。");
            if (authoritative.All(identity => !identity.IsArmor)) { other.Add(entry); continue; }
            var unit = await reader.ReadAsync(entry,winners,cancellationToken:token).ConfigureAwait(false);
            unit=unit with { Model=PatchSkeletonMeshConverter.ReadIndexGeometry(unit) };
            if (HasOnlyTinyVisibleMeshes(unit.Model) || UnitSourceVisibilityClassifier.Classify(unit).IsHidden) hidden.Add(entry);
            else if (UnitGeometryFactsBuilder.Analyze(unit.Model).HasRenderableVisibleGeometry) armor.Add(unit);
            else hidden.Add(entry);
        }
        return new(patches,winners,armor,hidden,other,unresolved) { IdentityIndex=identities };
    }

    /// <summary>Old minifiers leave nonzero triangle area at micrometre scale. Those are hidden shells, not the model's outer layer.</summary>
    public static bool HasOnlyTinyVisibleMeshes(UnitMeshModel model)
    {
        var visible=model.Meshes.Where(m=>m.LodIndex>=0 && m.SemanticInfo.IsVisualMesh).ToArray();
        if(visible.Length==0) return false;
        foreach(var mesh in visible)
        {
            var raw=model.RawMeshData.SingleOrDefault(r=>r.MeshInfoIndex==mesh.Index);
            if(raw is null || raw.Vertices.Count==0) return false;
            var positions=raw.Vertices.Select(v=>v.Components.FirstOrDefault(c=>c.Type==0 && c.Index==0)?.FloatValues).ToArray();
            if(positions.Any(v=>v is null || v.Length<3 || v.Any(x=>!float.IsFinite(x)))) return false;
            for(var axis=0;axis<3;axis++)
                if(positions.Max(v=>v![axis])-positions.Min(v=>v![axis])>0.001f) return false;
        }
        return true;
    }

    public static UnitCustomizationInfo ReadCustomization(byte[] toc)
    {
        if(toc.Length<80) return UnitCustomizationInfo.Empty;
        var offset=BitConverter.ToUInt32(toc,0x4c);
        if(offset==0 || (ulong)offset+24>(ulong)toc.Length) return UnitCustomizationInfo.Empty;
        try
        {
            using var reader=new BinaryReader(new MemoryStream(toc,false)); reader.BaseStream.Position=offset+24;
            string Text()
            {
                var size=reader.ReadUInt32();
                if(size>4096 || size>reader.BaseStream.Length-reader.BaseStream.Position) throw new InvalidDataException("Customization 字符串越界。");
                return System.Text.Encoding.UTF8.GetString(reader.ReadBytes((int)size)).Replace("\0",string.Empty,StringComparison.Ordinal);
            }
            var body=Text();reader.BaseStream.Position+=12;var slot=Text();reader.BaseStream.Position+=12;
            var weight=Text();reader.BaseStream.Position+=12;var piece=Text();return new(body,slot,weight,piece);
        }
        catch(Exception e) when(e is IOException or ArgumentException or OverflowException)
        { return UnitCustomizationInfo.Empty; }
    }

    public static bool IsArmor(UnitCustomizationInfo info)
    {
        var slot = PatchArmorModelScanner.Token(info.Slot);
        var part = ArmorStructure.TryParse(slot);
        return info.HasValue && part is not null && ArmorStructure.SlotOf(part.Value) is uint s && s != 1;
    }
    public static string Token(string value) => value[(value.LastIndexOf('_')+1)..];
    public static bool IsPatchFile(string path)
    {
        var name = Path.GetFileName(path); var marker = name.LastIndexOf(".patch_",StringComparison.OrdinalIgnoreCase);
        return marker > 0 && int.TryParse(name[(marker+7)..],out var ordinal) && ordinal >= 0;
    }
    private static int PatchOrdinal(string path) => new PatchFileNameParser().Parse(Path.GetFileName(path)).PatchIndex;
}
