using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using HD2ModAdaptation.PatchReconstruction.UnitMesh;
using HD2ModCore.Domain;
using HD2ModCore.Infrastructure;
using Xunit;
using Xunit.Abstractions;

namespace HD2ModCore.Tests;

// Opt-in round trip, staged only for the NativeFirst delivery gate. No executor, no active-library writes.
public sealed class R299ProfileDeploymentTests(ITestOutputHelper output)
{
    private const string Archive = R29Mdl3Companion.ArchiveHex16;
    private const ulong Host = 0xf6fa9314f44595d6;
    private const string RegularKey = "patch-3d7e9e95a9694addacdfde1234d07dac-1561165826";
    private static readonly ModNodeId Legacy = new(Guid.Parse("3d7e9e95-a969-4add-acdf-de1234d07dac"));
    private const string Head = "bfdc0f01475d16c8";
    private static string Env(string key) => Environment.GetEnvironmentVariable(key) ?? throw new InvalidOperationException(key);

    [Fact]
    public async Task ReadsConvertedGeometryAndNativeAnimatorFromDisk()
    {
        var root = Env("HD2_R299_LIBRARY");
        var raw = Path.Combine(root, "转换2", Archive + ".patch_0");
        var scanner = new PatchTocScanner();
        var rows = await scanner.ScanEntriesAsync(raw);
        var payload = new PatchEntryPayloadReader();
        var meshReader = new UnitMeshReader();
        var valid = 0;
        foreach (var row in rows.Where(r => r.AssetKey.TypeId == NativeFirstArmorDeployment.UnitAssetTypeId))
        {
            var p = await payload.ReadPayloadAsync(row, default);
            var m = meshReader.Read(p.TocData, p.GpuResourceData, options: UnitMeshReadOptions.CanonicalSource);
            var geo = UnitGeometryFactsBuilder.Analyze(m);
            if (geo.HasRenderableVisibleGeometry) valid++;
            output.WriteLine($"{row.AssetKey.FileId:x16} nodes={m.TransformNameHashes.Count} meshes={m.Meshes.Count} "
                + string.Join(' ', geo.VisibleMeshes.Select(x => $"{x.MeshInfoIndex}:{x.LodIndex}:{x.VertexCount}:{x.TriangleCount}:{x.Quality}")));
        }
        Assert.Equal(11, valid);
        Assert.NotNull(await R294AnimatorLayout.ReadStockAsync(Env("HD2_R299_GAME_DATA"), default));
    }

