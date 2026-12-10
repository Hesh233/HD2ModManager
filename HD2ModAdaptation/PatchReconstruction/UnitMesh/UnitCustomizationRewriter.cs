using System.Buffers.Binary;

namespace HD2ModAdaptation.PatchReconstruction.UnitMesh;

/// <summary>
/// Rewrites a Unit's variable-length CustomizationInfo record and relocates every absolute
/// metadata offset that follows it. BoneInfo-internal offsets are record-relative and stay unchanged.
/// </summary>
public static class UnitCustomizationRewriter
{
    private const int HeaderSize = 12;

    private static readonly int[] HeaderOffsetFields =
    [
        0x30, // UnreversedLodGroupListData
        0x34, // TransformInfo
        0x38, // LightList
        0x3c, // UnkPreLightList
        0x40, // WwiseCallback
        0x4c, // CustomizationInfo
        0x50, // Unknown absolute offset 1
        0x54, // Unknown absolute offset 2
        0x58, // BoneInfo
        0x5c, // StreamInfo
        0x60, // Ending
        0x64, // MeshInfo
        0x70, // Materials
    ];

    public static (byte[] TocData, UnitMeshModel Model) Rewrite(
        UnitMeshModel model,
        byte[] tocData,
        UnitCustomizationInfo customization,
        List<string> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(tocData);
        ArgumentNullException.ThrowIfNull(customization);
        ArgumentNullException.ThrowIfNull(diagnostics);
        if (customization.BodyType is null || customization.Slot is null
            || customization.Weight is null || customization.PieceType is null)
        {
            diagnostics.Add("CustomizationInfo contains a null string.");
            return (tocData, model);
        }

        if (tocData.Length < 0x74)
        {
            diagnostics.Add($"Unit TocData {tocData.Length} 字节过小，无法安全改写 CustomizationInfo。");
            return (tocData, model);
        }

        var offset = checked((int)model.CustomizationInfoOffset);
        var headerOffset = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(tocData.AsSpan(0x4c, 4)));
        if (offset <= 0 || offset != headerOffset)
        {
            diagnostics.Add($"CustomizationInfoOffset 与 Unit 头部不一致（model={offset}, header={headerOffset}）。");
            return (tocData, model);
        }
        if (offset > tocData.Length - HeaderSize)
        {
            diagnostics.Add($"CustomizationInfoOffset {offset} 越界（TocData {tocData.Length} 字节）。");
            return (tocData, model);
        }

