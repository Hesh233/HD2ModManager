using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure;

/// <summary>Attach a certified, independently numbered eyelid group only to the winning source Units.</summary>
internal static class OfflineBlinkDeployment
{
    private const string Archive = "9ba626afa44a3aa3", Patch = Archive + ".patch_0";
    private const ulong Unit = 0xe0a48d0be9a7453f, Bones = 0x18dead01056b72e9,
        Machine = 0xa486d4045106165c, Clip = 0x931e336d7646cc26;
    private static readonly (string Name, PatchSidecarKind Kind)[] Files =
    [ (Patch, PatchSidecarKind.Base), (Patch + ".gpu_resources", PatchSidecarKind.GpuResources), (Patch + ".stream", PatchSidecarKind.Stream) ];
    internal sealed record Head(ulong Id, string NeutralToc, string NeutralGpu, string BlinkToc, string BlinkGpu, int Count);
    internal sealed record Layout(Head Head, int NeutralCount);
    private sealed record Candidate(ModNodeId Owner, ModNodeId Source, string Path, Head[] Heads, AssetKey[] Dependencies);

    internal static async ValueTask<(ApplyPlan Plan, IReadOnlyDictionary<ulong, Layout> Layouts)> PrepareAsync(
        ApplyPlan plan, Profile profile, LibrarySnapshot snapshot, string mods, CancellationToken token)
    {
        var layouts = new Dictionary<ulong, Layout>();
        if (plan.Issues.Any(i => i.Severity == CoreIssueSeverity.Error)) return (plan, layouts);
        var root = Path.GetFullPath(mods).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var active = profile.Entries.Select(e => e.NodeId).ToHashSet();
        var candidates = new List<Candidate>();
        var issues = plan.Issues.ToList();
        void Warn(ModNodeId id, string path, string reason) => issues.Add(new(CoreIssueSeverity.Warning,
            "OfflineBlinkStale", $"已跳过离线眨眼组：{reason}", path, id));
        foreach (var id in active)
        {
            token.ThrowIfCancellationRequested();
            if (!snapshot.Nodes.TryGetValue(id, out var owner)) continue;
            var node = NodePath(root, owner);
            var folder = Path.Combine(node, "offline-blink");
            if (!Directory.Exists(folder)) continue;
            try
            {
                Plain(folder);
                using var manifest = Load(Path.Combine(folder, "blink.json"));
                var doc = manifest.RootElement;
                Require(Text(doc, "schema") == "hd2-offline-blink-v1", "invalid manifest schema");
                var sourceId = new ModNodeId(ReadGuid(Text(doc, "sourceModelNodeId")));
                Require(active.Contains(sourceId) && snapshot.Nodes.ContainsKey(sourceId) && sourceId != id, "source model is not active");
                Require(plan.PatchMappings.Any(m => m.NodeId == id && m.SidecarKind == PatchSidecarKind.Base), "companion has no active base patch");
                using var metadata = Load(Path.Combine(node, "independent-animation.json"));
                Require(ReadGuid(Text(metadata.RootElement, "sourceModelNodeId")) == sourceId.Value, "independent companion source mismatch");
                var model = NodePath(root, snapshot.Nodes[sourceId]);
                var marker = Path.Combine(model, "offline-blink-token.txt");
                Require(File.Exists(marker), "route token missing (head merge changed)");
                Plain(marker);
                Require(new FileInfo(marker).Length <= 64 && ReadGuid(File.ReadAllText(marker).Trim()) == ReadGuid(Text(doc, "routeToken")), "route token mismatch");
                var wardrobe = Path.Combine(model, "wardrobe.json");
                var merged = false;
                if (File.Exists(wardrobe))
                {
                    using var current = Load(wardrobe);
                    if (current.RootElement.TryGetProperty("headMergeIntoBody", out var value))
                    {
                        Require(value.ValueKind is JsonValueKind.True or JsonValueKind.False, "invalid wardrobe head merge value");
                        merged = value.GetBoolean();
                    }
                }
                Require(doc.GetProperty("headMergeIntoBody").GetBoolean() == merged, "wardrobe head merge mismatch");
                var heads = doc.GetProperty("headUnits").EnumerateArray().Select(h => new Head(Hex(Text(h, "fileId")),
                    Hash(h, "originalTocSha256"), Hash(h, "originalGpuSha256"), Hash(h, "blinkTocSha256"), Hash(h, "blinkGpuSha256"),
                    h.GetProperty("count").GetInt32())).ToArray();
                Require(heads.Length >= 1 && heads.Length <= (merged ? 2 : 1) && heads.Select(h => h.Id).Distinct().Count() == heads.Length,
                    "invalid head Unit set");
                var refs = doc.GetProperty("resources");
                AssetKey[] dep = [new(Bones, Hex(Text(refs, "bones"))), new(Machine, Hex(Text(refs, "machine"))), new(Clip, Hex(Text(refs, "animation")))];
                var fileDigests = doc.GetProperty("files");
                Require(fileDigests.EnumerateObject().Count() == Files.Length, "invalid patch file closure");
                foreach (var file in Files)
                {
                    var path = Path.Combine(folder, file.Name);
                    Require(File.Exists(path), $"missing {file.Name}");
                    Plain(path);
                    Require(new FileInfo(path).Length <= 32_000_000, "blink patch size exceeds limit");
                    await using var stream = File.OpenRead(path);
                    Require(EqualHash(Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)), Hash(fileDigests, file.Name)),
                        $"{file.Name} SHA-256 mismatch");
                }
                candidates.Add(new Candidate(id, sourceId, folder, heads, dep));
            }
            catch (Exception ex) when (BadInput(ex)) { Warn(id, folder, ex.Message); }
        }
        if (candidates.Count == 0) return (plan with { Issues = issues }, layouts);

        var relevant = candidates.SelectMany(c => c.Heads.Select(h => new AssetKey(Unit, h.Id)).Concat(c.Dependencies)).ToHashSet();
        var entries = new Dictionary<AssetKey, List<(DeploymentPatchMapping Mapping, PatchTocEntry Entry)>>();
        var scanner = new PatchTocScanner();
        try
        {
            foreach (var mapping in plan.PatchMappings.Where(m => m.SidecarKind == PatchSidecarKind.Base))
                foreach (var entry in await scanner.ScanEntriesAsync(mapping.SourcePath, token).ConfigureAwait(false))
                {
                    if (!relevant.Contains(entry.AssetKey)) continue;
                    if (!entries.TryGetValue(entry.AssetKey, out var found)) entries.Add(entry.AssetKey, found = []);
                    found.Add((mapping, entry));
                }
        }
        catch (Exception ex) when (BadInput(ex))
        {
            foreach (var c in candidates) Warn(c.Owner, c.Path, "could not validate the active winner: " + ex.Message);
            return (plan with { Issues = issues }, layouts);
        }

        var sidecars = plan.PatchMappings.Where(m => m.SidecarKind == PatchSidecarKind.GpuResources)
            .ToDictionary(m => (m.ArchiveHex16, m.TargetPatchIndex));
        var taken = new HashSet<AssetKey>();
        var output = plan.PatchMappings.ToList();
        var operations = plan.Operations.ToList();
        var next = plan.PatchMappings.Where(m => m.ArchiveHex16 == Archive).Select(m => m.TargetPatchIndex).DefaultIfEmpty(-1).Max() + 1;
        foreach (var c in candidates.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var keys = c.Heads.Select(h => new AssetKey(Unit, h.Id)).Concat(c.Dependencies).ToHashSet();
                Require(!keys.Overlaps(taken), "overlapping blink group");
                Require(c.Dependencies.All(d => !entries.ContainsKey(d)), "blink dependency key is already active");
                var patch = Path.Combine(c.Path, Patch);
                var patchEntries = await scanner.ScanEntriesAsync(patch, token).ConfigureAwait(false);
                Require(patchEntries.Count == keys.Count && keys.SetEquals(patchEntries.Select(e => e.AssetKey))
                    && patchEntries.All(e => e.StreamSize == 0 && (e.AssetKey.TypeId == Unit || e.GpuResourceSize == 0)), "invalid blink dependency closure");
                var map = patchEntries.ToDictionary(e => e.AssetKey);
                var fsm = map[c.Dependencies[1]];
                Require(ReadsOnlyClip(await ReadAsync(patch, fsm.TocDataOffset, fsm.TocDataSize, token).ConfigureAwait(false), c.Dependencies[2].FileId),
                    "blink state machine must be one layer referencing only the baked clip");
                var verified = new List<Layout>();
                foreach (var h in c.Heads)
                {
                    var key = new AssetKey(Unit, h.Id);
                    if (!entries.TryGetValue(key, out var found)) throw new InvalidDataException("no matching neutral head winner");
                    Require(found.Select(f => f.Mapping.ArchiveHex16).Distinct().Count() == 1, "head key appears in multiple archives");
                    var max = found.Max(x => x.Mapping.TargetPatchIndex);
                    var winners = found.Where(x => x.Mapping.TargetPatchIndex == max).ToArray();
                    Require(winners.Length == 1, "ambiguous neutral head winner");
                    var (winner, original) = winners[0];
                    Require(winner.ArchiveHex16 == Archive && winner.NodeId == c.Source, "neutral head winner belongs to another source");
                    Require(original.StreamSize == 0 && sidecars.ContainsKey((Archive, max)), "missing neutral head GPU or unexpected stream");
                    var neutralToc = await ReadAsync(winner.SourcePath, original.TocDataOffset, original.TocDataSize, token).ConfigureAwait(false);
                    Require(NeutralHeadMatches(neutralToc, h.NeutralToc), "neutral head TOC SHA-256 drift");
                    Require(await MatchesGpuAsync(sidecars[(Archive, max)].SourcePath, original.GpuResourceOffset, original.GpuResourceSize,
                        h.NeutralGpu, token).ConfigureAwait(false), "neutral head GPU SHA-256 drift");
                    var bound = map[key];
                    var blinkToc = await ReadAsync(patch, bound.TocDataOffset, bound.TocDataSize, token).ConfigureAwait(false);
                    Require(Matches(blinkToc, h.BlinkToc) && await MatchesGpuAsync(patch + ".gpu_resources", bound.GpuResourceOffset,
                        bound.GpuResourceSize, h.BlinkGpu, token).ConfigureAwait(false), "blink head inner SHA-256 mismatch");
                    Require(U64(blinkToc, 8) == c.Dependencies[0].FileId && U64(blinkToc, 32) == c.Dependencies[1].FileId, "blink head references an unexpected dependency");
                    verified.Add(new Layout(h, ValidateTransformPrefix(neutralToc, blinkToc, h.Count)));
                }
                foreach (var file in Files)
                {
                    var target = Path.Combine(plan.GameDataDirectory, $"{Archive}.patch_{next}" + file.Name[Patch.Length..]);
                    var source = Path.Combine(c.Path, file.Name);
                    output.Add(new(c.Owner, source, target, Archive, 0, next, file.Kind));
                    operations.Add(new(ApplyOperationKind.DeployPatch, target, source, Archive, 0, next, file.Kind, c.Owner));
                }
                next++;
                taken.UnionWith(keys);
                foreach (var layout in verified) layouts.Add(layout.Head.Id, layout);
            }
            catch (Exception ex) when (BadInput(ex)) { Warn(c.Owner, c.Path, ex.Message); }
        }
        return (plan with { Issues = issues, PatchMappings = output, Operations = operations }, layouts);
    }

    /// <summary>
    /// 中立头指纹比对：**忽略 bones_ref 字段**（+0x08，8 字节），其余字节严格比对。
    /// <para>
    /// 物理烘培（<c>physics_bake.write_extended_skeleton</c>）会把模型里每个 Unit 的
    /// <c>bones_ref</c> 改成扩展骨表；眨眼绑定本身也会把它改写成自己那份 helper 骨表。
    /// 这个字段只是"该 Unit 用哪张骨表"的引用，不属于中立头的几何/变换数据。
    /// 旧实现拿整段字节做哈希，于是烘培过的模型在部署期必然被判
    /// <c>neutral head TOC SHA-256 drift</c>，整个眨眼组被静默跳过。
    /// </para>
    /// <para>
    /// 判据与 Python 侧 <c>offline_blink.neutral_digest</c> 严格同构（那边无条件把
    /// +0x08 置零后取 SHA-256），两侧口径必须一致，否则生成期通过、部署期照样 drift。
    /// 认证过的中立头该字段为 0，置零不改变未烘培模型的指纹，向后兼容。
    /// </para>
    /// </summary>
    private static bool NeutralHeadMatches(byte[] neutral, string sha)
    {
        if (Matches(neutral, sha)) return true;
        if (neutral.Length < 0x10) return false;
        var normalized = (byte[])neutral.Clone();
        normalized.AsSpan(0x08, 8).Clear();
        return Matches(normalized, sha);
    }

    private static int ValidateTransformPrefix(byte[] old, byte[] next, int expected)
    {
        var a = U32(old, 52); var b = U32(next, 52);
        var ac = U32(old, a); var bc = U32(next, b);
        Require(ac > 0 && ac < bc && bc == expected && bc <= 4096, "head transform count mismatch");
        a = checked(a + 16); b = checked(b + 16);
        foreach (var stride in new[] { 64, 64, 4, 4 })
        {
            Require(At(old, a, ac * stride).SequenceEqual(At(next, b, ac * stride)), "blink modified the neutral spring/driver transform prefix");
            a = checked(a + ac * stride); b = checked(b + bc * stride);
        }
        return ac;
    }

    private static bool ReadsOnlyClip(byte[] raw, ulong id)
    {
        if (U32(raw, 4) != 1) return false;
        var table = U32(raw, 8);
        if (U32(raw, table) != 1) return false;
        var layer = checked(table + U32(raw, table + 4));
        var states = U32(raw, layer + 8); var slots = 0;
        if (states > 4096) return false;
        for (var i = 0; i < states; i++)
        {
            var state = checked(layer + U32(raw, layer + 12 + i * 4));
            var n = U32(raw, state + 12); var start = checked(state + U32(raw, state + 16));
            if (n > 4096) return false;
            for (var j = 0; j < n; j++)
            {
                if (U64(raw, checked(start + j * 8)) != id) return false;
                slots++;
            }
        }
        return slots != 0;
    }

    private static async Task<byte[]> ReadAsync(string path, ulong offset, uint length, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        Require(length <= 8_000_000, "invalid patch payload range");
        SeekPayload(stream, offset, length);
        var data = new byte[length];
        await stream.ReadExactlyAsync(data, token).ConfigureAwait(false);
        return data;
    }

    // Merged head/torso GPU payloads can exceed the TOC allocation limit. Hash only the entry's slice.
    private static async Task<bool> MatchesGpuAsync(string path, ulong offset, uint length, string sha, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        SeekPayload(stream, offset, length);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[Math.Min(length, 64 * 1024u)];
        while (length > 0)
        {
            var count = (int)Math.Min(length, (uint)buffer.Length);
            await stream.ReadExactlyAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            hash.AppendData(buffer, 0, count);
            length -= (uint)count;
        }
        return EqualHash(Convert.ToHexString(hash.GetHashAndReset()), sha);
    }

    private static void SeekPayload(FileStream stream, ulong offset, uint length)
    {
        var size = (ulong)stream.Length;
        Require(length > 0 && offset <= size && length <= size - offset, "invalid patch payload range");
        stream.Position = (long)offset;
    }

    private static ReadOnlySpan<byte> At(byte[] bytes, int offset, int length)
    {
        Require(offset >= 0 && length >= 0 && offset <= bytes.Length && length <= bytes.Length - offset, "invalid blink payload table");
        return bytes.AsSpan(offset, length);
    }
    private static int U32(byte[] b, int i) => checked((int)BinaryPrimitives.ReadUInt32LittleEndian(At(b, i, 4)));
    private static ulong U64(byte[] b, int i) => BinaryPrimitives.ReadUInt64LittleEndian(At(b, i, 8));
    private static void Require(bool ok, string message) { if (!ok) throw new InvalidDataException(message); }
    private static bool BadInput(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidDataException
        or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException or OverflowException;
    private static string NodePath(string root, ModNode node)
    {
        var path = Path.GetFullPath(Path.Combine(root, node.RelativePath));
        Require(path.StartsWith(root, StringComparison.OrdinalIgnoreCase), "node escapes its library");
        return path;
    }
    private static void Plain(string p) => Require((File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0, "linked blink metadata or patch is not supported");
    private static JsonDocument Load(string path)
    {
        Plain(path);
        Require(new FileInfo(path).Length <= 128_000, "blink metadata exceeds limit");
        return JsonDocument.Parse(File.ReadAllText(path));
    }
    private static string Text(JsonElement o, string p) => o.GetProperty(p).GetString() ?? throw new InvalidDataException($"missing {p}");
    private static string Hash(JsonElement o, string p) { var s = Text(o, p); Require(s.Length == 64 && s.All(Uri.IsHexDigit), $"invalid SHA-256 {p}"); return s; }
    private static ulong Hex(string s) => s.Length == 16 && ulong.TryParse(s, System.Globalization.NumberStyles.AllowHexSpecifier, null, out var id) && id != 0 ? id : throw new InvalidDataException("invalid blink resource ID");
    private static Guid ReadGuid(string s) => Guid.TryParseExact(s, "N", out var id) && id != Guid.Empty ? id : throw new InvalidDataException("invalid blink source or token");
    private static bool EqualHash(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
    private static bool Matches(byte[] data, string sha) => EqualHash(Convert.ToHexString(SHA256.HashData(data)), sha);
}
