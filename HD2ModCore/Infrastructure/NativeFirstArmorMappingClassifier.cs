using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure;

/// <summary>
/// 把同一份护甲映射草稿分成两路：普通 Chef 链接，与 Native First 交接。
/// 单骨架的判定只认真实 Mod 目录里的载荷，不认工作区里的一句声明。
/// </summary>
internal sealed record NativeFirstMappingClassification(
    IReadOnlyList<RuntimeArmorRegistryMapping> OrdinaryMappings,
    IReadOnlyList<RuntimeArmorRegistryMapping> NativeFirstMappings,
    IReadOnlyList<string> Errors)
{
    public bool HasNativeFirst => NativeFirstMappings.Count > 0;
}

internal static class NativeFirstArmorMappingClassifier
{
    /// <summary>
    /// 非实验构建保持原样：所有映射仍走 <see cref="WardrobeLinkCompiler"/>。
    /// 实验构建里，来源定位不到或属于单骨架但校验不通过时一律报错，绝不静默降级成普通 link。
    /// </summary>
    internal static NativeFirstMappingClassification Classify(
        RuntimeArmorRegistryDocument document,
        CustomModelCatalogResult catalog)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(catalog);

        if (!NativeFirstArmorMode.Enabled)
            return new(document.Mappings, Array.Empty<RuntimeArmorRegistryMapping>(), Array.Empty<string>());

        var errors = new List<string>();
        // 目录不可信时没有“真实来源”可供判定；此时保持旧行为，不把普通映射一起拦掉。
        // 单骨架只在确实看到 single-hd2-bind.json 时才走 Native First。
        if (!catalog.IsTrustworthy)
            return new(document.Mappings, Array.Empty<RuntimeArmorRegistryMapping>(), Array.Empty<string>());

        var ordinary = new List<RuntimeArmorRegistryMapping>();
        var native = new List<RuntimeArmorRegistryMapping>();
        foreach (var mapping in document.Mappings)
        {
            // 原生骨架来源（native-skel-…）**不是**单骨架交接，哪怕它的 Mod 目录里碰巧还有
            // single-hd2-bind.json：它替换的是原生 Unit 资源，只有普通 link= 能把它铺到别的
            // 护甲上。放进交接分支的结果是两条路都不认领——2026-12-02「转换2」映射在游戏里
            // 完全不生效就是这么来的（协议 revision=22 里 links=0）。
            if (mapping.ModelKey is not null
                && NativeSkeletonSourceCatalog.IsNativeModelKey(mapping.ModelKey))
            {
                ordinary.Add(mapping);
                continue;
            }
            if (!mapping.IsModelMapping
                || !catalog.Entries.TryGetValue(mapping.ModelKey!, out var entry)
                || !NativeFirstArmorMode.AppliesTo(entry.ModDirectory))
                ordinary.Add(mapping);
            else
                native.Add(mapping);
        }

        // 同一目标不能同时被普通链接和单骨架交接改写：两条路会在同一渲染帧里争同一个原生 Unit。
        var nativeTargets = native.Select(mapping => mapping.TargetItemId).ToHashSet();
        foreach (var mapping in ordinary.Where(mapping => nativeTargets.Contains(mapping.TargetItemId)))
            errors.Add($"目标 {mapping.TargetItemId} 同时存在普通护甲映射与 Native First 单骨架映射，已拒绝发布。");

        // 链式关系在页面已拦一次；服务端仍要守住，避免工作区被外部工具改写后绕过。
        var ordinarySources = ordinary.Where(m => m.SourceItemId is not null).Select(m => m.SourceItemId!.Value).ToHashSet();
        var ordinaryTargets = ordinary.Select(m => m.TargetItemId).ToHashSet();
        if (ordinarySources.Overlaps(ordinaryTargets))
            errors.Add("普通护甲映射包含“视觉来源同时作为映射目标”的链式关系，已拒绝发布。");

        return new(ordinary, native, errors.Distinct().ToArray());
    }
}
