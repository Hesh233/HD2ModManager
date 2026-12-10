using System.IO.Compression;
using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure;

public sealed record PatchSkeletonZipGroup(string Directory, string Name, PatchArmorModelScan Scan)
{
    public bool IsPhysBoneStudioExport { get; init; }
    public string? BundledConfigPath { get; init; }
    internal bool HasLegacySourceSkeleton { get; init; }
}

/// <summary>A private, bounded extraction; a cancelled conversion never imports the original ZIP as a fallback.</summary>
public sealed class PatchSkeletonZipSource : IDisposable
{
    private const string Prefix="hd2patch-skeleton-";
    private readonly string temporaryParent;
    private bool disposed;
    public string ZipPath { get; }
    public string StagingRoot { get; }
    public string ExtractedRoot => Path.Combine(StagingRoot,"input");
    public IReadOnlyList<PatchSkeletonZipGroup> Groups { get; }
    private PatchSkeletonZipSource(string zip,string stage,IReadOnlyList<PatchSkeletonZipGroup> groups)
    { ZipPath=zip;StagingRoot=stage;Groups=groups;temporaryParent=Path.GetDirectoryName(stage)!; }

    public static async Task<PatchSkeletonZipSource?> TryPrepareAsync(string path,bool enabled,
        CancellationToken token=default,Action<string>? onStage=null,
        GameDataAuthoritySnapshot? authority=null)
    {
        token.ThrowIfCancellationRequested();
        if(!enabled || !File.Exists(path) || !Path.GetExtension(path).Equals(".zip",StringComparison.OrdinalIgnoreCase)) return null;
        using var archive=ZipFile.OpenRead(path);
        // VPK sources retain their established importer and option flow.
        if(archive.Entries.Any(e=>Path.GetExtension(e.FullName).Equals(".vpk",StringComparison.OrdinalIgnoreCase))
            || !archive.Entries.Any(e=>PatchArmorModelScanner.IsPatchFile(e.FullName))) return null;
        var stage=Path.Combine(Path.GetFullPath(Path.GetTempPath()),Prefix+Guid.NewGuid().ToString("N"));
        var source=new PatchSkeletonZipSource(Path.GetFullPath(path),stage,[]);
        try
        {
            onStage?.Invoke("正在检查 ZIP 中的护甲模型");
            var input=source.ExtractedRoot; var resolved=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total=0;
            foreach(var entry in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                var parts=entry.FullName.Replace('\\','/').Split('/');
                if(parts.Any(p=>p==".." || p.Contains(':')) || entry.FullName.StartsWith('/') || entry.FullName.StartsWith('\\'))
                    throw new InvalidDataException("ZIP 包含越界或绝对路径，已停止导入。");
                var destination=Path.GetFullPath(Path.Combine(input,entry.FullName));
                if(!destination.StartsWith(input+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
                    || !resolved.Add(destination)) throw new InvalidDataException("ZIP 包含越界或重复路径。");
                if(((entry.ExternalAttributes>>16)&0xf000)==0xa000 || (entry.ExternalAttributes&0x400)!=0)
                    throw new InvalidDataException("ZIP 包含符号链接或重解析点。");
                total=checked(total+entry.Length);
                if(total>8L*1024*1024*1024) throw new InvalidDataException("ZIP 解压内容超过 8 GiB，停止自动骨架转换。");
                if(entry.Name.Length==0) { Directory.CreateDirectory(destination);continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true);
                await using var bytes=entry.Open(); await bytes.CopyToAsync(output,token).ConfigureAwait(false);
            }
            var groups=new List<PatchSkeletonZipGroup>();
            foreach(var folder in Directory.EnumerateFiles(input,"*",SearchOption.AllDirectories)
                .Where(PatchArmorModelScanner.IsPatchFile).GroupBy(p=>Path.GetDirectoryName(p)!,StringComparer.OrdinalIgnoreCase))
            {
                var scan=await PatchArmorModelScanner.ScanAsync(folder,token,authority).ConfigureAwait(false);
                var parent=Path.GetDirectoryName(folder.Key)!;
                var payloadLayer=Path.GetFileName(folder.Key).Equals(ModNodePayloadLayout.VpkPatchDirectoryName,StringComparison.OrdinalIgnoreCase)
                    || Path.GetFileName(folder.Key).Equals(ModNodePayloadLayout.LegacyVpkPatchDirectoryName,StringComparison.OrdinalIgnoreCase);
                var label=folder.Key.Equals(input,StringComparison.OrdinalIgnoreCase) || payloadLayer && parent.Equals(input,StringComparison.OrdinalIgnoreCase)
                    ? Path.GetFileNameWithoutExtension(path) : payloadLayer ? Path.GetFileName(parent) : Path.GetFileName(folder.Key);
                groups.Add(new(folder.Key,label ?? Path.GetFileNameWithoutExtension(path),scan)
                {
                    IsPhysBoneStudioExport = await PhysBoneStudioPatch.MatchesExportAsync(scan, folder.Key, token).ConfigureAwait(false),
                    BundledConfigPath = FindBundledFile(folder.Key, input, "config.toml"),
                    HasLegacySourceSkeleton = FindBundledFile(folder.Key, input, "source-skeleton.json") is not null,
                });
            }
            // Unknown Unit keys still need the explicit convert/or-original decision. A Patch ZIP
            // with no Unit content at all remains outside this importer.
            if(!groups.Any(g=>g.Scan.RequiresDecision)) { source.Dispose();return null; }
            return new(source.ZipPath,stage,groups);
        }
        catch { source.Dispose();throw; }
    }

    private static string? FindBundledFile(string directory, string extractionRoot, string fileName)
    {
        for (var folder = directory; folder is not null; folder = Path.GetDirectoryName(folder))
        {
            var path = Path.Combine(folder, fileName);
            if (File.Exists(path)) return path;
            if (folder.Equals(extractionRoot, StringComparison.OrdinalIgnoreCase)) break;
        }
        return null;
    }

    public void Dispose()
    {
        if(disposed) return; disposed=true;
        var target=Path.GetFullPath(StagingRoot);
        if(!Path.GetDirectoryName(target)!.Equals(Path.GetFullPath(temporaryParent),StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(target).StartsWith(Prefix,StringComparison.Ordinal))
            throw new InvalidOperationException("Patch 骨架临时目录边界校验失败。");
        try { if(Directory.Exists(target)) Directory.Delete(target,true); }
        catch(IOException) { /* A cleanup failure must not hide conversion/cancellation results. */ }
        catch(UnauthorizedAccessException) { }
    }
}