        var record = UnitCustomizationUserData.Read(tocData, offset, FollowingOffset(tocData, offset), diagnostics);
        if (record is null) return (tocData, model);
        // A no-op must retain the author's complete native dictionary and opaque bytes.
        if (record.Values == customization) return (tocData, ApplyCustomization(model, customization));
        var replacement = UnitCustomizationUserData.Serialize(record, customization, diagnostics);
        if (replacement is null) return (tocData, model);
        var oldLength = record.Extent;
        var delta = replacement.Length - oldLength;
        foreach (var field in HeaderOffsetFields)
        {
            var value = BinaryPrimitives.ReadUInt32LittleEndian(tocData.AsSpan(field, 4));
            if (value > tocData.Length)
            {
                diagnostics.Add($"Unit metadata offset 0x{field:x} is outside the original payload.");
                return (tocData, model);
            }
        }
        byte[] output;
        if (delta == 0)
        {
            output = tocData;
            replacement.CopyTo(output, offset);
        }
        else
        {
            output = new byte[checked(tocData.Length + delta)];
            tocData.AsSpan(0, offset).CopyTo(output);
            replacement.CopyTo(output, offset);
            tocData.AsSpan(checked(offset + oldLength)).CopyTo(output.AsSpan(checked(offset + replacement.Length)));
            var threshold = checked(offset + oldLength);
            foreach (var field in HeaderOffsetFields)
                ShiftHeaderOffset(output, field, threshold, delta, diagnostics);
        }
        var customized = ApplyCustomization(model, customization);
        return delta == 0 ? (output, customized) : (output, ShiftModel(customized, checked(offset + oldLength), delta));
    }

    /// <summary>Validate the real generic user-data ABI; loose SDK string parsing cannot establish this.</summary>
    public static void ValidateNativeUserData(UnitMeshModel model, byte[] tocData, List<string> diagnostics)
    {
        if (tocData.Length < 0x74 || model.CustomizationInfoOffset == 0
            || BinaryPrimitives.ReadUInt32LittleEndian(tocData.AsSpan(0x4c, 4)) != model.CustomizationInfoOffset
            || model.CustomizationInfoOffset > int.MaxValue)
        {
            diagnostics.Add("Unit does not have a consistent native CustomizationInfo offset.");
            return;
        }
        var offset = (int)model.CustomizationInfoOffset;
        var record = UnitCustomizationUserData.Read(tocData, offset, FollowingOffset(tocData, offset), diagnostics);
        if (record is not null && record.Values != model.CustomizationInfo)
            diagnostics.Add("Native CustomizationInfo values differ from the model's loose string view.");
    }

    private static int FollowingOffset(byte[] tocData, int offset)
    {
        var limit = tocData.Length;
        foreach (var field in HeaderOffsetFields)
        {
            var value = BinaryPrimitives.ReadUInt32LittleEndian(tocData.AsSpan(field, 4));
            if (value > offset && value < limit) limit = (int)value;
        }
        return limit;
    }

    private static void ShiftHeaderOffset(byte[] data, int field, int threshold, int delta, List<string> diagnostics)
    {
        var value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(field, 4));
        if (value == 0 || value < threshold) return;
        var shifted = checked((uint)((int)value + delta));
        if (shifted > data.Length)
        {
            diagnostics.Add($"头部偏移 0x{field:x} 平移后越界（{shifted} > {data.Length}）。");
            return;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(field, 4), shifted);
    }

    private static UnitMeshModel ApplyCustomization(UnitMeshModel model, UnitCustomizationInfo customization)
    {
        var shifted = model with
        {
            CustomizationInfo = customization,
            Meshes = model.Meshes.Select(mesh => mesh with
            {
                SemanticInfo = mesh.SemanticInfo with
                {
                    Slot = StripPrefix(customization.Slot, "HelldiverCustomizationSlot_"),
                    PieceType = StripPrefix(customization.PieceType, "HelldiverCustomizationPieceType_"),
                    BodyType = StripPrefix(customization.BodyType, "HelldiverCustomizationBodyType_"),
                    Weight = StripPrefix(customization.Weight, "HelldiverCustomizationWeight_")
                }
            }).ToArray()
        };

        // The equal-length branch has no relocation threshold.
        return shifted;
    }

    private static UnitMeshModel ShiftModel(UnitMeshModel model, int threshold, int delta)
    {
        uint Shift(uint value) => value != 0 && value >= threshold ? checked((uint)((int)value + delta)) : value;
        return model with
        {
            UnreversedLodGroupListDataOffset = Shift(model.UnreversedLodGroupListDataOffset),
            TransformInfoOffset = Shift(model.TransformInfoOffset),
            CustomizationInfoOffset = Shift(model.CustomizationInfoOffset),
            BoneInfoOffset = Shift(model.BoneInfoOffset),
            StreamInfoOffset = Shift(model.StreamInfoOffset),
            EndingOffset = Shift(model.EndingOffset),
            MeshInfoOffset = Shift(model.MeshInfoOffset),
            MaterialsOffset = Shift(model.MaterialsOffset),
            BoneInfos = model.BoneInfos.Select(bone => bone with { Offset = Shift(bone.Offset) }).ToArray(),
            Streams = model.Streams.Select(stream => stream with { Offset = Shift(stream.Offset) }).ToArray(),
            Meshes = model.Meshes.Select(mesh => mesh with
            {
                Offset = Shift(mesh.Offset),
                MaterialOffset = Shift(mesh.MaterialOffset),
                SectionsOffset = Shift(mesh.SectionsOffset),
                Sections = mesh.Sections.Select(section => section with { Offset = Shift(section.Offset) }).ToArray()
            }).ToArray()
        };
    }

    private static string StripPrefix(string value, string prefix)
        => value.StartsWith(prefix, StringComparison.Ordinal) ? value[prefix.Length..] : value;
}
