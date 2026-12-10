namespace HD2ModAdaptation.PatchReconstruction.UnitMesh;

/// <summary>
/// Certifies the bytes that will actually be published, rather than only the in-memory edit model.
/// GPU buffer offsets/order are intentionally not compared because UnitMeshWriter legitimately
/// repacks them; per-mesh vertex bytes and triangle topology are compared instead.
/// </summary>
public static class UnitMeshSerializationValidator
{
    public static UnitMeshModel Validate(UnitMeshModel expected, byte[] tocData, byte[] gpuData, string context = "Unit")
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(tocData);
        ArgumentNullException.ThrowIfNull(gpuData);
        var actual = new UnitMeshReader().Read(tocData, gpuData);
        if (expected.CustomizationInfoOffset != 0)
        {
            var diagnostics = new List<string>();
            UnitCustomizationRewriter.ValidateNativeUserData(actual, tocData, diagnostics);
            Require(diagnostics.Count == 0, context, "CustomizationInfo native user-data: " + string.Join("; ", diagnostics));
        }
        return Validate(expected, actual, context);
    }

    public static UnitMeshModel Validate(UnitMeshModel expected, UnitMeshModel actual, string context = "Unit")
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        ValidateDenseTransformEntries(actual.TransformInfo, context);
        Require(actual.Version == expected.Version, context, "Version");
        Require(actual.NameHash == expected.NameHash, context, "NameHash");
        Require(actual.BonesRef == expected.BonesRef, context, "BonesRef");
        Require(actual.CompositeRef == expected.CompositeRef, context, "CompositeRef");
        Require(actual.CustomizationInfo == expected.CustomizationInfo, context, "CustomizationInfo");
        Require(actual.TransformInfo.Reserved0 == expected.TransformInfo.Reserved0
            && actual.TransformInfo.Reserved1 == expected.TransformInfo.Reserved1
            && actual.TransformInfo.Reserved2 == expected.TransformInfo.Reserved2, context, "TransformInfo reserved fields");
        Require(actual.TransformInfo.LocalTransforms.Count == expected.TransformInfo.LocalTransforms.Count
            && actual.TransformInfo.LocalTransforms.Zip(expected.TransformInfo.LocalTransforms).All(pair =>
                pair.First.Rotation.SequenceEqual(pair.Second.Rotation)
                && pair.First.Position.SequenceEqual(pair.Second.Position)
                && pair.First.Scale.SequenceEqual(pair.Second.Scale)
                && pair.First.Padding == pair.Second.Padding), context, "TransformInfo local transforms");
        Require(actual.TransformInfo.Matrices.Count == expected.TransformInfo.Matrices.Count
            && actual.TransformInfo.Matrices.Zip(expected.TransformInfo.Matrices)
                .All(pair => pair.First.Values.SequenceEqual(pair.Second.Values)), context, "TransformInfo matrices");
        Require(actual.TransformInfo.Entries.SequenceEqual(expected.TransformInfo.Entries), context, "TransformInfo parents/increments");
        Require(actual.TransformInfo.NameHashes.SequenceEqual(expected.TransformInfo.NameHashes), context, "TransformInfo name hashes");
        Require(actual.TransformNameHashes.SequenceEqual(expected.TransformNameHashes), context, "transform name-hash mirror");

        Require(actual.BoneInfos.Count == expected.BoneInfos.Count, context, "BoneInfo count");
        for (var i = 0; i < expected.BoneInfos.Count; i++)
        {
            var wanted = expected.BoneInfos[i];
            var stored = actual.BoneInfos[i];
            Require(stored.Index == wanted.Index && stored.NumBones == wanted.NumBones, context, $"BoneInfo {i} header");
            Require(stored.RealIndices.SequenceEqual(wanted.RealIndices), context, $"BoneInfo {i} real indices");
            Require(stored.BoneMatrices.Count == wanted.BoneMatrices.Count
                && stored.BoneMatrices.Zip(wanted.BoneMatrices).All(pair => pair.First.SequenceEqual(pair.Second)),
                context, $"BoneInfo {i} inverse-joint matrices");
            Require(stored.Remaps.Count == wanted.Remaps.Count, context, $"BoneInfo {i} remap count");
            for (var r = 0; r < wanted.Remaps.Count; r++)
                Require(stored.Remaps[r].MaterialIndex == wanted.Remaps[r].MaterialIndex
                    && stored.Remaps[r].FakeIndices.SequenceEqual(wanted.Remaps[r].FakeIndices),
                    context, $"BoneInfo {i} remap {r}");
        }

        Require(actual.Streams.Count == expected.Streams.Count, context, "StreamInfo count");
        for (var i = 0; i < expected.Streams.Count; i++)
        {
            var wanted = expected.Streams[i];
            var stored = actual.Streams[i];
            Require(stored.Index == wanted.Index
                && stored.ComponentInfoId == wanted.ComponentInfoId
                && stored.NumComponents == wanted.NumComponents
                && stored.VertexBufferId == wanted.VertexBufferId
                && stored.NumVertices == wanted.NumVertices
                && stored.VertexStride == wanted.VertexStride
                && stored.IndexBufferId == wanted.IndexBufferId
                && stored.NumIndices == wanted.NumIndices,
                context, $"StreamInfo {i} buffer identity/counts");
            var promoted = wanted.IndexBufferType == 2 && stored.IndexBufferType == 1
                && expected.RawMeshData.Where(mesh => mesh.StreamIndex == (uint)wanted.Index)
                    .SelectMany(mesh => mesh.Triangles)
                    .Any(triangle => Math.Max(triangle.A, Math.Max(triangle.B, triangle.C)) > ushort.MaxValue);
            Require(stored.IndexBufferType == wanted.IndexBufferType || promoted, context, $"StreamInfo {i} index width");
            Require(stored.Components.Count == wanted.Components.Count, context, $"StreamInfo {i} component count");
            for (var c = 0; c < wanted.Components.Count; c++)
                Require(stored.Components[c].Type == wanted.Components[c].Type
                    && stored.Components[c].Format == wanted.Components[c].Format
                    && stored.Components[c].Index == wanted.Components[c].Index
                    && stored.Components[c].Unknown == wanted.Components[c].Unknown
                    && stored.Components[c].Size == wanted.Components[c].Size,
                    context, $"StreamInfo {i} component {c}");
        }

        Require(actual.Materials.SequenceEqual(expected.Materials), context, "material bindings");
        Require(actual.Meshes.Count == expected.Meshes.Count, context, "MeshInfo count");
        for (var i = 0; i < expected.Meshes.Count; i++)
        {
            var wanted = expected.Meshes[i];
            var stored = actual.Meshes[i];
            Require(stored.Index == wanted.Index && stored.MeshId == wanted.MeshId
                && stored.LodIndex == wanted.LodIndex && stored.TransformIndex == wanted.TransformIndex
                && stored.StreamIndex == wanted.StreamIndex && stored.NumMaterials == wanted.NumMaterials
                && stored.NumSections == wanted.NumSections,
                context, $"MeshInfo {i} linkage/counts");
            Require(stored.MaterialSlotIds.SequenceEqual(wanted.MaterialSlotIds), context, $"MeshInfo {i} material slots");
            Require(stored.CullingBounds.Values.SequenceEqual(wanted.CullingBounds.Values), context, $"MeshInfo {i} culling bounds");
            Require(stored.SemanticInfo.Slot == wanted.SemanticInfo.Slot
                && stored.SemanticInfo.PieceType == wanted.SemanticInfo.PieceType
                && stored.SemanticInfo.BodyType == wanted.SemanticInfo.BodyType
                && stored.SemanticInfo.Weight == wanted.SemanticInfo.Weight
                && stored.SemanticInfo.LodIndex == wanted.SemanticInfo.LodIndex
                && stored.SemanticInfo.MeshInfoIndex == wanted.SemanticInfo.MeshInfoIndex
                && stored.SemanticInfo.IsCullingBody == wanted.SemanticInfo.IsCullingBody
                && stored.SemanticInfo.IsStaticMesh == wanted.SemanticInfo.IsStaticMesh
                && stored.SemanticInfo.IsLod == wanted.SemanticInfo.IsLod,
                context, $"MeshInfo {i} serialized semantics/classification");
            Require(stored.Sections.Count == wanted.Sections.Count, context, $"MeshInfo {i} section count");
            for (var s = 0; s < wanted.Sections.Count; s++)
                Require(stored.Sections[s].MaterialIndex == wanted.Sections[s].MaterialIndex
                    && stored.Sections[s].MaterialSlotId == wanted.Sections[s].MaterialSlotId
                    && stored.Sections[s].VertexOffset == wanted.Sections[s].VertexOffset
                    && stored.Sections[s].NumVertices == wanted.Sections[s].NumVertices
                    && stored.Sections[s].IndexOffset == wanted.Sections[s].IndexOffset
                    && stored.Sections[s].NumIndices == wanted.Sections[s].NumIndices
                    && stored.Sections[s].GroupIndex == wanted.Sections[s].GroupIndex,
                    context, $"MeshInfo {i} section {s}");
        }

        Require(actual.RawMeshData.Count == expected.RawMeshData.Count, context, "raw mesh count");
        foreach (var wanted in expected.RawMeshData)
        {
            var stored = actual.RawMeshData.SingleOrDefault(mesh => mesh.MeshInfoIndex == wanted.MeshInfoIndex)
                ?? throw Failure(context, $"raw mesh {wanted.MeshInfoIndex} missing");
            Require(stored.MeshId == wanted.MeshId && stored.LodIndex == wanted.LodIndex
                && stored.StreamIndex == wanted.StreamIndex, context, $"raw mesh {wanted.MeshInfoIndex} linkage");
            Require(stored.Sections.Count == wanted.Sections.Count
                && stored.Sections.Zip(wanted.Sections).All(pair =>
                    pair.First.MaterialIndex == pair.Second.MaterialIndex
                    && pair.First.MaterialSlotId == pair.Second.MaterialSlotId
                    && pair.First.Triangles.SequenceEqual(pair.Second.Triangles)),
                context, $"raw mesh {wanted.MeshInfoIndex} sections/triangles");
            Require(stored.Triangles.SequenceEqual(wanted.Triangles), context, $"raw mesh {wanted.MeshInfoIndex} triangle mirror");
            Require(stored.Vertices.Count == wanted.Vertices.Count, context, $"raw mesh {wanted.MeshInfoIndex} vertex count");
            for (var v = 0; v < wanted.Vertices.Count; v++)
            {
                var wantedVertex = wanted.Vertices[v];
                var storedVertex = stored.Vertices[v];
                Require(storedVertex.Index == wantedVertex.Index
                    && storedVertex.Data.SequenceEqual(wantedVertex.Data),
                    context, $"raw mesh {wanted.MeshInfoIndex} vertex {v} bytes");
                Require(storedVertex.Components.Count == wantedVertex.Components.Count,
                    context, $"raw mesh {wanted.MeshInfoIndex} vertex {v} component count");
                for (var c = 0; c < wantedVertex.Components.Count; c++)
                    Require(storedVertex.Components[c].Type == wantedVertex.Components[c].Type
                        && storedVertex.Components[c].Format == wantedVertex.Components[c].Format
                        && storedVertex.Components[c].Index == wantedVertex.Components[c].Index,
                        context, $"raw mesh {wanted.MeshInfoIndex} vertex {v} component {c}");
            }
        }
        return actual;
    }

    // Check actual native ABI independently of expected: identical bad entries must not pass
    // merely because the writer faithfully serialized an already corrupt in-memory model.
    private static void ValidateDenseTransformEntries(UnitTransformInfo info, string context)
    {
        var count = info.NameHashes.Count;
        Require(count <= ushort.MaxValue && info.LocalTransforms.Count == count
            && info.Matrices.Count == count && info.Entries.Count == count,
            context, "TransformInfo native dense table counts");
        long nodeIndex = 0;
        for (var i = 0; i < count; i++)
        {
            nodeIndex += info.Entries[i].Increment;
            Require(nodeIndex == i, context,
                $"TransformInfo Entry[{i}].Increment={info.Entries[i].Increment} encodes node {nodeIndex}, expected {i}");
        }
    }

    private static void Require(bool condition, string context, string what)
    {
        if (!condition) throw Failure(context, what);
    }

    private static InvalidDataException Failure(string context, string what)
        => new($"{context} serialized readback mismatch: {what}.");
}
