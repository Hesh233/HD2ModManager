namespace HD2ModCore.Infrastructure;

public enum NativeSkeletonBuildKind
{
    OriginalFormat,
    SingleSkeleton,
}

/// <summary>Preserve a model's existing native/single route across the shared rebuild pipeline.</summary>
public sealed record NativeSkeletonRebuildPlan(NativeSkeletonBuildKind Kind)
{
    public bool RequiresPreparation => Kind == NativeSkeletonBuildKind.SingleSkeleton;
    public string? ConversionArgument => Kind switch
    {
        NativeSkeletonBuildKind.SingleSkeleton => "--single-hd2-skeleton",
        _ => null,
    };

    /// <param name="dualSkeleton">
    /// 载荷里是否存在 <c>source-skeleton.json</c>。双骨架（原骨架 + 挂点 Lua）已弃用，
    /// 这里**只用于拒绝**：命中即抛错，绝不降级成原版格式重构建，否则会把存量 Mod 的
    /// 来源骨架覆盖掉，且不产生任何报错（2026-11-24 弃用决策，见
    /// <c>docs/dual-skeleton-deprecation-removal-plan-20261124.md</c> §3-2）。
    /// </param>
    public static NativeSkeletonRebuildPlan Create(bool dualSkeleton, bool singleSkeleton)
    {
        if (dualSkeleton)
            throw new InvalidDataException(
                "双骨架已弃用，不能重构建；请改用单骨架版本重新导入。");
        return new(singleSkeleton ? NativeSkeletonBuildKind.SingleSkeleton
            : NativeSkeletonBuildKind.OriginalFormat);
    }

    public static NativeSkeletonRebuildPlan FromPayload(string directory)
        => Create(File.Exists(Path.Combine(directory, "source-skeleton.json")),
            File.Exists(Path.Combine(directory, "single-skeleton.json")));
}

/// <summary>The desktop or a headless runtime prepares writable staging, never the library payload.</summary>
public sealed record NativeSkeletonStagingRequest(
    string StagingDirectory, string OriginalModelDirectory, NativeSkeletonBuildKind Kind);