    [Fact]
    public async Task CooksWinningRegularModelAndBindsTwoSlotsWithoutDeploying()
    {
        var scratch = Directory.CreateDirectory(Env("HD2_R299_CHECK_ROOT")).FullName;
        var paths = new StoragePaths(Env("HD2_R299_MANAGER"), Env("HD2_R299_LIBRARY"));
        var snapshot = Assert.IsType<LibrarySnapshot>(await new JsonModLibraryStore(paths).TryLoadReadOnlyAsync());
        var profile = Assert.Single(snapshot.Profiles, x => x.Id == snapshot.ActiveProfileId);
        output.WriteLine($"Profile {profile.Revision} {profile.Name}");
        var active = profile.Entries.Select(e => e.NodeId).ToHashSet();
        Assert.Contains(Legacy, active);
        var activeSnapshot = snapshot with { Nodes = snapshot.Nodes.Where(x => active.Contains(x.Key)).ToDictionary() };
        var index = await CoreServices.CreatePatchFileIndexBuilder().BuildAsync(activeSnapshot, paths.ModsDirectory);
        // Preserve real game read access for the native Animator certificate, but no executor exists here.
        var plan = await CoreServices.CreateApplyPlanner().BuildPlanAsync(profile, activeSnapshot, index, Env("HD2_R299_GAME_DATA"));
        Assert.DoesNotContain(plan.Issues, i => i.Severity == CoreIssueSeverity.Error);
        var runtime = Assert.Single(activeSnapshot.Nodes, x => x.Value.RelativePath.StartsWith("[R29.8-NF]", StringComparison.Ordinal)).Key;
        using (var zip = ZipFile.OpenRead(Env("HD2_R299_ZIP")))
            foreach (var suffix in new[] { "", ".stream", ".gpu_resources" })
            {
                var name = Archive + ".patch_0" + suffix;
                Assert.Single(zip.Entries, e => e.Name == name).ExtractToFile(Path.Combine(scratch, name), overwrite: true);
            }
        var oldPlan = plan;
        var substitutions = plan.PatchMappings.Where(m => m.NodeId == runtime).ToDictionary(m => m.TargetPath,
            m => Path.Combine(scratch, Path.GetFileName(m.SourcePath)), StringComparer.OrdinalIgnoreCase);
        plan = plan with {
            PatchMappings = plan.PatchMappings.Select(m => substitutions.TryGetValue(m.TargetPath, out var p) ? m with { SourcePath = p } : m).ToArray(),
            Operations = plan.Operations.Select(o => substitutions.TryGetValue(o.TargetPath, out var p) ? o with { SourcePath = p } : o).ToArray(),
        };
        var registry = await new RuntimeArmorRegistryService(paths, Path.Combine(scratch, "unused-registry")).ReadWorkspaceDocumentOrEmptyAsync();
        ValueTask<NativeFirstArmorDeployment.Result> Cook(ApplyPlan input) => NativeFirstArmorDeployment.BuildAsync(
            input, profile, activeSnapshot, paths.ModsDirectory, paths, default, registry, registry.Enabled, includeMdl3Data: true);
        var cooked = await Cook(plan);
        foreach (var issue in cooked.Issues) output.WriteLine($"{issue.Code}: {issue.Message}");
        var route = Assert.IsType<string>(cooked.Route);
        var data = Assert.IsType<string>(cooked.Mdl3Data);
        Assert.Contains($"key='{RegularKey}'", data, StringComparison.Ordinal);
        Assert.Contains($"id='{Head}',count=114", data, StringComparison.Ordinal);
        Assert.Contains("skeleton=108", route, StringComparison.Ordinal); // installed native rig
        Assert.DoesNotContain(Head, route, StringComparison.Ordinal); // never inject into the automatic matcher
        var old = await Cook(oldPlan);
        Assert.Equal(old.Route, route);
        Assert.DoesNotContain($"key='{RegularKey}'", old.Mdl3Data, StringComparison.Ordinal);
        var disabled = await Cook(plan with { PatchMappings = plan.PatchMappings.Where(m => m.NodeId != Legacy).ToArray() });
        Assert.DoesNotContain($"key='{RegularKey}'", disabled.Mdl3Data, StringComparison.Ordinal);

        var baseMap = Assert.Single(plan.PatchMappings, m => m.NodeId == Legacy && m.SidecarKind == PatchSidecarKind.Base);
        var later = plan.PatchMappings.Where(m => m.ArchiveHex16 == Archive).Max(m => m.TargetPatchIndex) + 1;
        var conflictPath = Path.Combine(scratch, Archive + $".patch_{later}");
        await WriteProbePatch(conflictPath, Convert.ToUInt64(Head, 16), NativeFirstArmorDeployment.UnitAssetTypeId);
        var conflict = await Cook(plan with { PatchMappings = [..plan.PatchMappings, baseMap with {
            NodeId = ModNodeId.New(), TargetPatchIndex = later, SourcePath = conflictPath, TargetPath = conflictPath,
        }] });
        Assert.DoesNotContain($"key='{RegularKey}'", conflict.Mdl3Data, StringComparison.Ordinal);
        var materialPath = Path.Combine(scratch, "material-only", Archive + ".patch_0");
        await WriteProbePatch(materialPath, Convert.ToUInt64(Head, 16), 0xeac0b497876adedf);
        var material = await Cook(plan with { PatchMappings = plan.PatchMappings.Select(m => m == baseMap
            ? m with { SourcePath = materialPath } : m).ToArray() });
        Assert.DoesNotContain($"key='{RegularKey}'", material.Mdl3Data, StringComparison.Ordinal);
        var plainProfile = profile with { Entries = profile.Entries.Where(e => e.NodeId == Legacy || e.NodeId == runtime).ToArray() };
        var plainPlan = plan with { PatchMappings = plan.PatchMappings.Where(m => m.NodeId == Legacy || m.NodeId == runtime).ToArray() };
        var plain = await NativeFirstArmorDeployment.BuildAsync(plainPlan, plainProfile, activeSnapshot, paths.ModsDirectory,
            paths, default, includeMdl3Data: true);
        Assert.Contains(",models={}}", plain.Route, StringComparison.Ordinal);
        Assert.Contains($"key='{RegularKey}'", plain.Mdl3Data, StringComparison.Ordinal);

        var blink = await OfflineBlinkDeployment.PrepareAsync(plan, profile, activeSnapshot, paths.ModsDirectory, default);
        Assert.NotEmpty(blink.Layouts);
        var prepared = await R27PhysicsDeployment.PrepareAsync(blink.Plan, Path.Combine(scratch, "prepared"), default,
            blink.Layouts, cooked.Route, cooked.ManualRoutes, cooked.Mdl3Data);
        var map = Assert.Single(prepared.PatchMappings, m => m.NodeId == runtime && m.SidecarKind == PatchSidecarKind.Base);
        Assert.Equal(map.SourcePath, Assert.Single(prepared.Operations, o => o.Kind == ApplyOperationKind.DeployPatch && o.TargetPath == map.TargetPath).SourcePath);
        var packed = await Read(Path.Combine(scratch, Archive + ".patch_0"));
        var bound = await Read(map.SourcePath);
        Assert.Equal(8, bound.Count);
        Assert.Contains($"key='{RegularKey}'", Encoding.UTF8.GetString(bound[Host]), StringComparison.Ordinal);
        Assert.Contains("-- HD2-NATIVE-FIRST-V1", Encoding.UTF8.GetString(bound[Host]), StringComparison.Ordinal);
        var oldBlink = await OfflineBlinkDeployment.PrepareAsync(oldPlan, profile, activeSnapshot, paths.ModsDirectory, default);
        var oldBound = await R27PhysicsDeployment.PrepareAsync(oldBlink.Plan, Path.Combine(scratch, "prepared-old"), default,
            oldBlink.Layouts, old.Route, old.ManualRoutes, old.Mdl3Data);
        var oldMap = Assert.Single(oldBound.PatchMappings, m => m.NodeId == runtime && m.SidecarKind == PatchSidecarKind.Base);
        var baseline = await Read(oldMap.SourcePath);
        foreach (var id in packed.Keys.Where(k => k != Host)) Assert.Equal(baseline[id], bound[id]);
        File.Copy(oldMap.SourcePath, Path.Combine(scratch, "r298-bound.patch"), overwrite: true);
        Assert.All(bound, row => Assert.InRange(row.Value.Length, 8, 4 * 1024 * 1024));
        File.Copy(map.SourcePath, Path.Combine(scratch, "r299-bound.patch"), overwrite: true);
        output.WriteLine($"Host {bound[Host].Length} bytes; bound SHA256 {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(map.SourcePath)))}");
    }

    private static async Task WriteProbePatch(string path, ulong id, ulong type)
    {
        var raw = new byte[72];
        BinaryPrimitives.WriteUInt32LittleEndian(raw, 0xf0000011);
        var patch = ChefPackageAppender.Append(raw, [new(id, type, new byte[128])], out _);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, patch);
    }

    private static async Task<Dictionary<ulong, byte[]>> Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return (await new PatchTocScanner().ScanEntriesAsync(path)).ToDictionary(r => r.AssetKey.FileId,
            r => bytes.AsSpan(checked((int)r.TocDataOffset), checked((int)r.TocDataSize)).ToArray());
    }
}
