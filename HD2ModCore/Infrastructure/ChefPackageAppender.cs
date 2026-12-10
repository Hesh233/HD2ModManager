using System.Buffers.Binary;
using System.Security.Cryptography;

namespace HD2ModCore.Infrastructure;

/// <summary>要追加进现有 Chef 补丁的一条资源。</summary>
/// <param name="FileId">资源 id（保持原 id：与别处的同 id 副本逐字节相同，重复也不会改变语义）。</param>
/// <param name="TypeId">资源类型 id。</param>
/// <param name="TocData">载荷。当前只支持 TOC 内载荷，带旁车数据的条目会被拒绝。</param>
internal sealed record ChefAppendEntry(
	ulong FileId,
	ulong TypeId,
	byte[] TocData,
	ulong Unknown1 = 0,
	ulong Unknown2 = 0,
	uint Unknown3 = 16,
	uint Unknown4 = 64);

/// <summary>
/// 把资源条目**追加进一份既有的 Chef 补丁**，已有条目逐字节保留。
/// <para>
/// 用途：原生优先换甲的显示 Unit 头里有 <c>bones_ref</c>（+0x08）与 <c>state_machine_ref</c>（+0x20）
/// 两个引用。这两份资源原本各在别的 patch 层（跨层、甚至跨 archive），引擎实例化 Unit 时解析不到
/// 就在 <c>World.spawn_unit</c> 内部 AV（2026-12-05 00:33 的 dump）。把它们复制进 Unit 所在的那份
/// 补丁，引用就变成"同包自包含"。
/// </para>
/// <para>
/// 安全边界：只重排 TOC 偏移，不改任何既有载荷字节；带 <c>.gpu_resources</c> / <c>.stream</c>
/// 数据的条目直接 <see cref="NotSupportedException"/> —— 旁车偏移是绝对地址，追加会牵动所有既有条目。
/// </para>
/// </summary>
internal static class ChefPackageAppender
{
	private const uint Magic = 0xF0000011u;
	private const int StandardHeader = 72;
	private const int LegacyHeader = 60;
	private const int TypeRecordSize = 32;
	private const int EntryRecordSize = 80;
	private const int Align = 16;

	private sealed record Row(
		ulong FileId, ulong TypeId, ulong TocOffset, ulong StreamOffset, ulong GpuOffset,
		ulong Unknown1, ulong Unknown2, uint TocSize, uint StreamSize, uint GpuSize,
		uint Unknown3, uint Unknown4, uint Index);

	private sealed class Layout
	{
		public int Base;
		public uint Unknown;
		public readonly List<(ulong TypeId, ulong Count, uint Unknown3, uint Unknown4)> Types = [];
		public readonly List<Row> Rows = [];
		public readonly List<byte[]> Payloads = [];
	}

