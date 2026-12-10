using HD2ModAdaptation.PatchReconstruction.UnitMesh;
using UnitCustomizationRewriterCore = HD2ModAdaptation.PatchReconstruction.UnitMesh.UnitCustomizationRewriter;

namespace HD2SourceMigration.VpkConversion;

/// <summary>
/// Compatibility entry point for VPK migration. The byte-level implementation lives in
/// HD2ModAdaptation so Patch conversion and canonical rebuilding share the same offset rules.
/// </summary>
public static class UnitCustomizationRewriter
{
    public static (byte[] TocData, UnitMeshModel Model) Rewrite(
        UnitMeshModel model, byte[] tocData, UnitCustomizationInfo customization, List<string> diagnostics)
        => UnitCustomizationRewriterCore.Rewrite(model, tocData, customization, diagnostics);
}
