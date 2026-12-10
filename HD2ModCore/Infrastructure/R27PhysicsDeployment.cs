using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure;

/// <summary>Bind the managed R27 Chef template to the final numbered ApplyPlan, never to library names or game-directory discovery.</summary>
internal static class R27PhysicsDeployment
{
    private const string Archive = R29Mdl3Companion.ArchiveHex16;
    private const ulong Lua = 0xa14e8dfa2cd117e2, Unit = 0xe0a48d0be9a7453f;
    private const ulong Physical = 0x14950b033ceb3511, Vrd = 0xc74006e976b679a4, Avatar = 0xf6fa9314f44595d6;
    private const ulong Clip = 0x931e336d7646cc26, Machine = 0xa486d4045106165c;
    private const int MaxLua = 4 * 1024 * 1024;
    private const ulong MaxExactLuaInteger = (1UL << 53) - 1;
    private const string Slot = "local __hd2_deploy = nil -- HD2-R27-DEPLOYMENT-V1";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const string NativeFirstSlot = "local route = nil -- HD2-NATIVE-FIRST-V1";
    private const string ManualNativeFirstSlot = "local manualRoutes = nil -- HD2-R29-MANUAL-V1";
    private static readonly (string Name, ulong Id)[] Configs =
    [
        ("avatar", 0x8cbef2a78d16aa28), ("physics", 0x8148d8f52d4ff658), ("rules", 0xa2673837423ae1c8),
        ("legacy", 0xb2617acc15e40cba), ("catalog", 0x7b944f343106e288),
    ];

