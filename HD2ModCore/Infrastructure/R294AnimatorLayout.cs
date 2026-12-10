using System.Buffers.Binary;
using System.Security.Cryptography;
using HD2ModAdaptation.PatchReconstruction.UnitMesh;
using HD2GameItemAssets;
using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure;

/// <summary>Proves that a winning independent FSM uses the installed native avatar layout.</summary>
internal sealed class R294AnimatorLayout(int count, string unitSha256, byte[] machine, int[] clipSlots)
{
    internal const ulong Avatar = 0x4d1c334d294dfa97;
    internal const string NativePath = "content/fac_helldivers/cha_avatar/avatar_helldiver";
    private const int MaxMachineBytes = 32 * 1024 * 1024;
    internal static readonly IReadOnlySet<AssetKey> Protected = new HashSet<AssetKey> {
        new(NativeFirstArmorDeployment.UnitAssetTypeId, Avatar), new(0x18dead01056b72e9, Avatar), new(0xa486d4045106165c, Avatar),
    };

    internal int NodeCount => count;
    internal IReadOnlyList<string> LinkBones { get; private set; } = [];

    internal bool Matches(int nodes, string? digest) => nodes == count && unitSha256.Equals(digest, StringComparison.OrdinalIgnoreCase);

    internal static async Task<R294AnimatorLayout?> ReadStockAsync(string dataRoot, CancellationToken token, bool includeLinkBones = false)
    {
        if (!Directory.Exists(dataRoot)) return null;
        try
        {
            // Resolve the unpatched archive (both old loose and new bundled layout).
            const string archive = PatchSkeletonModelBuilder.ReferenceArchive;
            var resolver = new GameDataPackageResolver(dataRoot);
            var toc = await resolver.GetPackageTocAsync(archive,token).ConfigureAwait(false);
            if (toc is null) return null;
            var rows = new PatchTocScanner().ScanEntries(toc.Data,archive,toc.UsesSlimEntryOffset);
            async ValueTask<byte[]?> Read(ulong type,int max)
            {
                var row = rows.SingleOrDefault(r => r.AssetKey == new AssetKey(type,Avatar));
                if (row is null || row.TocDataSize == 0 || row.TocDataSize > max) return null;
                var bytes = await resolver.GetPackageResourceAsync(archive,row.TocDataOffset,row.TocDataSize,token).ConfigureAwait(false);
                return bytes?.Length == row.TocDataSize ? bytes : null;
            }
            var unit = await Read(NativeFirstArmorDeployment.UnitAssetTypeId,8*1024*1024).ConfigureAwait(false);
            if (unit is null || unit.Length < 56 || U64(unit,8)!=Avatar || U64(unit,32)!=Avatar) return null;
            var graph = U32(unit,52); Need(unit,graph,16);
            var nodes = U32(unit,graph);
            if (graph < 56 || nodes is <20 or >2048) return null;
            Need(unit,graph,16+136*nodes);
            var fsm = await Read(0xa486d4045106165c,MaxMachineBytes).ConfigureAwait(false);
            if (fsm is null) return null;
            var slots = ClipSlots(fsm);
            if (slots.Length == 0) return null;
            var layout = new R294AnimatorLayout(nodes,Convert.ToHexString(SHA256.HashData(unit)),fsm,slots);
            if (includeLinkBones)
            {
                try
                {
                    var bones = await Read(0x18dead01056b72e9,1024*1024).ConfigureAwait(false);
                    if (bones is not null) layout.LinkBones = LinkNames(unit, graph, nodes, bones);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                    or InvalidOperationException or OverflowException or ArgumentException)
                {
                    // An unavailable auxiliary bone list must not invalidate an existing FSM proof.
                }
            }
            return layout;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or InvalidOperationException or OverflowException or ArgumentException)
        {
            return null; // unavailable proof must not grant access to a new animator
        }
    }

