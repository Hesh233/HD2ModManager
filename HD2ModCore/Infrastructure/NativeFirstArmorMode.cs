using System.Globalization;
using HD2ModCore.Application;
using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure;

/// <summary>In the experimental branch, a single-skeleton target is an intent, never a rekeyed Unit.</summary>
public static class NativeFirstArmorMode
{
    public static bool Enabled =>
#if HD2_NATIVE_FIRST_ARMOR
        true;
#else
        false;
#endif

    /// <summary>
    /// 由管理器写下的"已改成直接替换"标记（方案 A 打包收尾时落到 payload 目录）。
    /// <para>
    /// <b>为什么要在判定里认它。</b>方案 A 的模型必须像"转换2"那样把换甲产物静态铺上去，
    /// 而不是走运行时 spawn 接管；但它同时又必须保留 <c>single-hd2-bind.json</c> ——
    /// python 打包（<c>single_skeleton.py</c>）和 <c>IndependentSkeletonWorkflowService.ModelPayload</c>
    /// 都靠那个文件识别"这是单骨架模型"并读绑定哈希，删了/挪了会让重新打包和同步整条链断掉。
    /// 所以这里不搬走绑定标记，而是**多认一个负向标记**：见到它就按普通静态覆盖部署。
    /// </para>
    /// <para>
    /// 老的单骨架 Mod 没有这个文件，行为一字未变（spawn 逻辑不受影响）。
    /// </para>
    /// </summary>
    public const string DirectReplacementMarker = "direct-replacement.json";

    public static bool AppliesTo(string? nodeDirectory)
        => Enabled && !string.IsNullOrWhiteSpace(nodeDirectory)
            && ModNodePayloadLayout.TryGetExistingVpkPatchDirectory(nodeDirectory) is { } payload
            && File.Exists(Path.Combine(payload, "single-hd2-bind.json"))
            && !File.Exists(Path.Combine(payload, DirectReplacementMarker));

    internal static ModDeployableSet Resolve(string directory, IPatchFileNameParser parser)
    {
        var empty = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var payload = ModNodePayloadLayout.TryGetExistingVpkPatchDirectory(directory)!;
            var overwrite = ModNodePayloadLayout.GetOverwriteDirectory(directory);
            if (Directory.Exists(overwrite) && Directory.EnumerateFileSystemEntries(overwrite).Any())
            {
                // Only the managed rekey layer is implicitly excluded. Do not silently bypass
                // user-authored or other derived payloads that would change the intended model.
                //
                // 判据必须认全"管理器自己会写进 Overwrite 的东西"：patch/sidecar、归属标记，
                // 以及物化之后由编译基座补写的结构文件（sections.json / components.json /
                // custom-model.json，名单在 ManagedOverwriteFiles）。只认 sections.json 时，
                // 分件模型（会写 components.json）会被判成"混进了用户文件"而整份配置拒绝部署
                // ——2026-12-01 test07 就是这么卡住的。
                if (!ManagedOverwriteFiles.HasGeneratedRekeyMarker(overwrite))
                    return new(empty,
                        "原生优先模式：Overwrite 不是纯托管换甲产物（缺少换甲归属标记）；已停止部署，未删除该目录。");

                var unexpected = ManagedOverwriteFiles.FindUnexpectedEntries(overwrite, parser);
                if (unexpected.Length > 0)
                    return new(empty,
                        $"原生优先模式：Overwrite 不是纯托管换甲产物（换甲不会产出：{string.Join("、", unexpected)}）；已停止部署，未删除该目录。");
            }

            var model = VpkCustomModelFile.TryReadModel(directory);
            if (model is not { SourceItemId: null, Pieces.Count: > 0 })
                return new(empty, "原生优先模式：缺少独立模型 Unit 登记。");
            var expected = model.Pieces.Select(piece => ulong.Parse(piece.Unit, NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture)).ToHashSet();
            var actual = RuntimeArmorResourceFilter.ReadDeployedUnitsAsync(payload).GetAwaiter().GetResult();
            if (!expected.SetEquals(actual))
                return new(empty, "原生优先模式：基底 patch 的 Unit 与独立模型登记不一致；不会回退到静态覆盖。");
            var files = Directory.EnumerateFiles(payload, "*", SearchOption.TopDirectoryOnly)
                .Where(path => parser.TryParse(Path.GetFileName(path), out _))
                .ToDictionary(path => Path.GetFileName(path), path => path, StringComparer.OrdinalIgnoreCase);
            return new(files, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or FormatException or OverflowException)
        {
            return new(empty, $"原生优先模式：无法核对独立模型载荷：{error.Message}");
        }
    }
}
