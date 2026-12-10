using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using HD2ModCore.Decoration;
using HD2ModCore.Infrastructure;

namespace HD2ModManager.Services;

/// <summary>
/// 单骨架的两条路线，以及它们对「骨架路由 / 物理配置同步」的要求。
///
/// <para>
/// <b>路线一：单原骨架护甲（spawn 路由）。</b>模型保留原生 HD2 骨架与自己的物理 rig，
/// 部署时由 <c>native_first_avatar.lua</c> 在目标护甲上 spawn 模型自己的分件。
/// 这条路线<b>必须有</b>动画配套里的 route profile（<c>animation-route-profile.json</c> +
/// <c>L|</c>/<c>J|</c> 行），也<b>必须</b>把物理配置（layout 计数、Unit 指纹、spring/driver）
/// 同步进交付包；缺一样，游戏里就是「不换甲 / 没物理」。
/// </para>
///
/// <para>
/// <b>路线二：单骨架烘培进动画（方案 A）。</b>弹簧/VRD 已经烘成动画的追加通道，avatar 由
/// 同 id 覆盖包（Unit/Bones/StateMachine）整份顶替，走穿甲加载、不 spawn。
/// 物理与 avatar 都在包内，所以<b>不需要</b>骨架路由，也<b>没有</b>物理配置可同步。
/// </para>
///
/// <para>
/// <b>这两条路线以前是被打包流程混在一起的。</b>全量构建无条件加 <c>--avatar-override</c>
/// 并落 <c>direct-replacement.json</c>，于是一个物理 rig 还留在模型里的「单原骨架护甲」
/// 也被改成了静态覆盖层：路由不生效、物理同步被判成 skipped，而日志只说「按设计跳过」。
/// 现在路线由导入时选的「是否把物理烘培进动画」决定，静态覆盖层只在路线二生成。
/// </para>
/// </summary>
internal static class SingleSkeletonRoute
{
    /// <summary>方案 A 收尾写下的负向标记（与 <see cref="NativeFirstArmorMode.DirectReplacementMarker"/> 同名）。</summary>
    internal const string MarkerFileName = NativeFirstArmorMode.DirectReplacementMarker;

    private const string SpringRigFileName = "physbone-rig.bin";
    private const string DriverRigFileName = "physbone-driver-rig.bin";

    /// <summary>导入回执里记的路线名：只有这一条才是「烘培进动画」。</summary>
    private const string PhysicsBakeRoute = "single-skeleton-physics-bake";

    /// <summary>
    /// 这份模型走的是不是「单骨架烘培进动画」（方案 A）。false = 单原骨架护甲（需要路由 + 物理同步）。
    /// <para>
    /// 判据优先级：导入回执的路线 → 模型侧物理 rig 是否还在 → 配套是否真的带追加通道。
    /// 只看 <c>direct-replacement.json</c> 是错的：那个标记是打包收尾自己写的，
    /// 于是「有没有标记」永远等于「上一次打包选了哪条分支」，等于用结果证明结果。
    /// </para>
    /// </summary>
    /// <param name="payload">模型的载荷目录（含 <c>single-skeleton.json</c> 的那一层）。</param>
    /// <param name="animationDirectory">已有动画配套目录；新建时传 null。</param>
    internal static bool IsBakedIntoAnimation(string payload, string? animationDirectory = null)
    {
        if (string.Equals(ReadImportRoute(payload), PhysicsBakeRoute, StringComparison.Ordinal)) return true;
        // 烘培进动画会在收尾把 spring/driver 从模型侧剥离（physics_bake.strip_physics_payload）。
        var hasPhysicsRig = File.Exists(Path.Combine(payload, SpringRigFileName))
            && File.Exists(Path.Combine(payload, DriverRigFileName));
        if (hasPhysicsRig) return false;
        // 老包没有路线回执：物理进了动画，通道数就必然大于原生骨数（追加骨）。
        return animationDirectory is not null && AppendedChannels(animationDirectory) > 0;
    }

    /// <summary>模型目录 + 派生出来的载荷目录。</summary>
    internal static string ResolvePayload(string modelDirectory)
        => ModNodePayloadLayout.EnumeratePayloadDirectories(modelDirectory).Reverse()
            .FirstOrDefault(directory => File.Exists(Path.Combine(directory, "single-skeleton.json")))
            ?? modelDirectory;

