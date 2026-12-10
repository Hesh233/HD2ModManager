using System.Text.Json;
using HD2ModCore.Domain;
using HD2ModCore.Infrastructure;

namespace HD2ModCore.Tests;

/// <summary>
/// 分流口径：只有真实载荷证明是单骨架时才离开普通 link 路线；
/// 同一目标被两路同时改写必须报错，不能靠加载顺序碰运气。
/// </summary>
public sealed class NativeFirstArmorMappingClassifierTests : IDisposable
{
    private readonly string _mods = Path.Combine(
        Path.GetTempPath(), "hd2-native-first-mapping-" + Guid.NewGuid().ToString("N"));

    public NativeFirstArmorMappingClassifierTests() => Directory.CreateDirectory(_mods);

    public void Dispose()
    {
        try { Directory.Delete(_mods, recursive: true); } catch { }
    }

    private void WriteModel(string folder, RuntimeArmorRegistryModel model, bool singleSkeleton)
    {
        var directory = Path.Combine(_mods, folder);
        Directory.CreateDirectory(directory);
        var json = JsonSerializer.Serialize(model, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        File.WriteAllText(Path.Combine(directory, VpkCustomModelFile.FileName), json);
        if (!singleSkeleton) return;
        var payload = ModNodePayloadLayout.GetVpkPatchDirectory(directory);
        Directory.CreateDirectory(payload);
        File.WriteAllText(Path.Combine(payload, "single-hd2-bind.json"), "{}");
    }

    private static RuntimeArmorRegistryDocument Document(params RuntimeArmorRegistryMapping[] mappings)
        => new(7, true, mappings, [
            new RuntimeArmorRegistryModel("single", null),
            new RuntimeArmorRegistryModel("ordinary", null),
        ]);

    [Fact]
    public void SingleSkeletonModelMapping_LeavesTheNormalLinkProjection()
    {
        WriteModel("single", new RuntimeArmorRegistryModel("single", null), singleSkeleton: true);
        WriteModel("ordinary", new RuntimeArmorRegistryModel("ordinary", null), singleSkeleton: false);

        var result = NativeFirstArmorMappingClassifier.Classify(
            Document(new RuntimeArmorRegistryMapping(10, null, "single"),
                new RuntimeArmorRegistryMapping(20, 30)),
            CustomModelCatalog.Collect(_mods));

        Assert.Empty(result.Errors);
        Assert.True(result.HasNativeFirst);
        Assert.Equal(10u, Assert.Single(result.NativeFirstMappings).TargetItemId);
        Assert.Equal(20u, Assert.Single(result.OrdinaryMappings).TargetItemId);
    }

    [Fact]
    public void SameTargetOnBothRoutes_IsRejected()
    {
        WriteModel("single", new RuntimeArmorRegistryModel("single", null), singleSkeleton: true);

        var result = NativeFirstArmorMappingClassifier.Classify(
            Document(new RuntimeArmorRegistryMapping(10, null, "single"),
                new RuntimeArmorRegistryMapping(10, 30)),
            CustomModelCatalog.Collect(_mods));

        Assert.NotEmpty(result.Errors);
        Assert.Contains("同时存在", Assert.Single(result.Errors));
    }

    [Fact]
    public void MissingOrUntrustworthyCatalog_KeepsLegacyOrdinaryBehavior()
    {
        var result = NativeFirstArmorMappingClassifier.Classify(
            Document(new RuntimeArmorRegistryMapping(10, null, "single")),
            CustomModelCatalog.Collect(Path.Combine(_mods, "not-created")));

        Assert.Empty(result.Errors);
        Assert.False(result.HasNativeFirst);
        Assert.Single(result.OrdinaryMappings);
    }

    /// <summary>
    /// 原生骨架来源（转换2 这类直接改写原生 Unit 的 Mod）必须留在普通链接路线。
    /// 它没有 custom-model.json，走交接分支只会被 NativeFirstArmorDeployment 忽略，
    /// 于是两条路线都不认领——游戏里就是"映射了但毫无反应"。
    /// </summary>
    [Fact]
    public void NativeSkeletonSource_StaysOnTheOrdinaryLinkRoute()
    {
        WriteModel("single", new RuntimeArmorRegistryModel("single", null), singleSkeleton: true);
        const string nativeKey = NativeSkeletonSourceCatalog.ModelKeyPrefix + "0123456789abcdef";
        var document = new RuntimeArmorRegistryDocument(8, true,
            [new RuntimeArmorRegistryMapping(10, null, "single"),
             new RuntimeArmorRegistryMapping(30, null, nativeKey)],
            [new RuntimeArmorRegistryModel("single", null),
             new RuntimeArmorRegistryModel(nativeKey, 1561165826, null, "转换2")]);

        var result = NativeFirstArmorMappingClassifier.Classify(document, CustomModelCatalog.Collect(_mods));

        Assert.Empty(result.Errors);
        Assert.True(result.HasNativeFirst);
        Assert.Equal(10u, Assert.Single(result.NativeFirstMappings).TargetItemId);
        var ordinary = Assert.Single(result.OrdinaryMappings);
        Assert.Equal(30u, ordinary.TargetItemId);
        Assert.Equal(nativeKey, ordinary.ModelKey);
    }
}
