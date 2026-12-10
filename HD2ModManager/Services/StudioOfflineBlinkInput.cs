using System.IO;
using System.Text.Json;
using HD2ModAdaptation.PatchReconstruction.UnitMesh;
using HD2ModCore.Infrastructure;
using HD2ModManager.ViewModels;

namespace HD2ModManager.Services;

/// <summary>Sidecar from this import's private extraction, plus the optional original VPK for legacy aliases.</summary>
internal sealed record StudioOfflineBlinkInput(string SidecarPath, string SidecarSha256, double RelativeScale,
    string HeadUnit, string? SourceVpkPath, string? SourceVpkSha256)
{
    private const string SidecarSuffix = ".shapekeys.json";
    internal sealed record Probe(StudioOfflineBlinkInput? Input, string? Error, bool NeedsSource = false);

    internal static bool HasSidecar(PatchSkeletonZipGroup group)
        => group.Scan.PatchPaths.Any(patch => File.Exists(patch + SidecarSuffix));

    internal static async Task<Probe> FindAsync(PatchSkeletonZipGroup group, string sourceZip, double scale,
        CancellationToken token, string? selectedVpk = null)
    {
        if (!group.IsPhysBoneStudioExport || !VpkModelScalePolicy.IsValid(scale))
            return new(null, "不是受支持的 Studio 导出或模型倍率无效。");
        var modelPatches = group.Scan.Entries.Where(e => e.AssetKey.TypeId == PatchUnitMeshReader.UnitTypeId)
            .Select(e => e.SourceFilePath).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        if (modelPatches.Length != 1 || !File.Exists(modelPatches[0] + SidecarSuffix))
            return new(null, "找不到唯一的模型 Patch 与同名形态键附件。");
        var sidecar = modelPatches[0] + SidecarSuffix;

        async Task<Probe> InspectAsync(string? vpk)
        {
            var result = await VpkOfflineBlinkBuildService.ProbeStudioAsync(sidecar, vpk, token).ConfigureAwait(false);
            if (result.ExitCode != 0)
                return new(null, Hd2ModProcess.Explain(result, "Studio 眨眼预检"));
            using var report = JsonDocument.Parse(result.Output);
            var data = report.RootElement;
            switch (data.GetProperty("status").GetString())
            {
                case "ready":
                    var vpkSha = data.GetProperty("sourceVpkSha256").GetString();
                    return new(new(sidecar, data.GetProperty("sidecarSha256").GetString()!, scale,
                        data.GetProperty("headUnit").GetString()!, vpkSha is null ? null : vpk, vpkSha), null);
                case "needs-source-vpk":
                    return new(null, "旧版 Studio 包里的 blink 名称不能确认是眼睑。需选择与导出记录匹配的源 VPK。", true);
                case "unavailable":
                    return new(null, $"Studio 眨眼预检未通过：{data.GetProperty("reason").GetString()}");
                default:
                    return new(null, "无法识别 Studio 眨眼预检结果，请更新完整管理器。");
            }
        }

        try
        {
            var probe = await InspectAsync(selectedVpk).ConfigureAwait(false);
            if (!probe.NeedsSource || selectedVpk is not null) return probe;
            // Names merely locate candidates. The runtime verifies the original MDL hash and
            // its actual blink rules against the ZIP; it never trusts a same-named VPK alone.
            var neighbor = Path.ChangeExtension(sourceZip, ".vpk");
            var directory = Path.GetDirectoryName(sourceZip)!;
            var parent = Path.GetDirectoryName(directory);
            var candidates = parent is null ? new[] { neighbor } : new[] { neighbor, Path.Combine(parent, Path.GetFileName(neighbor)) };
            foreach (var candidate in candidates.Where(File.Exists))
            {
                var result = await InspectAsync(candidate).ConfigureAwait(false);
                if (result.Input is not null) return result;
            }
            return probe;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
            or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            // Optional blink data must not prevent importing an otherwise valid model.
            return new(null, $"无法运行 Studio 眨眼预检：{error.Message}");
        }
    }
}
