using System.Buffers.Binary;
using HD2GameItemAssets;
using HD2ModAdaptation.PatchReconstruction.UnitMesh;
using HD2ModCore.Domain;
using AdaptationEntry = HD2ModAdaptation.PatchReconstruction.PatchTocEntry;

namespace HD2ModCore.Infrastructure;

/// <summary>Certifies plain, native-key armor replacements for local display only.</summary>
internal static class R299RegularAppearance
{
    internal sealed record Winner(DeploymentPatchMapping Map, PatchTocEntry Entry);
    internal sealed record Part(ulong Id, int Count, bool Visible);
    private static readonly uint[] RequiredAnchors = new[] { "StingrayEntityRoot", "root", "boss", "hips",
        "spine1", "spine2", "chest", "neck", "head", "l_shoulder", "r_shoulder", "l_elbow", "r_elbow",
        "l_hand", "r_hand", "l_thigh", "r_thigh", "l_knee", "r_knee", "l_foot", "r_foot" }
        .Select(n => (uint)(StingrayHash.Murmur64A(n) >> 32)).ToArray();

    // Only the resident addon archive, shared with the existing independent display path.
    // A valid unit in a streamed armor archive is not evidence it can be spawned unworn.
    internal static bool CanSpawn(DeploymentPatchMapping map) => map.ArchiveHex16 == R29Mdl3Companion.ArchiveHex16;

    internal static async ValueTask<Part?> ReadAsync(ApplyPlan plan, Winner winner, CancellationToken token)
    {
        var (map, entry) = winner;
        if (!CanSpawn(map) || entry.TocDataSize is < 128 or > 2 * 1024 * 1024
            || entry.GpuResourceSize is 0 or > 16 * 1024 * 1024 || entry.StreamSize != 0) return null;
        var gpu = plan.PatchMappings.SingleOrDefault(p => p.NodeId == map.NodeId && p.ArchiveHex16 == map.ArchiveHex16
            && p.TargetPatchIndex == map.TargetPatchIndex && p.SidecarKind == PatchSidecarKind.GpuResources);
        if (gpu is null) return null;

        static async ValueTask<byte[]> ReadRange(string path, ulong offset, uint size, CancellationToken token)
        {
            await using var file = File.OpenRead(path);
            var length = (ulong)file.Length;
            if (offset > length || size > length - offset) throw new InvalidDataException("Unit 数据或 GPU 区间越界。");
            file.Position = (long)offset;
            var data = new byte[size];
            await file.ReadExactlyAsync(data, token).ConfigureAwait(false);
            return data;
        }

        var toc = await ReadRange(map.SourcePath, entry.TocDataOffset, entry.TocDataSize, token).ConfigureAwait(false);
        // Resource-owned animators, composite data and external bones are not plain display pieces.
        if (toc.AsSpan(8, 32).ContainsAnyExcept((byte)0)) return null;
        var graph = BinaryPrimitives.ReadUInt32LittleEndian(toc.AsSpan(0x34));
        if (graph < 128 || graph > toc.Length - 16) return null;
        var count = BinaryPrimitives.ReadUInt32LittleEndian(toc.AsSpan((int)graph));
        if (count is < 2 or > 2048 || graph + 16 + 136 * count > toc.Length) return null;

        var gpuBytes = await ReadRange(gpu.SourcePath, entry.GpuResourceOffset, entry.GpuResourceSize, token).ConfigureAwait(false);
        var reader = new UnitMeshReader();
        var model = reader.Read(toc, gpuBytes, options: UnitMeshReadOptions.StructureOnly);
        if (model.Meshes.Count is < 1 or > 256 || model.TransformNameHashes.Count != count
            || model.RawMeshes.Any(r => !r.HasGpuVertexRange || !r.HasGpuIndexRange)) return null;
        // Decode geometry at apply time; node count and asset byte size do not tell whether a layer is hidden.
        model = reader.Read(toc, gpuBytes, options: UnitMeshReadOptions.CanonicalSource);
        if (UnitGeometryFactsBuilder.Analyze(model).VisibleMeshes.Any(m => m.LodIndex == 0 && m.HasRenderableGeometry))
        {
            if (!RequiredAnchors.All(h => model.TransformNameHashes.Count(n => n == h) == 1)) return null;
            return new(entry.AssetKey.FileId, (int)count, true);
        }
        var adapted = new AdaptationEntry(new(entry.AssetKey.TypeId, entry.AssetKey.FileId), entry.SourceFilePath, entry.SourceFileName);
        return UnitSourceVisibilityClassifier.Classify(new(adapted, new(adapted, toc, [], gpuBytes), model)).IsHidden
            ? new(entry.AssetKey.FileId, (int)count, false) : null;
    }
}
