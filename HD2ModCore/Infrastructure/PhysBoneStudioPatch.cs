using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using HD2ModAdaptation.PatchReconstruction.UnitMesh;

namespace HD2ModCore.Infrastructure;

/// <summary>PhysBoneStudio transports the original Unit and its physics together, not a vanilla armor remapping.</summary>
internal static class PhysBoneStudioPatch
{
    private const ulong ModelSeedMask = 0x7fffffffffff0000UL;
    private const int ContainerHeader = 48, ContainerFooter = 56, RecordHeader = 56;
    private const int MaxPhysicsBytes = 16 * 1024 * 1024;
    internal const string SpringFile = "physbone-rig.bin";
    internal const string DriverFile = "physbone-driver-rig.bin";

    internal static bool TryGetGeneratedModelSeed(PatchArmorModelScan scan, out ulong seed)
    {
        // VpkPatchAssembler emits one random 47-bit prefix + a nonzero short ordinal per custom Unit.
        // Require one producer, plus no keys known to the installed game's authority, before using
        // self-describing part tags for registration as a custom model (never as vanilla equipment).
        var units = scan.Entries.Where(e => e.AssetKey.TypeId == PatchUnitMeshReader.UnitTypeId).ToArray();
        var modelSeed = units.Length > 0 ? units[0].AssetKey.FileId & ModelSeedMask : 0;
        seed = modelSeed;
        return modelSeed != 0 && scan.UnresolvedUnits.Count == units.Length
            && units.All(u => (u.AssetKey.FileId & ~0xffffUL) == modelSeed && (u.AssetKey.FileId & 0xffffUL) != 0)
            && units.All(u => u.SourceFilePath.Equals(units[0].SourceFilePath, StringComparison.OrdinalIgnoreCase));
    }

    internal static async Task<bool> MatchesExportAsync(PatchArmorModelScan scan, string directory, CancellationToken token)
    {
        if (!TryGetGeneratedModelSeed(scan, out _)) return false;
        var model = scan.UnresolvedUnits[0].Entry.SourceFilePath;
        return HasExportMarker(directory)
            || HasRigHeader(Path.Combine(directory, SpringFile), "HD2SRG01"u8)
            || HasRigHeader(Path.Combine(directory, DriverFile), "HD2DRV01"u8)
            || await HasContainerFooterAsync(model + ".gpu_resources", token).ConfigureAwait(false);
    }

    internal static async Task StageRigSidecarsAsync(string directory, string modelPatch, string output, CancellationToken token)
    {
        var container = await ReadContainerAsync(modelPatch + ".gpu_resources", token).ConfigureAwait(false);
        var (spring, driver) = container is null ? (null, null) : ReadRigRecords(container);
        var sourceSpring = Path.Combine(directory, SpringFile);
        var sourceDriver = Path.Combine(directory, DriverFile);
        // Legacy Studio exports copied stale source sidecars. The embedded carrier, when
        // present, owns the entire pair. The companion synchronizer requires both or neither.
        if (container is null)
        {
            if (File.Exists(sourceSpring) != File.Exists(sourceDriver)) throw IncompleteRig();
            if (!File.Exists(sourceSpring)) return;
            if (!HasRigHeader(sourceSpring, "HD2SRG01"u8) || !HasRigHeader(sourceDriver, "HD2DRV01"u8))
                throw InvalidRig();
            File.Copy(sourceSpring, Path.Combine(output, SpringFile));
            File.Copy(sourceDriver, Path.Combine(output, DriverFile));
            return;
        }
        if (spring is null || driver is null) throw IncompleteRig();
        await File.WriteAllBytesAsync(Path.Combine(output, SpringFile), spring, token).ConfigureAwait(false);
        await File.WriteAllBytesAsync(Path.Combine(output, DriverFile), driver, token).ConfigureAwait(false);
    }

