using System.Globalization;
using System.Text;
using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure;

/// <summary>Cook appearance and physics tables from the effective plan, not from a saved F9 selection.</summary>
internal static class R29Mdl3Deployment
{
    private const ulong Unit = 0xe0a48d0be9a7453f;
    private static readonly uint[] Slots = [2, 3, 4, 5, 6, 7];
    internal sealed record Model(ModNodeId Node, string Name, IReadOnlyDictionary<ulong,int> Parts);
    private sealed record Loadout(uint Mask, ulong[] Required, ulong[] Allowed);
    private sealed record Preset(uint ItemId, ulong Head, (int Index, Loadout? Body)[] Bodies);
    internal sealed record Result(string Data, string? RegularAvatar);

    internal static async ValueTask<Result> BuildAsync(ApplyPlan plan, GameDataAuthoritySnapshot authority,
        IEnumerable<Model> models, List<CoreIssue> issues, CancellationToken token, LibrarySnapshot? regularLibrary,
        Lazy<Task<R294AnimatorLayout?>> stockAnimator)
    {
        var catalog = BuildCatalog(authority, out var nativeIds, out var presets);
        var modelList = models.ToArray();
        var displayIds = modelList.SelectMany(m => m.Parts.Keys).ToHashSet();
        var scanner = new PatchTocScanner();
        var overridden = new SortedSet<ulong>();
        var winners = new Dictionary<ulong, DeploymentPatchMapping>();
        var nativeWinners = new Dictionary<ulong, R299RegularAppearance.Winner>();
        var ambiguous = new HashSet<ulong>();
        var stockUnchanged = true;
        foreach (var map in plan.PatchMappings.Where(m => m.SidecarKind == PatchSidecarKind.Base).OrderBy(m => m.TargetPatchIndex))
            foreach (var row in await scanner.ScanEntriesAsync(map.SourcePath, token).ConfigureAwait(false))
            {
                if (regularLibrary is not null && R294AnimatorLayout.Protected.Contains(row.AssetKey)) stockUnchanged = false;
                if (row.AssetKey.TypeId != Unit) continue;
                var id = row.AssetKey.FileId;
                if (nativeIds.Contains(id))
                {
                    overridden.Add(id);
                    if (regularLibrary is not null)
                    {
                        if (nativeWinners.TryGetValue(id, out var prior) &&
                            (prior.Map.ArchiveHex16 != map.ArchiveHex16 || prior.Map.TargetPatchIndex == map.TargetPatchIndex))
                            ambiguous.Add(id);
                        nativeWinners[id] = new(map, row);
                    }
                }
                if (displayIds.Contains(row.AssetKey.FileId)) winners[row.AssetKey.FileId] = map;
            }
        var rigs = new List<string>();
        foreach (var model in modelList)
        {
            try
            {
                var groups = model.Parts.Where(p => winners.TryGetValue(p.Key, out var m) && m.NodeId == model.Node)
                    .GroupBy(p => winners[p.Key]);
                foreach (var group in groups)
                {
                    var source = group.Key;
                    var gpu = plan.PatchMappings.SingleOrDefault(m => m.NodeId == source.NodeId
                        && m.ArchiveHex16 == source.ArchiveHex16 && m.TargetPatchIndex == source.TargetPatchIndex
                        && m.SidecarKind == PatchSidecarKind.GpuResources);
                    if (gpu is null) continue;
                    var (spring, driver) = await PhysBoneStudioPatch.ReadMdl3CarrierAsync(gpu.SourcePath, token).ConfigureAwait(false);
                    if (spring is null) continue;
                    var parts = List(group.OrderBy(p => p.Key).Select(p => FormattableString.Invariant($"{{id={Id(p.Key)},count={p.Value}}}")));
                    rigs.Add($"{{spring='{Convert.ToBase64String(spring)}',"
                        + (driver is null ? "" : $"driver='{Convert.ToBase64String(driver)}',") + $"parts={parts}}}");
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                issues.Add(new(CoreIssueSeverity.Warning, "R29Mdl3PosePayloadRejected",
                    $"「{model.Name}」的 R29.3 物理载荷未通过校验：{ex.Message}", null, model.Node));
            }
        }
        var regular = "";
        string? regularAvatar = null;
        if (regularLibrary is not null && stockUnchanged && nativeWinners.Count > 0
            && await stockAnimator.Value.ConfigureAwait(false) is { LinkBones.Count: > 0 } native)
        {
            foreach (var id in ambiguous) nativeWinners.Remove(id);
            var rows = await BuildRegularAsync(plan, presets, nativeWinners, regularLibrary, issues, token).ConfigureAwait(false);
            if (rows.Count > 0)
            {
                regular = ",regular=" + List(rows) + ",regularBones=" + List(native.LinkBones.Select(Name));
                regularAvatar = FormattableString.Invariant($"{{id={Id(R294AnimatorLayout.Avatar)},count={native.NodeCount},machine='{R294AnimatorLayout.NativePath}'}}");
            }
        }
        return new("{version=1," + catalog + ",overridden=" + Set(overridden) + ",rigs=" + List(rigs) + regular + "}", regularAvatar);
    }

    private static async ValueTask<List<string>> BuildRegularAsync(ApplyPlan plan, IReadOnlyList<Preset> presets,
        IReadOnlyDictionary<ulong,R299RegularAppearance.Winner> winners, LibrarySnapshot library, List<CoreIssue> issues, CancellationToken token)
    {
        var results = new List<string>();
        var parts = new Dictionary<ulong,R299RegularAppearance.Part?>();
        foreach (var preset in presets)
        {
            if (!winners.TryGetValue(preset.Head, out var head) || head.Map.NodeId is not { } owner
                || !library.Nodes.TryGetValue(owner, out var node) || !R299RegularAppearance.CanSpawn(head.Map)
                || string.IsNullOrWhiteSpace(node.Metadata.Name)) continue;
            var variants = new List<string>();
            foreach (var (index, body) in preset.Bodies)
            {
                if (body is null || body.Allowed.Any(id => !winners.TryGetValue(id, out var w)
                        || w.Map.NodeId != owner || !R299RegularAppearance.CanSpawn(w.Map))) continue;
                // Do not merge equipment from different mods or borrow vanilla layers. Highest layer
                // in each core slot is mandatory; lower layers draw only if they really carry geometry.
                var all = new[] { preset.Head }.Concat(body.Required).Concat(body.Allowed).Distinct().ToArray();
                var loaded = new List<R299RegularAppearance.Part>();
                foreach (var id in all)
                {
                    if (!parts.TryGetValue(id, out var part))
                    {
                        try { part = await R299RegularAppearance.ReadAsync(plan, winners[id], token).ConfigureAwait(false); }
                        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
                            or InvalidOperationException or OverflowException or UnauthorizedAccessException)
                        {
                            issues.Add(new(CoreIssueSeverity.Warning, "R299RegularAppearanceRejected",
                                $"「{node.Metadata.Name}」的 Unit {id:x16} 未通过幻化布局校验：{ex.Message}", null, owner));
                            part = null;
                        }
                        parts[id] = part;
                    }
                    if (part is null) break;
                    loaded.Add(part);
                }
                if (loaded.Count != all.Length || !loaded[0].Visible
                    || loaded.Any(p => !p.Visible && body.Required.Contains(p.Id))) continue;
                var owned = List(loaded.Select(p => FormattableString.Invariant($"[{Id(p.Id)}]={p.Count}")));
                var display = List(loaded.Where(p => p.Visible).Select(p => FormattableString.Invariant($"{{id={Id(p.Id)},count={p.Count}}}")));
                variants.Add(FormattableString.Invariant($"{{mask={body.Mask},head={Id(preset.Head)},loadout={index},owned={owned},parts={display}}}"));
            }
            if (variants.Count > 0)
                results.Add(FormattableString.Invariant($"{{key='patch-{owner.Value:N}-{preset.ItemId}',name={Name(node.Metadata.Name)},variants={List(variants)}}}"));
        }
        return results;
    }