    internal static async ValueTask<ApplyPlan> PrepareAsync(ApplyPlan plan, string outputRoot, CancellationToken token,
        IReadOnlyDictionary<ulong, OfflineBlinkDeployment.Layout>? blinkLayouts = null, string? nativeFirst = null,
        string? manualRoutes = null, string? mdl3Data = null)
    {
        if (plan.Issues.Any(i => i.Severity == CoreIssueSeverity.Error)) return plan;
        var baselines = plan.PatchMappings.Where(m => m.SidecarKind == PatchSidecarKind.Base)
            .OrderBy(m => m.ArchiveHex16, StringComparer.Ordinal).ThenBy(m => m.TargetPatchIndex).ToArray();
        var scanner = new PatchTocScanner();
        var tables = new Dictionary<DeploymentPatchMapping, IReadOnlyList<PatchTocEntry>>();
        DeploymentPatchMapping? template = null;
        foreach (var map in baselines.Where(m => m.ArchiveHex16 == Archive))
        {
            token.ThrowIfCancellationRequested();
            IReadOnlyList<PatchTocEntry> entries;
            try { entries = await scanner.ScanEntriesAsync(map.SourcePath, token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or OverflowException) { continue; }
            tables.Add(map, entries);
            foreach (var physical in entries.Where(e => e.AssetKey == new AssetKey(Lua, Physical)))
            {
                if (!await HasTemplateSlotAsync(map.SourcePath, physical, token).ConfigureAwait(false)) continue;
                if (template is not null) throw new InvalidDataException("启用了多套 R27 免扫描物理配套。请只保留一套。");
                template = map;
            }
        }
        if (template is null && blinkLayouts is not { Count: > 0 } && nativeFirst is null) return plan;

        var templateKeys = Configs.Select(c => c.Id).Concat([Physical, Vrd, Avatar]).Select(id => new AssetKey(Lua, id)).ToHashSet();
        if (template is null)
            return await PrepareSplitAsync(plan, outputRoot, baselines, tables, templateKeys, blinkLayouts, token, nativeFirst, manualRoutes, mdl3Data).ConfigureAwait(false);
        var units = new Dictionary<ulong, UnitWinner>();
        var table = tables[template];
        if (table.Count != templateKeys.Count || !table.Select(e => e.AssetKey).ToHashSet().SetEquals(templateKeys))
            throw new InvalidDataException("R27 免扫描配套缺少 Lua 配置或存在重复条目，请重新导入正式配套。");
        var (header, input) = await ReadResourcePayloadsAsync(template.SourcePath, table, token).ConfigureAwait(false);
        foreach (var config in Configs)
            if (!Script(input[config.Id]).StartsWith($"-- HD2-R18-Config: {config.Name} v1\n", StringComparison.Ordinal))
                throw new InvalidDataException($"R27 配套配置头不符：{config.Name}");
        // The head keeps all original spring/driver indices. Only promote a matching physical
        // registration after the deployment gate has verified the new winning payload and prefix.
        if (blinkLayouts is { Count: > 0 })
            input[Configs[1].Id] = BindBlinkLayouts(input[Configs[1].Id], blinkLayouts);
        var layoutHashes = new Dictionary<ulong, string>();
        var wanted = new HashSet<AssetKey>();
        ParseConfigKeys(Script(input[Configs[1].Id]), Script(input[Configs[0].Id]), layoutHashes, wanted);
        var found = new Dictionary<AssetKey, UnitWinner>();
        var sidecars = plan.PatchMappings.Where(m => m.SidecarKind != PatchSidecarKind.Base)
            .ToDictionary(m => (m.ArchiveHex16, m.TargetPatchIndex, m.SidecarKind));

        foreach (var map in baselines)
        {
            token.ThrowIfCancellationRequested();
            if (!tables.TryGetValue(map, out var entries))
                entries = await scanner.ScanEntriesAsync(map.SourcePath, token).ConfigureAwait(false);
            if (map == template) continue;
            if (entries.Any(e => templateKeys.Contains(e.AssetKey)))
                throw new InvalidDataException("旧版或另一套物理/骨架配套仍在生效。请在配置页只启用一套 R27 免扫描配套。");
            var length = new FileInfo(map.SourcePath).Length;
            var minToc = 60UL + 32UL * (uint)entries.Select(e => e.AssetKey.TypeId).Distinct().Count() + 80UL * (uint)entries.Count;
            foreach (var entry in entries)
            {
                var isUnit = entry.AssetKey.TypeId == Unit;
                if (!isUnit && !wanted.Contains(entry.AssetKey)) continue;
                var valid = entry.TocDataSize > 0 && entry.TocDataOffset >= minToc && Range(entry.TocDataOffset, entry.TocDataSize, length);
                var candidate = new UnitWinner(map, entry, valid, false);
                if (isUnit) Merge(units, entry.AssetKey.FileId, candidate);
                else Merge(found, entry.AssetKey, candidate);
            }
        }

        var records = new StringBuilder();
        var bindings = new StringBuilder();
        var originalOverrides = new StringBuilder();
        var springs = new StringBuilder();
        var rigIndexes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var springCount = 0;
        var issues = new List<CoreIssue>();
        var relativePatch = RelativePatch(template);
        foreach (var (id, winner) in units.OrderBy(it => it.Key))
        {
            token.ThrowIfCancellationRequested();
            if (!winner.Valid || winner.Ambiguous) continue;
            var map = winner.Mapping;
            var e = winner.Entry;
            var path = RelativePatch(map);
            var gpu = sidecars.GetValueOrDefault((map.ArchiveHex16, map.TargetPatchIndex, PatchSidecarKind.GpuResources));
            var stream = sidecars.GetValueOrDefault((map.ArchiveHex16, map.TargetPatchIndex, PatchSidecarKind.Stream));
            var registered = layoutHashes.TryGetValue(id, out var registeredHash);
            if (registered && Range(e.GpuResourceOffset, e.GpuResourceSize, gpu is null ? 0 : new FileInfo(gpu.SourcePath).Length)
                && Range(e.StreamOffset, e.StreamSize, stream is null ? 0 : new FileInfo(stream.SourcePath).Length))
            {
                bindings.Append(FormattableString.Invariant($"['{id:x16}']={{index={map.TargetPatchIndex},tocPath='{path}',tocOffset={e.TocDataOffset},tocSize={e.TocDataSize},gpuPath='{path}.gpu_resources',gpuOffset={e.GpuResourceOffset},gpuSize={e.GpuResourceSize},streamPath='{path}.stream',streamOffset={e.StreamOffset},streamSize={e.StreamSize}}},\n"));
            }
            if (gpu is null) continue;
            // Compare the winner's exact TOC payload with the archived registered model. A reused
            // resource ID and node count do not distinguish a same-count original override.
            if (registered && await MatchesUnitPayloadAsync(map.SourcePath, e, registeredHash!, token).ConfigureAwait(false)) continue;
            if (!rigIndexes.TryGetValue(gpu.SourcePath, out var index))
            {
                byte[]? rig = null;
                try { rig = await PhysBoneStudioPatch.ReadOriginalSpringAsync(gpu.SourcePath, token).ConfigureAwait(false); }
                catch (InvalidDataException ex)
                {
                    issues.Add(new CoreIssue(CoreIssueSeverity.Warning, "R27OriginalRigRejected", $"R27 已跳过损坏或不支持的原版弹簧：{path}", gpu.SourcePath, gpu.NodeId, ex.Message));
                }
                if (rig is not null)
                {
                    index = ++springCount;
                    springs.Append('\'').Append(Convert.ToBase64String(rig)).Append("',\n");
                }
                rigIndexes.Add(gpu.SourcePath, index);
            }
            if (index > 0)
            {
                records.Append(FormattableString.Invariant($"['{id:x16}']={index},\n"));
                if (registered) originalOverrides.Append(FormattableString.Invariant($"['{id:x16}']=true,\n"));
            }
        }
        var assets = new StringBuilder();
        foreach (var (key, owner) in found.OrderBy(it => it.Key.TypeId).ThenBy(it => it.Key.FileId))
            if (owner.Valid && !owner.Ambiguous) assets.Append(FormattableString.Invariant($"['{key.TypeId:x16}{key.FileId:x16}']=true,\n"));

        var offsets = new StringBuilder();
        var start = 72 + 32 + 80 * table.Count;
        foreach (var config in Configs)
        {
            var length = input[config.Id].Length;
            offsets.Append(FormattableString.Invariant($"{config.Name}={{{start},{length}}},"));
            start += length;
        }
        var locator = $"path='{relativePatch}',configs={{{offsets}}}";
        input[Physical] = Bind(input[Physical], locator + $",originals={{\n{records}}},springs={{\n{springs}}},units={{\n{bindings}}},originalOverrides={{\n{originalOverrides}}}");
        if (Script(input[Avatar]).Contains(NativeFirstSlot, StringComparison.Ordinal) || nativeFirst is not null)
            input[Avatar] = BindNativeFirst(input[Avatar], nativeFirst, blinkLayouts, manualRoutes);
        else
            input[Avatar] = Bind(input[Avatar], locator + $",assets={{\n{assets}}}");
        return await UsePreparedPatchAsync(plan, outputRoot, template, WritePatch(header, table, input), issues, token).ConfigureAwait(false);
    }

    private static async ValueTask<ApplyPlan> PrepareSplitAsync(ApplyPlan plan, string outputRoot,
        IReadOnlyList<DeploymentPatchMapping> baselines,
        IReadOnlyDictionary<DeploymentPatchMapping, IReadOnlyList<PatchTocEntry>> tables,
        IReadOnlySet<AssetKey> templateKeys, IReadOnlyDictionary<ulong, OfflineBlinkDeployment.Layout>? blinkLayouts, CancellationToken token, string? nativeFirst, string? manualRoutes, string? mdl3Data)
    {
        // Chef and the MDL3 host read the same split configuration resources. Only rewrite
        // an intact winning bundle; a later partial override must never be bypassed.
        var candidates = baselines.Where(m => tables.TryGetValue(m, out var rows)
            && rows.Count == templateKeys.Count && templateKeys.SetEquals(rows.Select(e => e.AssetKey))).ToArray();
        var winner = candidates.LastOrDefault();
        if (nativeFirst is not null && candidates.Length != 1)
            throw new InvalidDataException("原生优先换甲需要且只能启用一套 R27-NativeFirst 配套；旧 R27/B2 请关闭。");
        if (winner is null) return plan;
        if (nativeFirst is not null && tables.Any(t => t.Key != winner && t.Value.Any(e => templateKeys.Contains(e.AssetKey))))
            throw new InvalidDataException("检测到会同时写入的旧骨架运行时；请只启用 R27-NativeFirst 配套。");
        ApplyPlan UncertainWinner() => plan with
        {
            Issues = plan.Issues.Append(new CoreIssue(CoreIssueSeverity.Warning, "OfflineBlinkPhysicsOverride",
                "检测到其他补丁遮盖或影响骨架物理配套，未重绑眨眼头件的弹簧配置；请在配置页只保留一套完整配套。",
                winner.SourcePath, winner.NodeId)).ToArray(),
        };
        var table = tables[winner];
        if (baselines.Any(m => m != winner && m.ArchiveHex16 == Archive && m.TargetPatchIndex >= winner.TargetPatchIndex
            && (!tables.TryGetValue(m, out var rows) || rows.Any(e => templateKeys.Contains(e.AssetKey)))))
        {
            if (nativeFirst is not null) throw new InvalidDataException("无法验证 R27-NativeFirst 是最终生效的配套。");
            return UncertainWinner();
        }
        // Don't infer a cross-archive override order. Our supported split companions live in Archive.
        var scanner = new PatchTocScanner();
        foreach (var map in baselines.Where(m => m.ArchiveHex16 != Archive))
        {
            if ((await scanner.ScanEntriesAsync(map.SourcePath, token).ConfigureAwait(false)).Any(e => templateKeys.Contains(e.AssetKey)))
            {
                if (nativeFirst is not null) throw new InvalidDataException("R27-NativeFirst 存在跨归档 Lua 冲突。");
                return UncertainWinner();
            }
        }
        var (header, input) = await ReadResourcePayloadsAsync(winner.SourcePath, table, token).ConfigureAwait(false);
        if (!IsSplitCompanion(input)
            || Configs.Any(config => !Script(input[config.Id]).StartsWith($"-- HD2-R18-Config: {config.Name} v1\n", StringComparison.Ordinal)))
        {
            if (nativeFirst is not null) throw new InvalidDataException("已启用的 Lua 配套与 R27-NativeFirst 格式不一致。");
            return plan;
        }
        var original = input[Configs[1].Id];
        var updated = blinkLayouts is { Count: > 0 } ? BindBlinkLayouts(original, blinkLayouts) : original;
        if (ReferenceEquals(original, updated) && nativeFirst is null) return plan;
        input[Configs[1].Id] = updated;
        if (nativeFirst is not null) input[Avatar] = BindNativeFirst(input[Avatar], nativeFirst, blinkLayouts, manualRoutes, mdl3Data);
        return await UsePreparedPatchAsync(plan, outputRoot, winner, WritePatch(header, table, input), [], token).ConfigureAwait(false);
    }

    internal static async ValueTask<bool> UsesMdl3DataAsync(ApplyPlan plan, CancellationToken token)
    {
        foreach (var map in plan.PatchMappings.Where(m => m.ArchiveHex16 == Archive && m.SidecarKind == PatchSidecarKind.Base))
            if (await R29Mdl3Companion.IsTemplateAsync(map.SourcePath, token).ConfigureAwait(false)) return true;
        return false;
    }

    private static bool IsSplitCompanion(Dictionary<ulong, byte[]> input)
    {
        var avatar = Script(input[Avatar]);
        var physical = input[Physical].AsSpan(8);
        var vrd = input[Vrd].AsSpan(8);
        if (avatar.StartsWith(R29Mdl3Companion.NativeFirstAddon + "-- HD2-R29-MDL3-", StringComparison.Ordinal)
            || physical.StartsWith("-- HD2-R29-MDL3-"u8) || vrd.StartsWith("-- HD2-R29-MDL3-"u8))
        {
            // Both former addons must be inert. A mixed MDL + Chef pair would leave a second writer.
            return avatar.StartsWith(R29Mdl3Companion.Host, StringComparison.Ordinal)
                && physical.SequenceEqual("-- HD2-R29-MDL3-Hosted: physbone v1\nreturn nil\n"u8)
                && vrd.SequenceEqual("-- HD2-R29-MDL3-Hosted: vrd-control v1\nreturn nil\n"u8);
        }
        return physical.StartsWith("-- HD2-Addon: mods/hd2modmanager/physbone\n"u8);
    }

    private static async ValueTask<ApplyPlan> UsePreparedPatchAsync(ApplyPlan plan, string outputRoot,
        DeploymentPatchMapping template, byte[] patch, IReadOnlyList<CoreIssue> issues, CancellationToken token)
    {
        var digest = Convert.ToHexString(SHA256.HashData(patch)).ToLowerInvariant();
        var folder = Directory.CreateDirectory(Path.Combine(outputRoot, digest)).FullName;
        var target = Path.Combine(folder, Archive + ".patch_0");
        if (!File.Exists(target))
        {
            var scratch = Path.Combine(folder, $"{Guid.NewGuid():N}.tmp");
            try
            {
                await File.WriteAllBytesAsync(scratch, patch, token).ConfigureAwait(false);
                try { File.Move(scratch, target, overwrite: false); }
                catch (IOException) when (File.Exists(target)) { }
            }
            finally { File.Delete(scratch); }
        }
        await using (var file = File.OpenRead(target))
            if (!Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false)).Equals(digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("R27 免扫描部署缓存与内容哈希不符；请清理对应缓存后重新应用。");
        return plan with
        {
            Operations = plan.Operations.Select(o => o.Kind == ApplyOperationKind.DeployPatch && o.TargetPath.Equals(template.TargetPath, StringComparison.OrdinalIgnoreCase) ? o with { SourcePath = target } : o).ToArray(),
            PatchMappings = plan.PatchMappings.Select(m => m == template ? m with { SourcePath = target } : m).ToArray(),
            Issues = plan.Issues.Concat(issues).ToArray(),
        };
    }

    private sealed record UnitWinner(DeploymentPatchMapping Mapping, PatchTocEntry Entry, bool Valid, bool Ambiguous);
    private static void Merge<TKey>(Dictionary<TKey, UnitWinner> winners, TKey key, UnitWinner candidate) where TKey : notnull
    {
        if (!winners.TryGetValue(key, out var old)) winners.Add(key, candidate);
        else if (old.Ambiguous || old.Mapping.ArchiveHex16 != candidate.Mapping.ArchiveHex16) winners[key] = old with { Ambiguous = true };
        else if (old.Mapping.TargetPatchIndex == candidate.Mapping.TargetPatchIndex) winners[key] = old with { Valid = false };
        else if (old.Mapping.TargetPatchIndex < candidate.Mapping.TargetPatchIndex) winners[key] = candidate;
    }
    private static bool Range(ulong offset, uint size, long length) => size == 0 || (offset <= MaxExactLuaInteger && offset <= (ulong)length && size <= (ulong)length - offset);
    private static string RelativePatch(DeploymentPatchMapping m)
    {
        if (m.ArchiveHex16.Length != 16 || !m.ArchiveHex16.All(Uri.IsHexDigit) || m.TargetPatchIndex < 0)
            throw new InvalidDataException("R27 免扫描的部署补丁定位信息无效。");
        return FormattableString.Invariant($"data/{m.ArchiveHex16}.patch_{m.TargetPatchIndex}");
    }
    private static string Script(byte[] data) => Utf8.GetString(data, 8, data.Length - 8);
    private static bool TryHex(string text, out ulong id) => ulong.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out id) && text.Length == 16;
    private static async ValueTask<bool> MatchesUnitPayloadAsync(string path, PatchTocEntry entry, string expected, CancellationToken token)
    {
        await using var file = File.OpenRead(path);
        file.Position = checked((long)entry.TocDataOffset);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var remaining = entry.TocDataSize;
        var buffer = new byte[Math.Min(remaining, 64 * 1024u)];
        while (remaining > 0)
        {
            var count = (int)Math.Min(remaining, (uint)buffer.Length);
            await file.ReadExactlyAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            hash.AppendData(buffer, 0, count);
            remaining -= (uint)count;
        }
        return Convert.ToHexString(hash.GetHashAndReset()).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }
    private static byte[] BindBlinkLayouts(byte[] payload, IReadOnlyDictionary<ulong, OfflineBlinkDeployment.Layout> layouts)
    {
        var lines = Script(payload).Split('\n');
        // A duplicate Unit registration does not certify which layout its J rows belong to.
        var unique = new HashSet<ulong>();
        var duplicates = new HashSet<ulong>();
        foreach (var line in lines)
        {
            if (!line.StartsWith("L|", StringComparison.Ordinal)) continue;
            var key = line.Split('|', 3);
            if (key.Length == 3 && TryHex(key[1], out var id) && !unique.Add(id)) duplicates.Add(id);
        }
        var promoted = new Dictionary<ulong, OfflineBlinkDeployment.Layout>();
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("L|", StringComparison.Ordinal)) continue;
            var row = lines[i].Split('|', 7);
            if (row.Length != 7 || row[2] != "independent_model" || !TryHex(row[1], out var id)
                || duplicates.Contains(id) || !layouts.TryGetValue(id, out var layout)) continue;
            var cr = row[6].EndsWith('\r');
            if (!row[6].TrimEnd('\r').Equals(layout.Head.NeutralToc, StringComparison.OrdinalIgnoreCase)
                || !int.TryParse(row[4], NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                || count != layout.NeutralCount) continue;
            row[4] = layout.Head.Count.ToString(CultureInfo.InvariantCulture);
            row[6] = layout.Head.BlinkToc.ToLowerInvariant() + (cr ? "\r" : "");
            lines[i] = string.Join('|', row);
            promoted[id] = layout;
        }
        if (promoted.Count == 0) return payload;
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("J|", StringComparison.Ordinal)) continue;
            var row = lines[i].Split('|', 10);
            // Count-pinned spring-axis calibration stays valid on the proven unchanged prefix.
            // Never retarget its indices, axes, bind data, or a row for another layout.
            if (row.Length != 10 || !TryHex(row[1], out var id) || !promoted.TryGetValue(id, out var layout)
                || !int.TryParse(row[4], NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count != layout.NeutralCount
                || !HasPrefixIndex(row[3], count) || !HasPrefixIndex(row[6], count)) continue;
            row[4] = layout.Head.Count.ToString(CultureInfo.InvariantCulture);
            lines[i] = string.Join('|', row);
        }
        var bytes = Utf8.GetBytes(string.Join('\n', lines));
        if (bytes.Length > MaxLua - 8) throw new InvalidDataException("眨眼头件的物理配置超过 Chef 4 MiB 限额。");
        var result = new byte[8 + bytes.Length];
        W32(result, 0, (uint)bytes.Length);
        payload.AsSpan(4, 4).CopyTo(result.AsSpan(4));
        bytes.CopyTo(result, 8);
        return result;
    }

    private static bool HasPrefixIndex(string value, int count) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index > 0 && index <= count;

    private static void ParseConfigKeys(string physics, string avatar, Dictionary<ulong, string> layout, HashSet<AssetKey> wanted)
    {
        using var p = new StringReader(physics);
        while (p.ReadLine() is { } line)
        {
            if (!line.StartsWith("L|", StringComparison.Ordinal)) continue;
            var row = line.Split('|', 7);
            if (row.Length < 3 || row[2] != "independent_model") continue;
            if (row.Length != 7 || !TryHex(row[1], out var id) || row[6].Length != 64 || !row[6].All(Uri.IsHexDigit)
                || !layout.TryAdd(id, row[6]))
                throw new InvalidDataException("R27 单骨架设置缺少唯一 Unit SHA-256。");
        }
        using var a = new StringReader(avatar);
        while (a.ReadLine() is { } line)
        {
            if (!line.StartsWith("P|", StringComparison.Ordinal)) continue;
            var row = line.Split('|', 7);
            if (row.Length < 6 || !TryHex(row[3], out var machine)) throw new InvalidDataException("R27 动画配置缺少有效的状态机 ID。");
            wanted.Add(new AssetKey(Machine, machine));
            foreach (var sample in row[5].Split(','))
            {
                if (!TryHex(sample, out var id)) throw new InvalidDataException("R27 动画配置缺少有效的采样 ID。");
                wanted.Add(new AssetKey(Clip, id));
            }
        }
    }
    private static async ValueTask<bool> HasTemplateSlotAsync(string path, PatchTocEntry entry, CancellationToken token)
    {
        try
        {
            await using var file = File.OpenRead(path);
            if (entry.TocDataSize < Slot.Length + 8 || !Range(entry.TocDataOffset, entry.TocDataSize, file.Length)) return false;
            file.Position = (long)entry.TocDataOffset;
            var bytes = new byte[Math.Min(entry.TocDataSize, 256u)];
            await file.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            return Encoding.ASCII.GetString(bytes).Contains(Slot, StringComparison.Ordinal);
        }
        catch (IOException) { return false; }
    }
    private static async Task<(byte[] Header, Dictionary<ulong, byte[]> Resources)> ReadResourcePayloadsAsync(string path, IReadOnlyList<PatchTocEntry> entries, CancellationToken token)
    {
        await using var file = File.OpenRead(path);
        var header = new byte[104];
        await file.ReadExactlyAsync(header, token).ConfigureAwait(false);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 0xf0000011
            || BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)) != 1
            || BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8)) != entries.Count
            || BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(80)) != Lua)
            throw new InvalidDataException("R27 配套不是标准 Chef 补丁布局。");
        var result = new Dictionary<ulong, byte[]>();
        foreach (var e in entries)
        {
            if (e.TocDataSize is < 8 or > MaxLua || e.StreamSize != 0 || e.GpuResourceSize != 0 || !Range(e.TocDataOffset, e.TocDataSize, file.Length))
                throw new InvalidDataException("R27 Lua 资源长度或类型布局不符。");
            var bytes = new byte[e.TocDataSize];
            file.Position = (long)e.TocDataOffset;
            await file.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes) != bytes.Length - 8 || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)) != 2)
                throw new InvalidDataException("R27 Lua 资源版本前缀不符。");
            result.Add(e.AssetKey.FileId, bytes);
        }
        return (header, result);
    }
    private static byte[] Bind(byte[] payload, string data)
    {
        var script = Script(payload);
        var at = script.IndexOf(Slot, StringComparison.Ordinal);
        if (at < 0 || script.IndexOf(Slot, at + Slot.Length, StringComparison.Ordinal) != -1)
            throw new InvalidDataException("R27 Lua 缺少唯一的部署清单入口。");
        var source = script[..at] + "local __hd2_deploy = {" + data + "}" + script[(at + Slot.Length)..];
        if (Utf8.GetByteCount(source) > MaxLua - 8)
            throw new InvalidDataException("R27 部署清单超出 Chef 的单 Lua 资源 4 MiB 上限；请减少同一配置中的物理模型数量。");
        var bytes = new byte[8 + Utf8.GetByteCount(source)];
        W32(bytes, 0, (uint)bytes.Length - 8); W32(bytes, 4, 2);
        Utf8.GetBytes(source.AsSpan(), bytes.AsSpan(8));
        return bytes;
    }
    private static byte[] BindNativeFirst(byte[] payload, string? route,
        IReadOnlyDictionary<ulong, OfflineBlinkDeployment.Layout>? blinkLayouts, string? manualRoutes, string? mdl3Data = null)
    {
        if (route is null) return payload;
        if (blinkLayouts is { Count: > 0 }) route = PromoteBlinkCounts(route, blinkLayouts);
        var source = Script(payload);
        var at = source.IndexOf(NativeFirstSlot, StringComparison.Ordinal);
        if (!source.StartsWith(R29Mdl3Companion.NativeFirstAddon, StringComparison.Ordinal)
            || at < 0 || source.IndexOf(NativeFirstSlot, at + NativeFirstSlot.Length, StringComparison.Ordinal) >= 0)
            throw new InvalidDataException("当前是旧 Lua 路由，请导入并只启用 R27-NativeFirst 配套。");
        source = source[..at] + "local route = " + route + " -- HD2-NATIVE-FIRST-V1" + source[(at + NativeFirstSlot.Length)..];
        // The optional table has its own MDL3-only slot. A Chef/old template gets byte-identical auto routing.
        if (manualRoutes is not null && source.StartsWith(R29Mdl3Companion.Host, StringComparison.Ordinal))
        {
            var slot = source.IndexOf(ManualNativeFirstSlot, StringComparison.Ordinal);
            if (slot >= 0 && source.IndexOf(ManualNativeFirstSlot, slot + ManualNativeFirstSlot.Length, StringComparison.Ordinal) < 0)
            {
                if (blinkLayouts is { Count: > 0 }) manualRoutes = PromoteBlinkCounts(manualRoutes, blinkLayouts);
                var candidate = source[..slot] + "local manualRoutes = " + manualRoutes + " -- HD2-R29-MANUAL-V1"
                    + source[(slot + ManualNativeFirstSlot.Length)..];
                if (Utf8.GetByteCount(candidate) <= MaxLua - 8) source = candidate;
            }
        }
        if (mdl3Data is not null && source.StartsWith(R29Mdl3Companion.Host, StringComparison.Ordinal))
        {
            var slot = source.IndexOf(R29Mdl3Companion.DataSlot, StringComparison.Ordinal);
            if (slot >= 0)
            {
                if (source.IndexOf(R29Mdl3Companion.DataSlot, slot + R29Mdl3Companion.DataSlot.Length, StringComparison.Ordinal) >= 0)
                    throw new InvalidDataException("R29.3 部署数据占位符重复。");
                if (blinkLayouts is { Count: > 0 }) mdl3Data = PromoteBlinkCounts(mdl3Data, blinkLayouts);
                source = source[..slot] + "local deployment = " + mdl3Data + " -- HD2-R29.3-DATA-V1"
                    + source[(slot + R29Mdl3Companion.DataSlot.Length)..];
            }
        }
        var length = Utf8.GetByteCount(source);
        if (length + 8 > MaxLua) throw new InvalidDataException("原生优先路由超出 Chef Lua 资源上限。");
        var bytes = new byte[8 + length];
        W32(bytes, 0, (uint)length); W32(bytes, 4, 2);
        Utf8.GetBytes(source.AsSpan(),bytes.AsSpan(8));
        return bytes;
    }
    /// <summary>
    /// 离线眨眼把头部 Unit 换成"中性前缀 + 眼睑"的布局，节点数会从 <c>NeutralCount</c> 涨到 <c>Head.Count</c>。
    /// 路由里的 <c>variantPieces</c> 计数如果仍写中性值，avatar.lua 的 <c>display_layout</c> 断言会拒绝整次绑定
    /// —— 游戏里的表现就是换甲闪一下又退回原甲，日志是 <c>commit_failed … display_layout:&lt;头件&gt;</c>。
    /// 这里按眨眼布局把计数改成实际赢下的那个值，并在同一件上写 <c>blink=1</c>：眨眼的眼睑动画
    /// 烘在这件 Unit 自己的状态机里，运行时放行它的 FSM 才能继续眨眼（其它显示件出现状态机仍然拒绝）。
    /// </summary>
    internal static string PromoteBlinkCounts(string route, IReadOnlyDictionary<ulong, OfflineBlinkDeployment.Layout> layouts)
    {
        foreach (var (id, layout) in layouts)
        {
            var key = FormattableString.Invariant($"{{id='{id:x16}',count=");
            // 头件并入身体时它不是独立显示件，路由里不会有这条。
            if (!route.Contains(key, StringComparison.Ordinal)) continue;
            var at = 0;
            while ((at = route.IndexOf(key, at, StringComparison.Ordinal)) >= 0)
            {
                var start = at + key.Length;
                var end = route.IndexOf('}', start);
                if (end < 0) throw new InvalidDataException($"眨眼头件 {id:x16} 的路由片段没有闭合。");
                var digits = route[start..end];
                if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                    throw new InvalidDataException($"眨眼头件 {id:x16} 的路由计数不是整数：{digits}");
                // 允许中性值（未提升）与眨眼值（已提升）；别的计数说明布局登记漂移了。
                if (count != layout.NeutralCount && count != layout.Head.Count)
                    throw new InvalidDataException($"眨眼头件 {id:x16} 的路由计数与布局登记不一致。");
                // blink=1：眼睑动画烘在这件 Unit 自己的状态机里，运行时必须放行它的 FSM。
                var piece = FormattableString.Invariant($"{{id='{id:x16}',count={layout.Head.Count},blink=1}}");
                route = route[..at] + piece + route[(end + 1)..];
                at += piece.Length;
            }
        }
        return route;
    }
    private static byte[] WritePatch(byte[] header, IReadOnlyList<PatchTocEntry> original, Dictionary<ulong, byte[]> payloads)
    {
        var order = Configs.Select(c => c.Id).Concat([Vrd, Physical, Avatar]).Select(id => original.Single(e => e.AssetKey.FileId == id)).ToArray();
        var at = 104 + 80 * order.Length;
        var bytes = new byte[at + payloads.Values.Sum(b => b.Length)];
        header.CopyTo(bytes, 0);
        W32(bytes, 32, (uint)bytes.Length);
        for (var i = 0; i < order.Length; i++)
        {
            var e = order[i]; var body = payloads[e.AssetKey.FileId]; var row = 104 + 80 * i;
            W64(bytes, row, e.AssetKey.FileId); W64(bytes, row + 8, Lua); W64(bytes, row + 16, (ulong)at);
            W64(bytes, row + 40, e.Unknown1); W64(bytes, row + 48, e.Unknown2); W32(bytes, row + 56, (uint)body.Length);
            W32(bytes, row + 68, e.Unknown3); W32(bytes, row + 72, e.Unknown4); W32(bytes, row + 76, (uint)i + 1);
            body.CopyTo(bytes, at); at += body.Length;
        }
        return bytes;
    }
    private static void W32(byte[] bytes, int index, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(index, 4), value);
    private static void W64(byte[] bytes, int index, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(index, 8), value);
}