    private static string[] LinkNames(byte[] unit, int graph, int nodes, byte[] bones)
    {
        var names = new UnitBoneNamesReader().Read(bones);
        var hashes = Enumerable.Range(0, nodes).Select(i =>
            BinaryPrimitives.ReadUInt32LittleEndian(unit.AsSpan(graph + 16 + 132 * nodes + 4 * i)))
            .GroupBy(h => h).Where(g => g.Count() == 1).Select(g => g.Key).ToHashSet();
        return names.Hashes.Zip(names.Names).Where(pair => hashes.Contains(pair.First) && pair.Second.Length is > 0 and <= 64
                && pair.Second.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
                && (uint)(StingrayHash.Murmur64A(pair.Second) >> 32) == pair.First)
            .OrderBy(pair => pair.First).Select(pair => pair.Second).Distinct().ToArray();
    }

    internal async ValueTask<bool> VerifyRekeyAsync(PatchTocEntry row, IReadOnlySet<ulong> clips, CancellationToken token)
    {
        if (row.TocDataSize != machine.Length || row.StreamSize != 0 || row.GpuResourceSize != 0) return false;
        try
        {
            using var file = File.OpenRead(row.SourceFilePath);
            file.Position = checked((long)row.TocDataOffset);
            var bytes = new byte[machine.Length];
            await file.ReadExactlyAsync(bytes,token).ConfigureAwait(false);
            return OnlyRekey(machine,bytes,clipSlots,clips);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OverflowException)
        {
            return false;
        }
    }

    internal static bool OnlyRekey(ReadOnlySpan<byte> source, ReadOnlySpan<byte> target, int[] slots, IReadOnlySet<ulong> clips)
    {
        if (source.Length != target.Length || slots.Length == 0 || clips.Count == 0) return false;
        var ids = new Dictionary<ulong,ulong>();
        var newIds = new HashSet<ulong>();
        var cursor = 0;
        foreach (var at in slots)
        {
            if (at < cursor || at > source.Length-8 || !source[cursor..at].SequenceEqual(target[cursor..at])) return false;
            var old = U64(source,at);
            var next = U64(target,at);
            if (next == old || !clips.Contains(next)) return false;
            if (ids.TryGetValue(old,out var previous)) { if (previous != next) return false; }
            else { if (!newIds.Add(next)) return false; ids.Add(old,next); }
            cursor = at+8;
        }
        // The companion may carry extra clips; every referenced clip must be in its verified winning set.
        return source[cursor..].SequenceEqual(target[cursor..]);
    }

    // Same bounds/relative offsets as independent_animation.animation_slots.
    // Only parse the installed source, not offsets supplied by the candidate FSM.
    private static int[] ClipSlots(byte[] data)
    {
        Need(data,0,76);
        var layers = U32(data,4); var root = U32(data,8);
        if (layers is <1 or >128 || U32(data,root) != layers) return [];
        Need(data,root,4+4*layers);
        var slots = new HashSet<int>();
        var statesSeen = 0;
        var slotsSeen = 0;
        for (var i=0;i<layers;i++)
        {
            var layer = checked(root+U32(data,root+4+4*i)); Need(data,layer,12);
            var states = U32(data,layer+8);
            if (states > 100000-statesSeen) return [];
            statesSeen += states; Need(data,layer,12+4*states);
            for (var j=0;j<states;j++)
            {
                var state = checked(layer+U32(data,layer+12+4*j)); Need(data,state,20);
                var refs = U32(data,state+12);
                if (refs == 0) continue;
                if (refs > 200000-slotsSeen) return [];
                slotsSeen += refs;
                var at = checked(state+U32(data,state+16)); Need(data,at,8*refs);
                for (var k=0;k<refs;k++) slots.Add(at+8*k);
            }
        }
        return slots.Order().ToArray();
    }

    private static int U32(ReadOnlySpan<byte> bytes,int at)
    {
        Need(bytes,at,4);
        return checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]));
    }
    private static ulong U64(ReadOnlySpan<byte> bytes,int at) => BinaryPrimitives.ReadUInt64LittleEndian(bytes[at..]);
    private static void Need(ReadOnlySpan<byte> bytes,int at,int size)
    {
        if (at < 0 || size < 0 || at > bytes.Length-size) throw new InvalidDataException("Invalid stock animator range.");
    }
}
