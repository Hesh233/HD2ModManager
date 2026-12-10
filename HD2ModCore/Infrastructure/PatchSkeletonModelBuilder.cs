using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using HD2ModAdaptation.PatchReconstruction;
using HD2ModAdaptation.PatchReconstruction.UnitMesh;
using HD2ModAdaptation.PatchReconstruction.UnitMesh.SingleSkeleton;
using HD2ModCore.Domain;
using AdaptationKey = HD2ModAdaptation.PatchReconstruction.AssetKey;

namespace HD2ModCore.Infrastructure;

public sealed record PatchSkeletonModelBuildResult(string Directory, string ModelKey, int Units,
    int HiddenSourceUnits, int DuplicateSourceUnits, long Vertices, float MaximumVertexDisplacement,
    IReadOnlyList<PatchSkeletonUnitIdentity> UnitMappings);
public sealed record PatchSkeletonUnitIdentity(string SourceUnit, string Unit, uint Body, uint Slot, uint PieceType,
    string IdentitySource, string Weight = "")
{
    public string SlotName => ArmorStructure.FromSlot(Slot).ToString();
    public string PieceTypeName => PieceType switch { 0 => "Undergarment", 1 => "Armor", 2 => "Accessory", _ => string.Empty };
    public string BodyName => Body switch { 0 => "Stocky", 1 => "Slim", 3 => "Any", _ => string.Empty };
}

internal sealed record PatchSkeletonPieceCandidate(string SourceUnit, string GeometryKey, PatchArmorUnitIdentity Identity);
internal sealed record PatchSkeletonPieceSelection(string SourceUnit, string GeometryKey, PatchArmorUnitIdentity Identity);

