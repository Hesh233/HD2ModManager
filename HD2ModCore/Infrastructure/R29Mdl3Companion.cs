using System.Text;
using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure;

/// <summary>Read-only identification of the MDL3 companion that takes deployment-generated data.</summary>
public static class R29Mdl3Companion
{
    public const string ArchiveHex16 = "9ba626afa44a3aa3";
    internal const string NativeFirstAddon = "-- HD2-Addon: mods/hd2modmanager/armor_animation_route_r18\n";
    internal const string Host = NativeFirstAddon + "-- HD2-R29-MDL3-Host: dev.57 v1\n";
    internal const string DataSlot = "local deployment = nil -- HD2-R29.3-DATA-V1";
    internal const string RegularMarker = "-- HD2-R29.9-REGULAR-APPEARANCE-V1\n";
    private static readonly AssetKey AvatarLua = new(0xa14e8dfa2cd117e2, 0xf6fa9314f44595d6);
    private const int MaxLua = 4 * 1024 * 1024;

    /// <summary>Reads only the patch TOC and script header. A package name or an already-bound script is not a template.</summary>
    public static async ValueTask<bool> IsTemplateAsync(string patchPath, CancellationToken token = default)
        => IsTemplate(await ReadHeaderAsync(patchPath, token).ConfigureAwait(false));

    internal static async ValueTask<bool> SupportsRegularAppearancesAsync(ApplyPlan plan, CancellationToken token)
    {
        foreach (var map in plan.PatchMappings.Where(m => m.ArchiveHex16 == ArchiveHex16 && m.SidecarKind == PatchSidecarKind.Base)
                     .OrderByDescending(m => m.TargetPatchIndex))
        {
            var text = await ReadHeaderAsync(map.SourcePath, token).ConfigureAwait(false);
            if (text is not null) return IsTemplate(text) && text.Contains(RegularMarker, StringComparison.Ordinal);
        }
        return false;
    }

    private static bool IsTemplate(string? text) => text is not null
        && text.StartsWith(Host, StringComparison.Ordinal) && text.Contains(DataSlot, StringComparison.Ordinal);

    private static async ValueTask<string?> ReadHeaderAsync(string patchPath, CancellationToken token)
    {
        var entries = await new PatchTocScanner().ScanEntriesAsync(patchPath, token).ConfigureAwait(false);
        var route = entries.FirstOrDefault(e => e.AssetKey == AvatarLua);
        if (route is null) return null;
        if (route.TocDataSize is < 8 or > MaxLua) return string.Empty;
        // The marker is at the top, before embedded factories. Never read the whole Lua payload here.
        var head = new byte[Math.Min(route.TocDataSize - 8, 512u)];
        await using var file = File.OpenRead(patchPath);
        file.Position = checked((long)route.TocDataOffset + 8);
        await file.ReadExactlyAsync(head, token).ConfigureAwait(false);
        return Encoding.UTF8.GetString(head);
    }
}
