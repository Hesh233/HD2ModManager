using HD2ModCore.Infrastructure;
using Xunit;

namespace HD2ModCore.Tests;

public sealed class NativeSkeletonRebuildPlanTests
{
    [Theory]
    [InlineData(false, false, NativeSkeletonBuildKind.OriginalFormat, null, false)]
    [InlineData(false, true, NativeSkeletonBuildKind.SingleSkeleton, "--single-hd2-skeleton", true)]
    public void ExistingRouteIsPreserved(bool dual, bool single, NativeSkeletonBuildKind expected,
        string? argument, bool preparation)
    {
        var plan = NativeSkeletonRebuildPlan.Create(dual, single);
        Assert.Equal(expected, plan.Kind);
        Assert.Equal(argument, plan.ConversionArgument);
        Assert.Equal(preparation, plan.RequiresPreparation);
    }

    /// <summary>
    /// 双骨架已弃用：载荷里有 <c>source-skeleton.json</c> 就**拒绝重构建**，
    /// 绝不静默降级成原版格式（那样会覆盖来源骨架，且不产生任何报错）。
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DeprecatedDualPayloadIsRefused(bool dual, bool single)
        => Assert.Throws<InvalidDataException>(() => NativeSkeletonRebuildPlan.Create(dual, single));

    [Fact]
    public void SingleSkeletonManifestSelectsSingleRoute()
    {
        var tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()))
            + Path.DirectorySeparatorChar;
        var root = Path.GetFullPath(Path.Combine(tempRoot, "hd2-sync-rebuild-plan-" + Guid.NewGuid().ToString("N")));
        if (!root.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Test cleanup target is outside the intended temp directory.");
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "single-skeleton.json"), "{}");
            Assert.Equal(NativeSkeletonBuildKind.SingleSkeleton, NativeSkeletonRebuildPlan.FromPayload(root).Kind);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void DeprecatedDualManifestIsRefusedByPayloadProbe()
    {
        var tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()))
            + Path.DirectorySeparatorChar;
        var root = Path.GetFullPath(Path.Combine(tempRoot, "hd2-sync-rebuild-plan-" + Guid.NewGuid().ToString("N")));
        if (!root.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Test cleanup target is outside the intended temp directory.");
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "source-skeleton.json"), "{}");
            Assert.Throws<InvalidDataException>(() => NativeSkeletonRebuildPlan.FromPayload(root));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