    private static string BuildCatalog(GameDataAuthoritySnapshot authority, out HashSet<ulong> nativeIds, out List<Preset> regularPresets)
    {
        var kits = authority.Kits;
        var armor = kits.Where(k => k.Kind == GameDataEquipmentKitKind.Armor).OrderBy(k => k.ItemId).ToArray();
        var helmets = kits.Where(k => k.Kind == GameDataEquipmentKitKind.Helmet).ToArray();
        var headIds = helmets.SelectMany(NativeFirstArmorTargetResolver.HeadUnits).ToHashSet();
        var bodyIds = armor.SelectMany(k => new uint[] { 0, 1 }.SelectMany(b => NativeFirstArmorDeployment.NativeParts(k, b)))
            .Select(p => p.UnitAssetKey.FileId).ToHashSet();
        nativeIds = bodyIds.Concat(headIds).ToHashSet();
        var types = headIds.Except(bodyIds).Order().Select(id => $"[{Id(id)}]=0")
            .Concat(bodyIds.Except(headIds).Order().Select(id => $"[{Id(id)}]=1"));
        var rows = new List<string>();
        var lookup = new Dictionary<string,int>(StringComparer.Ordinal);
        var presets = new List<string>();
        regularPresets = [];
        foreach (var kit in armor)
        {
            var variants = new[] { MakeLoadout(kit, 0), MakeLoadout(kit, 1) };
            var indices = new List<int>();
            foreach (var v in variants)
            {
                if (v is null) { indices.Add(0); continue; }
                var row = FormattableString.Invariant($"{{mask={v.Mask},required={List(v.Required.Select(Id))},allowed={Set(v.Allowed)}}}");
                if (!lookup.TryGetValue(row, out var i))
                {
                    rows.Add(row);
                    lookup.Add(row, i = rows.Count);
                }
                indices.Add(i);
            }
            var heads = helmets.Where(h => h.SetId == kit.SetId && h.DlcId == kit.DlcId)
                .SelectMany(NativeFirstArmorTargetResolver.HeadUnits).Distinct().ToArray();
            if (heads.Length == 0)
                heads = helmets.Where(h => h.DlcId == kit.DlcId && kit.SetId != 0 && h.SetId == kit.SetId
                        || h.DlcId == kit.DlcId && string.Equals(h.DisplayName.Trim(), kit.DisplayName.Trim(), StringComparison.OrdinalIgnoreCase))
                    .SelectMany(NativeFirstArmorTargetResolver.HeadUnits).Distinct().ToArray();
            if (heads.Length != 1 || indices.All(i => i == 0) || string.IsNullOrWhiteSpace(kit.DisplayName)) continue;
            if (bodyIds.Contains(heads[0])) continue;
            regularPresets.Add(new(kit.ItemId, heads[0], [(indices[0], variants[0]), (indices[1], variants[1])]));
            var id = kit.ItemId.ToString(CultureInfo.InvariantCulture);
            presets.Add($"{{key='native-{id}',name={Name(kit.DisplayName)},head={Id(heads[0])},body={List(indices.Select(i => i.ToString(CultureInfo.InvariantCulture)))}}}");
        }
        return "source=" + List(types) + ",loadouts=" + List(rows) + ",stock=" + List(presets);
    }