    private static bool HasExportMarker(string directory)
    {
        var file = new FileInfo(Path.Combine(directory, "physbone-studio-export.json"));
        if (!file.Exists || file.Length > 4096) return false;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(file.FullName));
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.String
                && format.GetString() == "HD2-PhysBoneStudio"
                && root.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Number
                && version.TryGetInt32(out var value) && value == 1;
        }
        catch (JsonException) { return false; }
    }

    private static bool HasRigHeader(string path, ReadOnlySpan<byte> magic)
    {
        if (!File.Exists(path)) return false;
        using var stream = File.OpenRead(path);
        if (stream.Length is < 8 or > MaxPhysicsBytes) return false;
        Span<byte> header = stackalloc byte[8];
        stream.ReadExactly(header);
        return header.SequenceEqual(magic);
    }

    internal static async Task<byte[]?> ReadOriginalSpringAsync(string gpuPath, CancellationToken token)
    {
        var container = await ReadContainerAsync(gpuPath, token).ConfigureAwait(false);
        if (container is null) return null;
        if (container.Length > 1024 * 1024) throw InvalidRig();
        var (spring, _) = ReadRigRecords(container);
        if (spring is not { Length: >= 32 } || BinaryPrimitives.ReadUInt32LittleEndian(spring.AsSpan(8)) != 2)
            throw InvalidRig();
        return spring;
    }

    internal static async Task<(byte[]? Spring, byte[]? Driver)> ReadMdl3CarrierAsync(string gpuPath, CancellationToken token)
    {
        var container = await ReadContainerAsync(gpuPath, token).ConfigureAwait(false);
        if (container is null) return (null, null);
        if (container.Length > 1024 * 1024) throw InvalidRig();
        var (spring, driver) = ReadRigRecords(container);
        if (spring is not { Length: >= 32 } || BinaryPrimitives.ReadUInt32LittleEndian(spring.AsSpan(8)) != 2
            || driver is not null && (driver.Length < 32 || BinaryPrimitives.ReadUInt32LittleEndian(driver.AsSpan(8)) != 3))
            throw InvalidRig();
        return (spring, driver);
    }

    private static async Task<bool> HasContainerFooterAsync(string path, CancellationToken token)
    {
        if (!File.Exists(path)) return false;
        await using var stream = File.OpenRead(path);
        // Only identify the exporter here. Validate media when choosing conversion, so
        // a damaged old carrier never traps the user before the original/cancel decision.
        return await ReadFooterAsync(stream, token).ConfigureAwait(false) is not null;
    }

    private static async Task<byte[]?> ReadFooterAsync(FileStream stream, CancellationToken token)
    {
        if (stream.Length < ContainerFooter) return null;
        var tail = new byte[ContainerFooter];
        stream.Position = stream.Length - ContainerFooter;
        await stream.ReadExactlyAsync(tail, token).ConfigureAwait(false);
        return tail.AsSpan(0, 8).SequenceEqual("HD2PBFT1"u8) ? tail : null;
    }

    private static async Task<byte[]?> ReadContainerAsync(string path, CancellationToken token)
    {
        if (!File.Exists(path)) return null;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        var tail = await ReadFooterAsync(stream, token).ConfigureAwait(false);
        if (tail is null) return null;
        var size = BinaryPrimitives.ReadUInt64LittleEndian(tail.AsSpan(16, 8));
        if (size is < ContainerHeader + ContainerFooter or > MaxPhysicsBytes || size > (ulong)stream.Length)
            throw InvalidRig();
        var container = new byte[(int)size];
        stream.Position = stream.Length - (int)size;
        await stream.ReadExactlyAsync(container, token).ConfigureAwait(false);
        if (!container.AsSpan(0, 8).SequenceEqual("HD2PBX01"u8)) throw InvalidRig();
        return container;
    }

    private static (byte[]? Spring, byte[]? Driver) ReadRigRecords(byte[] container)
    {
        var data = container.AsSpan();
        var footer = data.Length - ContainerFooter;
        var indexSize = BinaryPrimitives.ReadUInt64LittleEndian(data[32..]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(data[8..]) != 1
            || BinaryPrimitives.ReadUInt64LittleEndian(data[16..]) != (ulong)data.Length
            || BinaryPrimitives.ReadUInt64LittleEndian(data[24..]) != ContainerHeader
            || indexSize > (ulong)(footer - ContainerHeader)) throw InvalidRig();
        var digest = data[^32..].ToArray();
        data[^32..].Clear();
        if (!SHA256.HashData(data).AsSpan().SequenceEqual(digest)) throw InvalidRig();

        var startOfData = checked(ContainerHeader + (int)indexSize);
        var count = BinaryPrimitives.ReadUInt32LittleEndian(data[40..]);
        if (count > indexSize / RecordHeader) throw InvalidRig();
        byte[]? spring = null, driver = null;
        var offset = ContainerHeader;
        for (var i = 0; i < count; i++)
        {
            if (offset > startOfData - RecordHeader) throw InvalidRig();
            var record = data[offset..];
            var nameSize = BinaryPrimitives.ReadUInt16LittleEndian(record);
            var at = BinaryPrimitives.ReadUInt64LittleEndian(record[4..]);
            var size = BinaryPrimitives.ReadUInt64LittleEndian(record[12..]);
            offset += RecordHeader;
            if (nameSize > startOfData - offset || at < (ulong)startOfData || at > (ulong)footer
                || size > (ulong)footer - at) throw InvalidRig();
            var name = data.Slice(offset, nameSize);
            offset += nameSize;
            var bytes = data.Slice((int)at, (int)size);
            if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(record.Slice(20, 32))) throw InvalidRig();
            if (name.SequenceEqual("hd2_spring_rig.bin"u8))
            {
                if (spring is not null || !bytes.StartsWith("HD2SRG01"u8)) throw InvalidRig();
                spring = bytes.ToArray();
            }
            else if (name.SequenceEqual("hd2_driver_rig.bin"u8))
            {
                if (driver is not null || !bytes.StartsWith("HD2DRV01"u8)) throw InvalidRig();
                driver = bytes.ToArray();
            }
        }
        if (offset != startOfData || (spring is null && driver is null)) throw InvalidRig();
        return (spring, driver);
    }

    private static InvalidDataException IncompleteRig() => new("PhysBoneStudio ZIP 的弹簧/VRD 载荷不成对，不能生成单骨架配套。可选择原样导入。");

    private static InvalidDataException InvalidRig() => new("PhysBoneStudio 物理载荷损坏，已停止骨架打包；源 ZIP 未修改。");
}
