using System.Buffers.Binary;
using System.Security.Cryptography;
using HD2ModCore.Infrastructure;

namespace HD2ModCore.Tests;

// 作用：验证 ChefPackageAppender 追加条目时逐字节保留既有载荷、类型表计数自洽、可回读、可重入。
// Purpose: Verifies the Chef appender preserves existing payload bytes, keeps type counts consistent,
// round-trips through the production TOC scanner, and is idempotent.
public sealed class ChefPackageAppenderTests
{
	private const uint Magic = 0xF0000011u;
	private const ulong UnitType = 0xe0a48d0be9a7453f;
	private const ulong BoneType = 0x18dead01056b72e9;

	private static byte[] BuildPack(params (ulong FileId, ulong TypeId, byte[] Payload)[] entries)
	{
		const int header = 72, typeRecord = 32, entryRecord = 80;
		var typeIds = entries.Select(entry => entry.TypeId).Distinct().ToList();
		var headerSize = header + typeIds.Count * typeRecord + entries.Length * entryRecord;
		var offsets = new List<int>();
		var cursor = headerSize;
		foreach (var entry in entries)
		{
			cursor = (cursor + 15) / 16 * 16;
			offsets.Add(cursor);
			cursor += entry.Payload.Length;
		}
		var body = new byte[cursor];
		BinaryPrimitives.WriteUInt32LittleEndian(body, Magic);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), (uint)typeIds.Count);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), (uint)entries.Length);
		for (var i = 0; i < typeIds.Count; i++)
		{
			var at = header + i * typeRecord;
			BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(at + 8), typeIds[i]);
			BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(at + 16), (ulong)entries.Count(entry => entry.TypeId == typeIds[i]));
			BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at + 24), 16);
			BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at + 28), 64);
		}
		var row = header + typeIds.Count * typeRecord;
		for (var i = 0; i < entries.Length; i++)
		{
			BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(row), entries[i].FileId);
			BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(row + 8), entries[i].TypeId);
			BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(row + 16), (ulong)offsets[i]);
			BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(row + 56), (uint)entries[i].Payload.Length);
			BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(row + 68), 16);
			BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(row + 72), 64);
			BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(row + 76), (uint)(i + 1));
			entries[i].Payload.CopyTo(body.AsSpan(offsets[i]));
			row += entryRecord;
		}
		return body;
	}

	private static Dictionary<(ulong, ulong), byte[]> Read(byte[] body)
	{
		var result = new Dictionary<(ulong, ulong), byte[]>();
		foreach (var entry in new PatchTocScanner().ScanEntries(body, "synthetic.patch_0"))
		{
			var payload = new byte[entry.TocDataSize];
			body.AsSpan((int)entry.TocDataOffset, (int)entry.TocDataSize).CopyTo(payload);
			result[(entry.AssetKey.FileId, entry.AssetKey.TypeId)] = payload;
		}
		return result;
	}

	[Fact]
	public void Append_KeepsExistingPayloads_AndAddsNewType()
	{
		var first = new byte[] { 1, 2, 3, 4, 5 };
		var second = new byte[9];
		Array.Fill(second, (byte)0x5a);
		var pack = BuildPack((0x11UL, UnitType, first), (0x22UL, UnitType, second));
		var bones = new byte[] { 0xaa, 0xbb, 0xcc };

		var grown = ChefPackageAppender.Append(pack, [new ChefAppendEntry(0x33UL, BoneType, bones)], out var added);

		Assert.Equal([0x33UL], added);
		var before = Read(pack);
		var after = Read(grown);
		Assert.Equal(3, after.Count);
		Assert.Equal(before[(0x11UL, UnitType)], after[(0x11UL, UnitType)]);
		Assert.Equal(before[(0x22UL, UnitType)], after[(0x22UL, UnitType)]);
		Assert.Equal(bones, after[(0x33UL, BoneType)]);
		Assert.Equal(Magic, BinaryPrimitives.ReadUInt32LittleEndian(grown));
		Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(grown.AsSpan(4)));
		Assert.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(grown.AsSpan(8)));
	}

	[Fact]
	public void Append_IsIdempotent_ForSameResource()
	{
		var pack = BuildPack((0x11UL, UnitType, [1, 2, 3]));
		var bones = new byte[] { 9, 8, 7 };
		var once = ChefPackageAppender.Append(pack, [new ChefAppendEntry(0x33UL, BoneType, bones)], out var added);
		Assert.Single(added);

		var twice = ChefPackageAppender.Append(once, [new ChefAppendEntry(0x33UL, BoneType, bones)], out var again);
		Assert.Empty(again);
		Assert.Same(once, twice);
	}

	[Fact]
	public void Append_RejectsForeignLayout()
	{
		Assert.Throws<InvalidDataException>(() =>
			ChefPackageAppender.Append(new byte[128], [new ChefAppendEntry(0x33UL, BoneType, [1])], out _));
	}

	[Fact]
	public void Append_PreservesSidecarEntryMetadata()
	{
		var pack = BuildPack((0x11UL, UnitType, [1, 2, 3]));
		// 人为给既有条目挂一段旁车区间（偏移/长度都超出文件，只验证元数据被原样带走）。
		var row = 72 + 32;
		BinaryPrimitives.WriteUInt64LittleEndian(pack.AsSpan(row + 24), 0x400);
		BinaryPrimitives.WriteUInt64LittleEndian(pack.AsSpan(row + 32), 0x800);
		BinaryPrimitives.WriteUInt32LittleEndian(pack.AsSpan(row + 60), 0x20);
		BinaryPrimitives.WriteUInt32LittleEndian(pack.AsSpan(row + 64), 0x40);

		var grown = ChefPackageAppender.Append(pack, [new ChefAppendEntry(0x33UL, BoneType, [7])], out _);
		var entries = new PatchTocScanner().ScanEntries(grown, "synthetic.patch_0");
		var kept = entries.Single(entry => entry.AssetKey.FileId == 0x11UL);
		Assert.Equal(0x400UL, kept.StreamOffset);
		Assert.Equal(0x800UL, kept.GpuResourceOffset);
		Assert.Equal(0x20u, kept.StreamSize);
		Assert.Equal(0x40u, kept.GpuResourceSize);
	}
}