	/// <summary>追加缺失的条目；返回新文件内容。<paramref name="added"/> 为真正追加的资源 id。</summary>
	internal static byte[] Append(byte[] raw, IReadOnlyList<ChefAppendEntry> wanted, out IReadOnlyList<ulong> added)
	{
		ArgumentNullException.ThrowIfNull(raw);
		var layout = Parse(raw);
		var existing = layout.Rows.Select(row => (row.FileId, row.TypeId)).ToHashSet();
		var queue = new List<ChefAppendEntry>(wanted.Count);
		var keys = new List<ulong>(wanted.Count);
		foreach (var entry in wanted)
		{
			if (entry.TocData.Length == 0) continue;
			if (!existing.Add((entry.FileId, entry.TypeId))) continue;
			queue.Add(entry);
			keys.Add(entry.FileId);
		}
		added = keys;
		if (queue.Count == 0) return raw;

		var types = layout.Types.Select(t => (t.TypeId, t.Count, t.Unknown3, t.Unknown4)).ToList();
		foreach (var entry in queue)
		{
			var index = types.FindIndex(t => t.TypeId == entry.TypeId);
			if (index < 0) types.Add((entry.TypeId, 1, entry.Unknown3, entry.Unknown4));
			else types[index] = (types[index].TypeId, types[index].Count + 1, types[index].Unknown3, types[index].Unknown4);
		}

		var rows = layout.Rows.Count + queue.Count;
		var header = checked(layout.Base + types.Count * TypeRecordSize + rows * EntryRecordSize);

		// 载荷区：先按原顺序重排既有载荷（内容不动，只换偏移），再追加新条目。
		var offsets = new List<ulong>(rows);
		var blobs = new List<byte[]>(rows);
		blobs.AddRange(layout.Payloads);
		blobs.AddRange(queue.Select(entry => entry.TocData));
		var cursor = header;
		foreach (var blob in blobs)
		{
			cursor = AlignTo(cursor, Align);
			offsets.Add((ulong)cursor);
			cursor += blob.Length;
		}
		var total = cursor;
		var body = new byte[total];
		BinaryPrimitives.WriteUInt32LittleEndian(body, Magic);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), (uint)types.Count);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), (uint)rows);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(12), layout.Unknown);
		raw.AsSpan(16, layout.Base - 16).CopyTo(body.AsSpan(16));

		var at = layout.Base;
		foreach (var type in types)
		{
			BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(at), 0);
			BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(at + 8), type.TypeId);
			BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(at + 16), type.Count);
			BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at + 24), type.Unknown3);
			BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at + 28), type.Unknown4);
			at += TypeRecordSize;
		}

		var entryAt = layout.Base + types.Count * TypeRecordSize;
		for (var i = 0; i < layout.Rows.Count; i++)
		{
			var row = layout.Rows[i];
			WriteEntry(body, entryAt, row.FileId, row.TypeId, offsets[i], row.StreamOffset, row.GpuOffset,
				row.Unknown1, row.Unknown2, (uint)blobs[i].Length, row.StreamSize, row.GpuSize,
				row.Unknown3, row.Unknown4, (uint)(i + 1));
			entryAt += EntryRecordSize;
		}
		for (var i = 0; i < queue.Count; i++)
		{
			var index = layout.Rows.Count + i;
			var entry = queue[i];
			WriteEntry(body, entryAt, entry.FileId, entry.TypeId, offsets[index], 0, 0,
				entry.Unknown1, entry.Unknown2, (uint)blobs[index].Length, 0, 0,
				entry.Unknown3, entry.Unknown4, (uint)(index + 1));
			entryAt += EntryRecordSize;
		}
		for (var i = 0; i < blobs.Count; i++) blobs[i].CopyTo(body.AsSpan((int)offsets[i]));

		// 独立包（InlinePatchWriter 造的）在 +0x20 存整份文件长度；只有原本就等于文件长度时才维护它。
		// 模型包在同一位置放的是既有身份字段，绝不能覆盖。
		if (layout.Base >= 40 && BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(32, 8)) == (ulong)raw.Length)
			BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(32, 8), (ulong)body.Length);

		Verify(body, layout, queue);
		return body;
	}

	/// <summary>读出补丁里已有的 (fileId,typeId)，供调用方判断是否还需要追加。</summary>
	internal static IReadOnlySet<(ulong FileId, ulong TypeId)> Entries(byte[] raw)
		=> Parse(raw).Rows.Select(row => (row.FileId, row.TypeId)).ToHashSet();

	private static void Verify(byte[] body, Layout before, IReadOnlyList<ChefAppendEntry> appended)
	{
		var after = Parse(body);
		if (after.Rows.Count != before.Rows.Count + appended.Count)
			throw new InvalidDataException("追加后的条目数与预期不符");
		for (var i = 0; i < before.Rows.Count; i++)
			if (!SHA256.HashData(before.Payloads[i]).AsSpan().SequenceEqual(SHA256.HashData(after.Payloads[i])))
				throw new InvalidDataException($"追加改动了既有资源 {before.Rows[i].FileId:x16} 的载荷");
		for (var i = 0; i < appended.Count; i++)
			if (!SHA256.HashData(appended[i].TocData).AsSpan().SequenceEqual(SHA256.HashData(after.Payloads[before.Rows.Count + i])))
				throw new InvalidDataException($"追加资源 {appended[i].FileId:x16} 的载荷回读不一致");
	}

	private static Layout Parse(byte[] raw)
	{
		if (raw.Length < StandardHeader) throw new InvalidDataException("补丁小于 Chef 头，无法追加");
		if (BinaryPrimitives.ReadUInt32LittleEndian(raw) != Magic)
			throw new InvalidDataException("不是 Chef 补丁");
		var count = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(4));
		var files = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(8));
		var layout = new Layout
		{
			Base = ResolveBase(raw, count, files),
			Unknown = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(12)),
		};
		var at = layout.Base;
		var declared = new Dictionary<ulong, ulong>();
		for (var i = 0; i < count; i++)
		{
			var typeId = BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(at + 8));
			var declaredCount = BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(at + 16));
			layout.Types.Add((typeId, declaredCount,
				BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at + 24)),
				BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at + 28))));
			declared[typeId] = declaredCount;
			at += TypeRecordSize;
		}
		at = layout.Base + (int)count * TypeRecordSize;
		for (var i = 0; i < files; i++)
		{
			var row = new Row(
				BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(at)),
				BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(at + 8)),
				BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(at + 16)),
				BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(at + 24)),
				BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(at + 32)),
				BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(at + 40)),
				BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(at + 48)),
				BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at + 56)),
				BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at + 60)),
				BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at + 64)),
				BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at + 68)),
				BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at + 72)),
				BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at + 76)));
			if (row.TocSize > 0)
			{
				if (row.TocOffset > (ulong)raw.Length || row.TocSize > (ulong)raw.Length - row.TocOffset)
					throw new InvalidDataException($"资源 {row.FileId:x16} 的载荷越界");
				layout.Payloads.Add(raw.AsSpan((int)row.TocOffset, (int)row.TocSize).ToArray());
			}
			else layout.Payloads.Add([]);
			layout.Rows.Add(row);
			at += EntryRecordSize;
		}
		return layout;
	}

	/// <summary>Chef 头有两种长度（72 标准 / 60 旧式）；用类型表能否自洽来判定，判不出就抛错。</summary>
	private static int ResolveBase(byte[] raw, uint count, uint files)
	{
		foreach (var candidate in new[] { StandardHeader, LegacyHeader })
		{
			var entriesAt = candidate + (int)count * TypeRecordSize;
			if (entriesAt + (long)files * EntryRecordSize > raw.Length) continue;
			var counts = new Dictionary<ulong, ulong>();
			var ok = true;
			for (var i = 0; i < count; i++)
			{
				var typeId = BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(candidate + i * TypeRecordSize + 8));
				var declared = BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(candidate + i * TypeRecordSize + 16));
				if (!counts.TryAdd(typeId, declared)) { ok = false; break; }
			}
			if (!ok || (count > 0 && counts.Values.Sum(value => (long)value) != files)) continue;
			var seen = new HashSet<(ulong, ulong)>();
			for (var i = 0; i < files; i++)
			{
				var at = entriesAt + i * EntryRecordSize;
				var fileId = BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(at));
				var typeId = BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(at + 8));
				if (!counts.ContainsKey(typeId) || !seen.Add((fileId, typeId))) { ok = false; break; }
			}
			if (ok) return candidate;
		}
		throw new InvalidDataException("无法判定 Chef 头长度（72/60），拒绝改写");
	}

	private static void WriteEntry(byte[] body, int at, ulong fileId, ulong typeId, ulong tocOffset,
		ulong streamOffset, ulong gpuOffset, ulong unknown1, ulong unknown2,
		uint tocSize, uint streamSize, uint gpuSize, uint unknown3, uint unknown4, uint index)
	{
		BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(at), fileId);
		BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(at + 8), typeId);
		BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(at + 16), tocOffset);
		BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(at + 24), streamOffset);
		BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(at + 32), gpuOffset);
		BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(at + 40), unknown1);
		BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(at + 48), unknown2);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at + 56), tocSize);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at + 60), streamSize);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at + 64), gpuSize);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at + 68), unknown3);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at + 72), unknown4);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at + 76), index);
	}

	private static int AlignTo(int value, int alignment) => (value + alignment - 1) / alignment * alignment;
}