/// <summary>Build a fresh single-skeleton custom model. Does not register it, touch a library, or deploy anything.</summary>
public static class PatchSkeletonModelBuilder
{
    public const string ReferenceArchive = "18235e0c9ec0e636";
    public const ulong ReferenceUnit = 0x4d1c334d294dfa97;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static async Task<PatchSkeletonModelBuildResult> BuildAsync(PatchArmorModelScan scan,
        string outputDirectory, string modelName, string gameData, double modelScale,
        Action<string>? onStage = null, CancellationToken token = default,
        bool uniformRootScale = false)
    {
        if (!scan.HasArmorModel) throw new InvalidDataException("ZIP 没有可转换的护甲模型。");
        if (scan.UnresolvedUnits.Count != 0)
            throw new InvalidDataException("ZIP 包含装备权威索引无法解析的 Unit，拒绝按 Payload 名称转换。");
        if (!scan.IdentityIndex.HasAuthoritySnapshot)
            throw new InvalidDataException("Patch 单骨架转换必须使用装备权威索引按 Unit ID 解析身份。");
        if (scan.OtherUnits.Count != 0)
            throw new InvalidDataException("该护甲载荷同时包含非护甲 Unit，请把不同种类 Mod 分开后转换；来源没有修改。");
        var output = Path.GetFullPath(outputDirectory);
        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
            throw new InvalidOperationException("Patch 骨架转换输出必须是新的空目录。");
        var forbidden = scan.PatchPaths.Select(p => Path.GetDirectoryName(p)!).Append(Path.GetFullPath(gameData));
        if (forbidden.Any(p => Inside(output,p))) throw new InvalidOperationException("转换输出不能位于来源或游戏 data 内。");
        // Existing runtime/animation mods must not become part of a model and override native global resources.
        if (scan.Entries.Any(e => e.AssetKey.TypeId is 0x931e336d7646cc26 or 0xa486d4045106165c or 0xa14e8dfa2cd117e2))
            throw new InvalidDataException("载荷包含动画、状态机或 Lua，请先与护甲模型分开转换。");
        foreach(var patch in scan.PatchPaths)
            if(await PhysBoneCarrier.TryReadContainerFromFileAsync(patch+".gpu_resources",token).ConfigureAwait(false) is not null)
                throw new InvalidDataException("Patch 包含绑定旧 Unit/骨索引的物理参数容器，当前骨架转换暂不支持；来源未修改，不丢弃或照搬旧物理配置。");
        onStage?.Invoke("正在读取原生 HD2 参考骨架");
        var resolver = new GameDataPackageResolver(gameData);
        var toc = await resolver.GetPackageTocAsync(ReferenceArchive,token).ConfigureAwait(false)
            ?? throw new InvalidDataException("游戏 data 缺少 HD2 参考骨架。");
        var scanner = new HD2ModAdaptation.PatchReconstruction.PatchTocScanner();
        var entries = scanner.ScanEntries(toc.Data,ReferenceArchive,toc.UsesSlimEntryOffset);
        var referenceEntry = entries.Single(e => e.AssetKey == new AdaptationKey(PatchUnitMeshReader.UnitTypeId,ReferenceUnit));
        var referenceToc = await resolver.GetPackageResourceAsync(ReferenceArchive,referenceEntry.TocDataOffset,referenceEntry.TocDataSize,token).ConfigureAwait(false)
            ?? throw new InvalidDataException("无法读取 HD2 参考 Unit。");
        var referenceTransforms=PatchSkeletonBind.ReadTransformInfo(referenceToc);
        var bonesRef=BinaryPrimitives.ReadUInt64LittleEndian(referenceToc.AsSpan(8));
        var boneEntry = entries.Single(e => e.AssetKey == new AdaptationKey(PatchUnitMeshReader.BoneTypeId,bonesRef));
        var boneToc = await resolver.GetPackageResourceAsync(ReferenceArchive,boneEntry.TocDataOffset,boneEntry.TocDataSize,token).ConfigureAwait(false)
            ?? throw new InvalidDataException("无法读取 HD2 参考骨骼名称。");
        var names = new UnitBoneNamesReader().Read(boneToc);
        var candidates=scan.ArmorUnits.SelectMany(unit =>
            scan.IdentityIndex.ResolveAll(unit.Entry.AssetKey.TypeId,unit.Entry.AssetKey.FileId)
                .Select(identity => new PatchSkeletonPieceCandidate(
                    unit.Entry.AssetKey.FileId.ToString("x16"),GeometryKey(unit),identity))).ToArray();
        var selections=SelectPieceIdentities(candidates);
        var unitsBySource=scan.ArmorUnits.ToDictionary(
            unit=>unit.Entry.AssetKey.FileId.ToString("x16"),StringComparer.Ordinal);
        var selectedPieces=selections.Select(selection=>(Unit:unitsBySource[selection.SourceUnit],Identity:selection.Identity)).ToArray();
        // The original Helmet_Armor Unit may be the only full-body bone donor, but its current
        // authoritative layer is not necessarily Armor (TG-8 is Helmet/Undergarment). Use the
        // real Helmet Unit only for rigid alignment; never promote its layer to satisfy a name.
        var alignmentSelection = selectedPieces
            .Where(piece => piece.Identity.Part == ArmorPart.Helmet)
            .OrderBy(piece => piece.Unit.Entry.AssetKey.FileId)
            .ThenBy(piece => piece.Identity.RegistryBody)
            .FirstOrDefault();
        if (alignmentSelection.Unit is null)
            throw new InvalidDataException("Patch 骨架转换缺少权威 Helmet Unit 基准；不会回退到 Torso 或按 GPU 大小猜骨架。");
        var source = alignmentSelection.Unit;
        var alignmentIdentity = alignmentSelection.Identity;
        var alignmentRole = $"Helmet_{alignmentIdentity.PieceTypeName}";
        onStage?.Invoke($"按 {alignmentRole}（{source.Entry.AssetKey.FileId:x16}）的真实骨位置对齐共享骨架");
        var bind = uniformRootScale
            ? PatchSkeletonBind.CreateUniformRootScaled(referenceTransforms,names,source.Model.TransformInfo,modelScale)
            : PatchSkeletonBind.Create(referenceTransforms,names,source.Model.TransformInfo,modelScale, alignSourceWorldPositions:true);
        // Whole-body exports must agree. Part-only native shells legitimately have a local subset
        // and are posed from their own inverse joints into the shared body, not treated as another character.
        foreach (var unit in scan.ArmorUnits.Where(u => bind.BodyHashes.IsSubsetOf(u.Model.TransformInfo.NameHashes)))
            bind.ValidateSharedSource(source.Model.TransformInfo,unit.Model.TransformInfo);
        var seed = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)) & 0x7fffffffffff0000UL;
        var modelKey = "custom-" + Guid.NewGuid().ToString("N");
        var conversions = new List<(PatchUnitMesh Source,PatchSkeletonUnitConversion Converted,PatchSkeletonUnitIdentity Identity)>();
        var forbiddenIds = scan.Entries.Select(e => e.AssetKey.FileId).ToHashSet();
        PatchSkeletonUnitIdentity? alignmentModelIdentity = null;
        foreach (var (sourceMesh,identity) in selectedPieces)
        {
            token.ThrowIfCancellationRequested();
            var id = seed + (ulong)conversions.Count + 1;
            if (forbiddenIds.Contains(id)) throw new InvalidDataException("新模型 Unit ID 冲突，请重试。");
            forbiddenIds.Add(id);
            var sourceUnit = sourceMesh.Entry.AssetKey.FileId.ToString("x16");
            onStage?.Invoke($"正在转换护甲骨架 {conversions.Count+1}/{selectedPieces.Length}：{sourceUnit}（{identity.BodyName}）");
            var converted = PatchSkeletonMeshConverter.Convert(sourceMesh,bind,token,identity.Customization);
            var mapping = new PatchSkeletonUnitIdentity(sourceUnit,id.ToString("x16"),
                identity.RegistryBody,identity.Slot,identity.PieceType,identity.Source,identity.Weight);
            if (sourceMesh.Entry.AssetKey == source.Entry.AssetKey && identity == alignmentIdentity)
                alignmentModelIdentity = mapping;
            conversions.Add((sourceMesh,converted,mapping));
        }
        if (alignmentModelIdentity is null)
            throw new InvalidDataException("Helmet 对齐基准没有对应的已转换 Unit，拒绝写入不一致证书。");
        // Combining numeric patch revisions is safe only within their actual producer archive.
        var producers=scan.PatchPaths.Select(p => Path.GetFileName(p)[..Path.GetFileName(p).LastIndexOf(".patch_",StringComparison.OrdinalIgnoreCase)]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (producers.Length != 1) throw new InvalidDataException("同一护甲载荷跨多个资源 Archive，请分开转换；不猜测消费者归属。");
        Directory.CreateDirectory(output);
        var payloadReader = new HD2ModAdaptation.PatchReconstruction.PatchEntryPayloadReader();
        // **材质必须和 unit 分包**，和 test11 那条已验证的来源一致：unit 层 patch_0 只装几何，
        // 材质/贴图单独成 patch_1，作为「模型内置材质」这个选项层。
        //
        // 为什么不能合进同一份：unit patch 是换甲时被整份重写的那一层（SectionalUnitPatchWriter
        // 逐条重发非 unit 负载），合并之后材质要跟着单位的重写路径走一遍，与"材质层是独立字节副本"
        // 的既有设计分叉；实测 2026-11-24 的转换3 就是合并打包后护甲全透明，而分开打包的 test11 正常。
        // 分包之后 OverwriteMaterializer 按 patches.json 把材质层原样装进 Overwrite/，不经过重写。
        var materialAdditions = new List<PatchArchiveAdditionalEntry>();
        foreach (var entry in scan.Entries.Where(e => e.AssetKey.TypeId != PatchUnitMeshReader.UnitTypeId))
        {
            var bytes=await payloadReader.ReadPayloadAsync(entry,token).ConfigureAwait(false);
            materialAdditions.Add(new(entry.AssetKey,bytes.TocData,bytes.StreamData,bytes.GpuResourceData,
                entry.Unknown1,entry.Unknown2,entry.Unknown3,entry.Unknown4));
        }
        var unitAdditions = new List<PatchArchiveAdditionalEntry>();
        foreach (var (unit,converted,identity) in conversions)
        {
            var bytes=converted.Edit.TocData.ToArray();
            var numericId=Convert.ToUInt64(identity.Unit,16);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes,numericId);
            unitAdditions.Add(new(new(PatchUnitMeshReader.UnitTypeId,numericId),bytes,
                unit.Payload.StreamData,converted.Edit.GpuResourceData,unit.Entry.Unknown1,unit.Entry.Unknown2,unit.Entry.Unknown3,unit.Entry.Unknown4));
        }
        var header=scan.PatchPaths[0];
        var original=await scanner.ScanEntriesAsync(header,token).ConfigureAwait(false);
        var archiveWriter = new PatchArchiveWriter();
        // PatchArchiveWriter 按来源文件名输出。来源名很可能就是 `<archive>.patch_0`，
        // 两次写出会互相覆盖；因此先写到各自的暂存子目录，再各自改名到 patch_0 / patch_1。
        var unitStage=Path.Combine(output,".stage-unit");
        var materialStage=Path.Combine(output,".stage-material");
        var written=await archiveWriter.WriteAsync(header,unitStage,[],unitAdditions,original,
            preserveOriginalStream:false,cancellationToken:token).ConfigureAwait(false);
        // The ordinary importer normalizes each payload layer to patch_0. Calibrate AFTER
        // this canonical naming, otherwise its TOC fingerprint would refer to a missing patch_27/15.
        written=Canonicalize(written,unitStage,output,Path.Combine(output,producers[0]+".patch_0"));
        // 材质层：同一来源、独立编号 patch_1（导入时规整器会保持 0/1 不变）。
        // 来源里没有材质/贴图时（纯几何载荷）不产出 patch_1，也不写材质选项。
        PatchArchiveFileWriteResult? materialWritten = null;
        if(materialAdditions.Count!=0)
        {
            materialWritten=await archiveWriter.WriteAsync(header,materialStage,[],materialAdditions,original,
                preserveOriginalStream:false,cancellationToken:token).ConfigureAwait(false);
            materialWritten=Canonicalize(materialWritten,materialStage,output,Path.Combine(output,producers[0]+".patch_1"));
        }
        var pieces = conversions.Select(c => new RuntimeArmorRegistryModelPiece(c.Identity.Body,c.Identity.Unit,c.Identity.Slot,c.Identity.PieceType)).ToArray();
        await File.WriteAllTextAsync(Path.Combine(output,"custom-model.json"),JsonSerializer.Serialize(new RuntimeArmorRegistryModel(modelKey,null,pieces,modelName),Json),token).ConfigureAwait(false);
        var certificate = new { version=1, policy=uniformRootScale?PatchSkeletonBind.UniformRootScalePolicy:PatchSkeletonBind.Policy,
            scaleMode=uniformRootScale?"uniform-root-scaled-grounded":"source-sized-shared-bind",
            skeletonAlignmentPolicy=PatchSkeletonBind.HelmetAlignmentPolicy,alignmentReferenceRole=alignmentRole,
            alignmentReferenceSourceUnit=source.Entry.AssetKey.FileId.ToString("x16"),
            alignmentReferenceModelUnit=alignmentModelIdentity.Unit,
            alignmentReferenceGeometrySource=alignmentIdentity.Source, modelScale,
            driverHashes=bind.Transforms.NameHashes, driverWorld=bind.Transforms.Matrices.Select(m => m.Values),
            meshOnlyPostprocessing=false, controlMarkerPolicy="original-hd2-local-v1",
            armSegmentPolicy="helmet-armor-world-positions-hand-frame-v1",fingerSegmentPolicy="native-axis-source-length-finger-chain-v1",
            fingerAlignmentPolicy="helmet-mcp-native-phalanx-directions-r2" };
        await File.WriteAllTextAsync(Path.Combine(output,"single-hd2-bind.json"),JsonSerializer.Serialize(certificate,Json),token).ConfigureAwait(false);
        var sections = await WardrobeSectionMapFile.BuildAsync(written.TocFilePath,token).ConfigureAwait(false);
        if (sections.Skipped.Count != 0) throw new InvalidDataException("转换产物有无法构建组件表的 Unit。");
        // The custom-model piece table and section-based rekey source describe the SAME
        // authoritative body cells. Equal geometry never collapses Stocky and Slim.
        var identities=conversions.ToDictionary(c=>c.Identity.Unit,c=>new WardrobeSectionMapUnitIdentity(
            c.Identity.SlotName,
            c.Identity.PieceTypeName,
            c.Identity.BodyName,
            c.Identity.Weight));
        var sectionDocument=WardrobeSectionMapFile.ApplyUnitIdentities(sections.Document,identities);
        await WardrobeSectionMapFile.WriteAsync(Path.Combine(output,"sections.json"),sectionDocument,token).ConfigureAwait(false);
        // 目录清单：说明 patch_0 是 unit、patch_1 是模型内置材质。
        // 导入器会按这份清单重新生成一次（报告缺失时靠 previous 认领选项名），
        // 所以这里必须写，否则材质选项会退化成没有名字的一行。
        var materialCount=scan.Entries.Count(e=>e.AssetKey.TypeId==MaterialDependencyResolver.MaterialTypeId);
        var textureCount=scan.Entries.Count(e=>e.AssetKey.TypeId==MaterialDependencyResolver.TextureTypeId);
        var manifestEntries=new List<SectionalPatchGroupEntry>
        {
            new(0,producers[0],SectionalPatchRole.Unit,
                UnitCount:conversions.Count,MaterialCount:materialCount,TextureCount:textureCount),
        };
        if(materialWritten is not null)
            manifestEntries.Add(new(1,producers[0],SectionalPatchRole.Material,
                OptionName:SectionalPatchManifest.BuiltInMaterialOptionName,
                UnitCount:conversions.Count,MaterialCount:materialCount,TextureCount:textureCount));
        _=SectionalPatchManifestFile.TryWrite(output,new SectionalPatchManifestDocument(
            SectionalPatchManifest.CurrentSchema,DateTimeOffset.UtcNow,manifestEntries));
        var duplicateSourceUnits = scan.ArmorUnits.Count
            - selectedPieces.Select(piece => piece.Unit.Entry.AssetKey.FileId).Distinct().Count();
        var resultSummary = new PatchSkeletonModelBuildResult(output,modelKey,conversions.Count,
            scan.HiddenArmorUnits.Count,duplicateSourceUnits,conversions.Sum(c => c.Converted.VertexCount),
            conversions.Max(c => c.Converted.MaximumVertexDisplacement),conversions.Select(c => c.Identity).ToArray());
        await File.WriteAllTextAsync(Path.Combine(output,"patch-skeleton-conversion.json"),JsonSerializer.Serialize(new {
            version=4,sourceKind="patch",identityPolicy="unit-id-authority",
            authorityFingerprint=scan.IdentityIndex.SourceFingerprint,
            referenceArchive=ReferenceArchive,referenceUnit=ReferenceUnit.ToString("x16"),
            skeletonAlignmentPolicy=PatchSkeletonBind.HelmetAlignmentPolicy,alignmentReferenceRole=alignmentRole,
            scalePolicy=uniformRootScale?PatchSkeletonBind.UniformRootScalePolicy:PatchSkeletonBind.Policy,
            alignmentReferenceSourceUnit=source.Entry.AssetKey.FileId.ToString("x16"),
            alignmentReferenceModelUnit=alignmentModelIdentity.Unit,
            alignmentReferenceGeometrySource=alignmentIdentity.Source,
            modelScale,sourcePatches=scan.PatchPaths.Select(p => new { path=p,sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))).ToLowerInvariant() }),
            // 产物分包：patch_0=unit，patch_1=模型内置材质（来源无材质时不产出）。
            patches=new[]{written.TocFilePath}.Concat(materialWritten is null?Array.Empty<string>():new[]{materialWritten.TocFilePath})
                .Select(p=>new{name=Path.GetFileName(p),sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))).ToLowerInvariant()}),
            result=resultSummary,recoveredSkinning=conversions.Where(c=>c.Converted.RecoveredSkinningLods.Count!=0).Select(c=>new{c.Identity.SourceUnit,lods=c.Converted.RecoveredSkinningLods}),sourceRigRetained=false,attachmentLua=false },Json),token).ConfigureAwait(false);
        return resultSummary;
    }

    internal static IReadOnlyList<PatchSkeletonPieceSelection> SelectPieceIdentities(
        IReadOnlyList<PatchSkeletonPieceCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var result=new List<PatchSkeletonPieceSelection>();
        foreach(var cellGroup in candidates.GroupBy(candidate=>candidate.Identity.Cell)
            .OrderBy(group=>group.Key.Slot).ThenBy(group=>group.Key.Layer))
        {
            foreach(var bodyGroup in cellGroup.GroupBy(candidate=>candidate.Identity.RegistryBody)
                .OrderBy(group=>group.Key))
            {
                var first=bodyGroup.First();
                if(!first.Identity.IsKnown || !first.Identity.IsArmor)
                    throw new InvalidDataException($"护甲 Unit 0x{first.SourceUnit} 的权威身份未知。");
                // Deduplicate only inside the SAME authoritative body cell. Identical Stocky/Slim
                // donor geometry remains two explicit pieces; collapsing it across bodies would
                // leave one concrete body empty and recreate the transparent-shell failure.
                var geometries=bodyGroup.GroupBy(candidate=>candidate.GeometryKey,StringComparer.Ordinal)
                    .Select(group=>group.OrderBy(candidate=>candidate.SourceUnit,StringComparer.Ordinal).First())
                    .ToArray();
                if(geometries.Length!=1)
                    throw new InvalidDataException(
                        $"同一护甲格子（body={bodyGroup.Key}, slot={cellGroup.Key.Slot}, pieceType={cellGroup.Key.Layer}）"
                        +"有不同几何，拒绝按名称或大小猜其中一件。");
                result.Add(new PatchSkeletonPieceSelection(
                    geometries[0].SourceUnit,
                    geometries[0].GeometryKey,
                    geometries[0].Identity));
            }
        }
        return result;
    }
    private static string GeometryKey(PatchUnitMesh unit)
    {
        var palettes = unit.Model.BoneInfos.Select(b => new { hashes=b.RealIndices.Select(i => unit.Model.TransformInfo.NameHashes[(int)i]),
            remaps=b.Remaps.Select(r => new { r.MaterialIndex,r.FakeIndices }),inverseJoints=b.BoneMatrices });
        var origins=unit.Model.Meshes.Select(m=>unit.Model.TransformInfo.Matrices[(int)m.TransformIndex].Values);
        var metadata = JsonSerializer.Serialize(new { palettes,origins,materials=unit.Model.Materials },Json);
        // A Unit can reference stream geometry separately from its GPU resource. Both byte ranges
        // participate in deduplication; equal GPU/TOC metadata alone is not proof of equal geometry.
        var gpu = Convert.ToHexString(SHA256.HashData(unit.Payload.GpuResourceData));
        var stream = Convert.ToHexString(SHA256.HashData(unit.Payload.StreamData));
        return gpu + ":" + stream + ":" + metadata;
    }
    /// <summary>把 writer 按来源文件名写出的产物改成规范名（patch_N + sidecars），并校验目录边界。</summary>
    /// <summary>
    /// 把暂存目录里的写出结果改名到输出目录的规范文件名。暂存目录必须位于输出目录内，
    /// 防止 writer 因来源文件名相同而覆盖另一层 patch。
    /// </summary>
    private static PatchArchiveFileWriteResult Canonicalize(PatchArchiveFileWriteResult written,
        string stage,string output,string canonical)
    {
        stage=Path.GetFullPath(stage); output=Path.GetFullPath(output);
        if(!Path.GetDirectoryName(Path.GetFullPath(canonical))!.Equals(output,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("转换产物重命名目录边界校验失败。");
        foreach(var pair in new[]{(written.TocFilePath,canonical),(written.StreamFilePath,canonical+".stream"),(written.GpuResourceFilePath,canonical+".gpu_resources")})
        {
            var from=Path.GetFullPath(pair.Item1);
            if(!Path.GetDirectoryName(from)!.Equals(stage,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("转换产物暂存目录边界校验失败。");
            // PatchArchiveWriter omits a zero-length stream sidecar. Keep it absent, like the existing single route.
            if(!File.Exists(from)) continue;
            if(File.Exists(pair.Item2))
                throw new InvalidOperationException($"转换产物重命名目标已存在：{pair.Item2}");
            File.Move(from,pair.Item2);
        }
        try
        {
            if(Directory.Exists(stage)&&!Directory.EnumerateFileSystemEntries(stage).Any())
                Directory.Delete(stage,recursive:false);
        }
        catch(IOException) { }
        catch(UnauthorizedAccessException) { }
        return written with{TocFilePath=canonical,StreamFilePath=canonical+".stream",GpuResourceFilePath=canonical+".gpu_resources"};
    }

    private static bool Inside(string child,string parent)
    {
        var root = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
        return child.Equals(root,StringComparison.OrdinalIgnoreCase) || child.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    }
}
