using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using HD2ModAdaptation.PatchReconstruction;
using HD2ModAdaptation.PatchReconstruction.UnitMesh;
using HD2ModAdaptation.PatchReconstruction.UnitMesh.SingleSkeleton;
using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure;

/// <summary>Stage a Studio round-trip of an already converted HD2 model. Do not rekey parts,
/// reorder bones, reconstruct GPU geometry, or treat custom part tags as vanilla equipment identities.</summary>
public static class PhysBoneStudioModelBuilder
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static async Task<(PatchSkeletonModelBuildResult Model, double BindScale, bool UsesUniformScale)> BuildAsync(
        PatchSkeletonZipGroup group, string output, string gameData, GameDataAuthoritySnapshot authority,
        double scale, Action<string>? onStage = null, CancellationToken token = default)
    {
        if (!double.IsFinite(scale) || scale is <= 0 or > 10) throw new ArgumentOutOfRangeException(nameof(scale));
        if (!group.IsPhysBoneStudioExport || !PhysBoneStudioPatch.TryGetGeneratedModelSeed(group.Scan, out var seed))
            throw new InvalidDataException("该物理 ZIP 不是可验证的管理器自定义单骨架导出。请选择原样导入，不能重绑已有物理骨索引。");
        if (group.HasLegacySourceSkeleton || File.Exists(Path.Combine(group.Directory, "source-skeleton.json"))
            || group.Scan.Entries.Any(e => e.AssetKey.TypeId is 0x931e336d7646cc26 or 0xa486d4045106165c or 0xa14e8dfa2cd117e2))
            throw new InvalidDataException("物理导入包不能包含双骨架、旧动画、状态机或 Lua。");
        output = Path.GetFullPath(output);
        if (IsInside(output, group.Directory) || IsInside(output, gameData))
            throw new InvalidOperationException("PhysBoneStudio 输出不能位于来源或游戏 data 内。");
        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
            throw new InvalidOperationException("PhysBoneStudio 输出必须使用新的空目录。");

        onStage?.Invoke($"正在验证 {group.Name} 的现有 HD2 单骨架与物理载荷");
        var reader = new PatchUnitMeshReader();
        var units = new List<PatchUnitMesh>();
        var allUnits = group.Scan.Entries.Where(e => e.AssetKey.TypeId == PatchUnitMeshReader.UnitTypeId).ToArray();
        var authorityKeys = PatchArmorUnitIdentityIndex.FromSnapshot(authority);
        if (!authority.Kits.Any(kit => kit.Pieces.Count != 0)
            || allUnits.Any(e => authorityKeys.Contains(e.AssetKey.TypeId, e.AssetKey.FileId)))
            throw new InvalidDataException("装备权威索引缺失，或 PhysBoneStudio ZIP 的 Unit 与原版装备 ID 冲突。不能保留该 Unit ID 制作自定义模型。");
        var modelToc = allUnits[0].SourceFilePath;
        var names = new PatchFileNameParser();
        var modelName = names.Parse(Path.GetFileName(modelToc));
        // The library creates roles by normalized number when there is no VPK report.
        // Do not reorder assets just to force the Unit role: that changes patch precedence.
        if (group.Scan.PatchPaths.Select(p => names.Parse(Path.GetFileName(p))).Any(p =>
            !p.ArchiveHex16.Equals(modelName.ArchiveHex16, StringComparison.OrdinalIgnoreCase) || p.PatchIndex < modelName.PatchIndex))
            throw new InvalidDataException("PhysBoneStudio ZIP 必须在同一归档内先放模型 Patch、再放材质 Patch。当前布局可原样导入，不能生成单骨架配套。");
        var scanner = new PatchTocScanner();
        foreach (var patch in group.Scan.PatchPaths.Where(p => !p.Equals(modelToc, StringComparison.OrdinalIgnoreCase)))
            if ((await scanner.ScanEntriesAsync(patch, token).ConfigureAwait(false)).Any(e => e.AssetKey.TypeId == PatchUnitMeshReader.UnitTypeId))
                throw new InvalidDataException("PhysBoneStudio 单骨架包不能在多个 Patch 重复定义模型 Unit。");
        foreach (var entry in allUnits)
            units.Add(await reader.ReadAsync(entry, group.Scan.Entries, cancellationToken: token).ConfigureAwait(false));
        var identities = units.Select(ReadCustomPart).ToArray();
        if (identities.Select(i => (i.Body, i.Slot, i.PieceType)).Distinct().Count() != identities.Length
            || !identities.Any(i => ArmorStructure.FromSlot(i.Slot) == ArmorPart.Torso))
            throw new InvalidDataException("插件模型缺少明确的 Torso，或多个 Unit 声明了同一个自定义部位。不能猜测部位归属。");

        var reference = await ReadReferenceAsync(gameData, scanner, token).ConfigureAwait(false);
        var frames = units.Select(u => ReadBind(u, reference)).ToArray();
        var sharedWorld = frames[0];
        if (frames.Skip(1).Any(f => f.Where((w, i) => !Matches(w, sharedWorld[i])).Any()))
            throw new InvalidDataException("插件模型各部位的原生 HD2 bind 不一致。请选择原样导入。");

        // Preview/input scale is relative to this ZIP; Python certifies against the native HD2 root.
        // A round-trip of an already scaled model must retain its absolute bind scale at a 1.0 request.
        var sourceScale = ReadRootScale(units[0].Model.TransformInfo, reference);
        var bindScale = sourceScale * scale;
        if (!double.IsFinite(bindScale) || bindScale is <= 0 or > 10)
            throw new InvalidDataException("相对原生骨架的累计模型倍率必须大于 0 且不超过 10。");
        var resized = scale != 1.0;
        var uniformBind = resized || sourceScale != 1.0;
        // At 1.0 preserve the actual source TOCs and GPU carriers byte-for-byte.
        // Otherwise only root-local and world transforms change; physics IDs and mesh buffers stay intact.
        var factor = (float)scale;
        var ground = resized ? FindGround(units) : 0;
        var shift = new Vector3(0, 0, ground * (1 - factor));
        var global = Matrix4x4.CreateScale(factor) * Matrix4x4.CreateTranslation(shift);
        Directory.CreateDirectory(output);
        foreach (var patch in group.Scan.PatchPaths)
        {
            token.ThrowIfCancellationRequested();
            foreach (var suffix in new[] { "", ".gpu_resources", ".stream" })
                if (File.Exists(patch + suffix))
                    File.Copy(patch + suffix, Path.Combine(output, Path.GetFileName(patch) + suffix));
        }
        if (resized)
        {
            await using var toc = File.OpenWrite(Path.Combine(output, Path.GetFileName(modelToc)));
            foreach (var unit in units)
            {
                token.ThrowIfCancellationRequested();
                var data = unit.Payload.TocData;
                ScaleTransformTable(data, unit.Model, factor, shift, global);
                toc.Position = checked((long)unit.Entry.TocDataOffset);
                await toc.WriteAsync(data, token).ConfigureAwait(false);
            }
        }
        await PhysBoneStudioPatch.StageRigSidecarsAsync(group.Directory, modelToc, output, token).ConfigureAwait(false);
        // The library importer canonicalizes sparse patch numbering. Do that before Python fingerprints the model.
        new PatchFileNormalizer(names).NormalizeDirectory(output, token);
        var normalized = Path.Combine(output, $"{modelName.ArchiveHex16}.patch_0");
        var sections = await WardrobeSectionMapFile.BuildAsync(normalized, token).ConfigureAwait(false);
        if (sections.Skipped.Count != 0 || sections.Document.Units.Count != units.Count)
            throw new InvalidDataException("无法从 PhysBoneStudio 模型重建组件表。");
        var sectionIdentities = identities.ToDictionary(i => i.Unit,
            i => new WardrobeSectionMapUnitIdentity(i.SlotName, i.PieceTypeName, i.BodyName, i.Weight));
        await WardrobeSectionMapFile.WriteAsync(Path.Combine(output, WardrobeSectionMapFile.FileName),
            WardrobeSectionMapFile.ApplyUnitIdentities(sections.Document, sectionIdentities), token).ConfigureAwait(false);

        var modelKey = $"custom-hd2pbs-{seed:x16}";
        var pieces = identities.Select(i => new RuntimeArmorRegistryModelPiece(i.Body, i.Unit, i.Slot, i.PieceType)).ToArray();
        await WriteJsonAsync(Path.Combine(output, VpkCustomModelFile.FileName), new RuntimeArmorRegistryModel(modelKey, null, pieces, group.Name), token).ConfigureAwait(false);
        await WriteJsonAsync(Path.Combine(output, "single-hd2-bind.json"), new
        {
            version = 1,
            policy = uniformBind ? PatchSkeletonBind.UniformRootScalePolicy : PatchSkeletonBind.Policy,
            scaleMode = uniformBind ? "uniform-root-scaled-grounded" : "source-sized-shared-bind",
            modelScale = bindScale,
            driverHashes = reference.NameHashes,
            driverWorld = sharedWorld.Select(w => PatchSkeletonBind.Values(resized ? w * global : w)),
            meshOnlyPostprocessing = false,
            controlMarkerPolicy = "original-hd2-local-v1",
        }, token).ConfigureAwait(false);
        var result = new PatchSkeletonModelBuildResult(output, modelKey, units.Count, 0, 0,
            units.Sum(u => u.Model.RawMeshData.Sum(mesh => (long)mesh.Vertices.Count)), 0, identities);
        return (result, bindScale, uniformBind);
    }

    private static PatchSkeletonUnitIdentity ReadCustomPart(PatchUnitMesh unit)
    {
        var id = unit.Entry.AssetKey.FileId.ToString("x16");
        var info = unit.Model.CustomizationInfo;
        var slot = ArmorStructure.TryParse(info.Slot) is { } part && part != ArmorPart.Cape ? ArmorStructure.SlotOf(part) : null;
        uint? body = info.BodyType switch
        {
            "HelldiverCustomizationBodyType_Any" => 3u,
            "HelldiverCustomizationBodyType_Stocky" => 0u,
            "HelldiverCustomizationBodyType_Slim" => 1u,
            _ => null,
        };
        uint? piece = info.PieceType switch
        {
            "HelldiverCustomizationPieceType_Undergarment" => 0u,
            "HelldiverCustomizationPieceType_Armor" => 1u,
            "HelldiverCustomizationPieceType_Accessory" => 2u,
            _ => null,
        };
        var weight = info.Weight switch
        {
            "HelldiverCustomizationWeight_Light" => "Light",
            "HelldiverCustomizationWeight_Medium" => "Medium",
            "HelldiverCustomizationWeight_Heavy" => "Heavy",
            _ => null,
        };
        if (slot is null || body is null || piece is null || weight is null)
            throw new InvalidDataException($"自定义 Unit {id} 的部位元数据不完整，无法生成模型登记。");
        return new(id, id, body.Value, slot.Value, piece.Value, "physbone-studio-custom-unit", weight);
    }

    private static Matrix4x4[] ReadBind(PatchUnitMesh unit, UnitTransformInfo reference)
    {
        var info = PatchSkeletonBind.ReadTransformInfo(unit.Payload.TocData);
        var index = info.NameHashes.Select((hash, i) => (hash, i)).ToDictionary(pair => pair.hash, pair => pair.i);
        var worlds = PatchSkeletonBind.WorldTransforms(info);
        var nativeWorld = reference.NameHashes.Select((hash, i) =>
        {
            if (!index.TryGetValue(hash, out var j) || ParentHash(info, j) != ParentHash(reference, i)
                || !Matches(worlds[j], PatchSkeletonBind.Matrix(info.Matrices[j].Values)))
                throw new InvalidDataException($"Unit {unit.Entry.AssetKey.FileId:x16} 尚未具备兼容的 HD2 单骨架 bind（骨 {hash:x8}）。请选择原样导入。");
            return worlds[j];
        }).ToArray();
        return nativeWorld;
    }

    private static double ReadRootScale(UnitTransformInfo model, UnitTransformInfo reference)
    {
        var index = model.NameHashes.Select((hash, i) => (hash, i)).ToDictionary(pair => pair.hash, pair => pair.i);
        double? ratio = null;
        for (var i = 0; i < reference.Entries.Count; i++)
        {
            if (ParentHash(reference, i) is not null) continue;
            var actual = model.LocalTransforms[index[reference.NameHashes[i]]].Scale;
            var original = reference.LocalTransforms[i].Scale;
            for (var axis = 0; axis < 3; axis++)
            {
                if (ratio is null && Math.Abs(original[axis]) > 1e-7)
                    ratio = (double)actual[axis] / original[axis];
                if (!float.IsFinite(actual[axis]) || Math.Abs(actual[axis] - original[axis] * (ratio ?? 1.0)) > 5e-6)
                    throw new InvalidDataException("PhysBoneStudio ZIP 的根骨缩放不是统一倍率。请选择原样导入。");
            }
        }
        if (ratio is not { } value || !double.IsFinite(value) || value <= 0)
            throw new InvalidDataException("无法从 PhysBoneStudio 模型确定真实的根骨倍率。");
        return Math.Abs(value - 1.0) < 1e-6 ? 1.0 : value;
    }

    private static uint? ParentHash(UnitTransformInfo info, int i)
    {
        var parent = info.Entries[i].ParentIndex;
        return parent == i || parent == ushort.MaxValue ? null : info.NameHashes[parent];
    }

    private static bool Matches(Matrix4x4 a, Matrix4x4 b) =>
        PatchSkeletonBind.Values(a).Zip(PatchSkeletonBind.Values(b)).All(pair => Math.Abs(pair.First - pair.Second) <= 1e-5f);

    private static async Task<UnitTransformInfo> ReadReferenceAsync(string gameData,
        PatchTocScanner scanner, CancellationToken token)
    {
        const string archive = PatchSkeletonModelBuilder.ReferenceArchive;
        var resolver = new GameDataPackageResolver(gameData);
        var toc = await resolver.GetPackageTocAsync(archive, token).ConfigureAwait(false)
            ?? throw new InvalidDataException("游戏 data 缺少 HD2 参考骨架。");
        var entry = scanner.ScanEntries(toc.Data, archive, toc.UsesSlimEntryOffset).Single(e =>
            e.AssetKey.TypeId == PatchUnitMeshReader.UnitTypeId && e.AssetKey.FileId == PatchSkeletonModelBuilder.ReferenceUnit);
        var unit = await resolver.GetPackageResourceAsync(archive, entry.TocDataOffset, entry.TocDataSize, token).ConfigureAwait(false)
            ?? throw new InvalidDataException("无法读取 HD2 参考 Unit。");
        return PatchSkeletonBind.ReadTransformInfo(unit);
    }

    private static float FindGround(IEnumerable<PatchUnitMesh> units)
    {
        var floor = float.PositiveInfinity;
        foreach (var unit in units)
        {
            var model = PatchSkeletonMeshConverter.ReadIndexGeometry(unit);
            if (PatchArmorModelScanner.HasOnlyTinyVisibleMeshes(model)) continue;
            foreach (var raw in model.RawMeshData.Where(r => r.LodIndex == 0 && UnitGeometryFactsBuilder.HasRenderableGeometry(r)))
            {
                var mesh = model.Meshes.Single(m => m.Index == raw.MeshInfoIndex);
                if (!mesh.SemanticInfo.IsVisualMesh) continue;
                if (mesh.TransformIndex >= model.TransformInfo.Matrices.Count)
                    throw new InvalidDataException("可见网格缺少可缩放的模型变换。");
                var world = PatchSkeletonBind.Matrix(model.TransformInfo.Matrices[(int)mesh.TransformIndex].Values);
                foreach (var vertex in raw.Vertices)
                {
                    var p = vertex.Components.FirstOrDefault(c => c.Type == 0 && c.Index == 0)?.FloatValues;
                    if (p is { Length: >= 3 }) floor = MathF.Min(floor, Vector3.Transform(new(p[0], p[1], p[2]), world).Z);
                }
            }
        }
        return float.IsFinite(floor) ? floor : throw new InvalidDataException("物理模型没有可用于缩放的可见网格。");
    }

    private static void ScaleTransformTable(byte[] toc, UnitMeshModel model, float factor, Vector3 shift, Matrix4x4 worldScale)
    {
        var info = model.TransformInfo;
        // UnitTransformInfo ABI: 16-byte header, N × 64-byte local rows,
        // N × 64-byte world rows, then unchanged parent indices and name hashes.
        var localStart = checked((int)model.TransformInfoOffset + 16);
        var worldStart = checked(localStart + info.Entries.Count * 64);
        for (var i = 0; i < info.Entries.Count; i++)
        {
            if (ParentHash(info, i) is null)
            {
                var local = info.LocalTransforms[i];
                var pos = local.Position;
                WriteFloats(toc.AsSpan(localStart + i * 64 + 36, 24),
                    [pos[0] * factor + shift.X, pos[1] * factor + shift.Y, pos[2] * factor + shift.Z,
                     local.Scale[0] * factor, local.Scale[1] * factor, local.Scale[2] * factor]);
            }
            var world = PatchSkeletonBind.Matrix(info.Matrices[i].Values);
            WriteFloats(toc.AsSpan(worldStart + i * 64, 64), PatchSkeletonBind.Values(world * worldScale));
        }
    }

    private static void WriteFloats(Span<byte> destination, ReadOnlySpan<float> values)
    {
        for (var i = 0; i < values.Length; i++)
        {
            if (!float.IsFinite(values[i])) throw new InvalidDataException("模型缩放得到非有限的变换。");
            BinaryPrimitives.WriteSingleLittleEndian(destination[(i * 4)..], values[i]);
        }
    }

    private static bool IsInside(string output, string directory)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(directory), output);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static Task WriteJsonAsync<T>(string path, T data, CancellationToken token) =>
        File.WriteAllTextAsync(path, JsonSerializer.Serialize(data, Json), token);
}