    private static Loadout? MakeLoadout(GameDataAuthorityKit kit, uint body)
    {
        var rows = NativeFirstArmorDeployment.NativeParts(kit, body);
        var required = new List<ulong>();
        foreach (var slot in Slots)
        {
            var candidates = rows.Where(p => p.Slot == slot).ToArray();
            if (candidates.Length == 0) return null;
            var layer = candidates.Max(p => p.PieceType);
            var keys = candidates.Where(p => p.PieceType == layer).Select(p => p.UnitAssetKey.FileId).Distinct().ToArray();
            if (keys.Length != 1) return null;
            required.Add(keys[0]);
        }
        var allowed = rows.Select(p => p.UnitAssetKey.FileId).Distinct().Order().ToArray();
        return allowed.Length <= 24 ? new(1u << (int)body, required.Distinct().ToArray(), allowed) : null;
    }

    private static string Id(ulong id) => FormattableString.Invariant($"'{id:x16}'");
    private static string Set(IEnumerable<ulong> ids) => List(ids.Select(id => $"[{Id(id)}]=true"));
    private static string List(IEnumerable<string> items) => "{" + string.Join(',', items) + "}";
    private static string Name(string name)
    {
        var quoted = new StringBuilder("'");
        Span<byte> utf8 = stackalloc byte[4];
        foreach (var rune in name.Trim().EnumerateRunes().Take(160))
        {
            var size = (Rune.IsControl(rune) ? new Rune(' ') : rune).EncodeToUtf8(utf8);
            for (var i = 0; i < size; i++) quoted.Append('\\').Append(utf8[i].ToString("D3", CultureInfo.InvariantCulture));
        }
        return quoted.Append('\'').ToString();
    }
}