    /// <summary>
    /// 把方案 A 的静态覆盖层退回归档，让模型恢复「单原骨架护甲」应有的原始 Unit。
    /// <para>
    /// <b>为什么必须退。</b>原生优先是按「模型自己的 Unit 集合」spawn 分件的（见
    /// <see cref="NativeFirstArmorMode.Resolve"/> 的 expected/actual 对账）。换了甲之后
    /// 那些 Unit 已经搬到目标护甲的键上，路由再怎么配也找不到自己的分件。
    /// </para>
    /// <para>
    /// <b>只认方案 A 的足迹。</b>触发条件是 <c>direct-replacement.json</c> 存在——那是方案 A 收尾
    /// 独有的标记；<c>Overwrite/</c> 还必须带**换甲**归属标记（<c>.hd2-vpk-rekey-overwrite</c>）。
    /// 头盔合并（<c>.hd2-helmet-to-armor-overwrite</c>）等其它托管覆盖层是用户自己的选择，一律不碰：
    /// 见到它们就拒绝并让用户决定。
    /// </para>
    /// </summary>
    internal static RestoreResult Restore(string modelDirectory, string payload)
    {
        var marker = Path.Combine(payload, MarkerFileName);
        if (!File.Exists(marker)) return new RestoreResult(false, null, null);
        var overwrite = ModNodePayloadLayout.GetOverwriteDirectory(modelDirectory);
        var hasOverwrite = Directory.Exists(overwrite) && Directory.EnumerateFileSystemEntries(overwrite).Any();
        if (hasOverwrite && !File.Exists(Path.Combine(overwrite, ManagedOverwriteMarkers.VpkRekey)))
            return new RestoreResult(false, null, "Overwrite 不是换甲产物（缺少 .hd2-vpk-rekey-overwrite 标记）");

        string? backup = null;
        if (hasOverwrite)
        {
            var root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HD2ModManager", "route-restore-backups");
            Directory.CreateDirectory(root);
            backup = Path.Combine(root, SafeFileName(Path.GetFileName(
                modelDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))
                + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".zip");
            ZipFile.CreateFromDirectory(overwrite, backup);
            Directory.Delete(overwrite, true);
        }
        File.Delete(marker);
        LogService.Info($"路线修正：「{Path.GetFileName(modelDirectory.TrimEnd(Path.DirectorySeparatorChar))}」"
            + "退回单原骨架护甲路线——已移除方案 A 的静态覆盖层与 direct-replacement.json"
            + (backup is null ? "（没有 Overwrite，无需备份）" : $"（覆盖层备份：{backup}）")
            + "；现在由 spawn 路由接管，物理配置同步恢复生效。");
        return new RestoreResult(true, backup, null);
    }

    /// <summary>退回静态覆盖层的结果：<paramref name="Blocked"/> 非空表示拒绝，原因可直接展示。</summary>
    internal sealed record RestoreResult(bool Restored, string? BackupPath, string? Blocked);

    /// <summary>导入回执里的路线（Patch 骨架导入才有；VPK 导入没有这个文件）。</summary>
    private static string? ReadImportRoute(string payload)
    {
        var path = Path.Combine(payload, "patch-skeleton-import.json");
        if (!File.Exists(path)) return null;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.TryGetProperty("route", out var route) ? route.GetString() : null;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>配套声明的追加通道数（物理烘培写进动画的那几根骨）；读不到按 0 算。</summary>
    private static int AppendedChannels(string animationDirectory)
    {
        var path = Path.Combine(animationDirectory, "avatar-override.json");
        if (!File.Exists(path)) return 0;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            if (root.TryGetProperty("appendedBones", out var bones) && bones.ValueKind == JsonValueKind.Array)
                return bones.GetArrayLength();
            if (root.TryGetProperty("channelCount", out var channels) && channels.TryGetInt32(out var count)
                && root.TryGetProperty("boneCount", out var native) && native.TryGetInt32(out var boneCount))
                return Math.Max(0, count - boneCount);
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return 0;
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new System.Text.StringBuilder(name.Length);
        foreach (var character in name)
            builder.Append(Array.IndexOf(invalid, character) >= 0 ? '_' : character);
        return builder.Length == 0 ? "model" : builder.ToString();
    }
}
