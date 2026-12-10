using System.Security.Cryptography;
using System.Text.Json;

namespace HD2ModCore.Infrastructure;

/// <summary>
/// Exports the approved Chef companion as one complete ZIP. Never falls back to the legacy
/// single-Lua exporter: R24 requires its avatar, VRD and five configuration resources together.
/// The independent Core solvers and historical boot payloads are not replaced by this service.
/// </summary>
public static class FormalPhysicsCompanionPackage
{
    public const string PackageFileName = "物理运行时.zip";
    public const string ReleaseFileName = "formal-physics-release.json";
    public const string ApprovedZipSha256 = "8071426573fc6bf3bf562ce274f595bef45503d97811f401915e3cf345328820";

    public static string GetPackagePath(string installationRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installationRoot);
        var folder = Path.Combine(Path.GetFullPath(installationRoot), "运行时配套");
        var release = Path.Combine(folder, ReleaseFileName);
        var package = Path.Combine(folder, PackageFileName);
        if (!File.Exists(release) || !File.Exists(package))
            throw new InvalidDataException("R24 正式物理配套或来源清单缺失；请使用完整正式包，不回退旧内置物理 Lua。");
        if ((File.GetAttributes(release) & FileAttributes.ReparsePoint) != 0
            || (File.GetAttributes(package) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("正式物理配套不能使用链接文件。");
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(release));
            var root = document.RootElement;
            var valid = root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("schema", out var schema) && schema.ValueKind == JsonValueKind.Number && schema.TryGetInt32(out var number) && number == 1
                && Match(root, "status", "USER_ACCEPTED_R24_CHEF")
                && IsTrue(root, "acceptedByUser") && IsTrue(root, "acceptedLuaBytesPreserved")
                && Match(root, "revision", "r24") && Match(root, "packageFileName", PackageFileName)
                && Match(root, "formalZipSha256", ApprovedZipSha256)
                && Match(root, "nodeGuid", "22a21b12-5746-56e0-9e7b-970a1e48093e")
                && root.TryGetProperty("versions", out var versions) && versions.ValueKind == JsonValueKind.Object
                && Match(versions, "physical", "2.3.22-release")
                && Match(versions, "vrd", "2.3.21-test.r18-config-split")
                && Match(versions, "avatar", "1.7.4-release");
            if (!valid) throw new InvalidDataException("物理配套不是已确认的 R24 成套正式来源。");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("正式物理配套来源清单无效。", error);
        }
        if (!string.Equals(Digest(package), ApprovedZipSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("R24 正式物理配套 SHA256 不符；不使用旧版或单 Lua 兜底。");
        return package;
    }

    public static string GetExportDirectory(string exportRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportRoot);
        return Path.Combine(Path.GetFullPath(exportRoot), "physbone-r24");
    }

    /// <summary>Copy only the approved full ZIP; do not remove old export directories or user files.</summary>
    public static bool EnsureExport(string installationRoot, string exportRoot)
    {
        var source = GetPackagePath(installationRoot);
        var folder = GetExportDirectory(exportRoot);
        var rootPrefix = Path.GetFullPath(exportRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        if (!folder.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("物理配套输出路径越界。");
        Directory.CreateDirectory(folder);
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("物理配套输出目录不能是链接目录。");
        var target = Path.Combine(folder, PackageFileName);
        if (File.Exists(target))
        {
            if ((File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("物理配套输出不能覆盖链接文件。");
            if (string.Equals(Digest(target), ApprovedZipSha256, StringComparison.OrdinalIgnoreCase)) return false;
        }
        var data = File.ReadAllBytes(source);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(data)), ApprovedZipSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("R24 来源在复制前已变化，已停止更新。");
        var temporary = Path.Combine(folder, PackageFileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temporary, data);
            if (File.Exists(target)) File.Replace(temporary, target, null);
            else File.Move(temporary, target);
            if (!string.Equals(Digest(target), ApprovedZipSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("R24 物理配套复制校验失败。");
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return true;
    }

    private static bool Match(JsonElement root, string name, string value)
        => root.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String
            && string.Equals(field.GetString(), value, StringComparison.Ordinal);
    private static bool IsTrue(JsonElement root, string name)
        => root.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.True;
    private static string Digest(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}

