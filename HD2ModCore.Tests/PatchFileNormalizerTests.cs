using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using HD2ModCore.Infrastructure;

namespace HD2ModCore.Tests;

public sealed class PatchFileNormalizerTests
{
    [Fact]
    public void NormalizeDirectory_RewritesIndependentConsumersAndReportHashesAtomically()
    {
        var root = Path.Combine(Path.GetTempPath(), "hd2coretests", Guid.NewGuid().ToString("N"));
        var directory = Path.Combine(root, "companion");
        Directory.CreateDirectory(directory);
        try
        {
            var patch = Path.Combine(directory, "9ba626afa44a3aa3.patch_24");
            var stream = Path.Combine(directory, "9ba626afa44a3aa3.patch_24.stream");
            var patchBytes = new byte[] { 1, 2, 3, 4 };
            File.WriteAllBytes(patch, patchBytes);
            File.WriteAllBytes(stream, [5, 6]);
            var metadataPath = Path.Combine(directory, "independent-animation.json");
            var reportPath = Path.Combine(directory, "build-report.json");
            File.WriteAllText(metadataPath, """
                {
                  "extraSkeletonPatch": "18235e0c9ec0e636.patch_0",
                  "profilePatch": "9ba626afa44a3aa3.patch_24",
                  "sourceModelNodeId": "684f5e49992447659f9bd9cf493e7b6b"
                }
                """);
            File.WriteAllBytes(Path.Combine(directory, "18235e0c9ec0e636.patch_0"), [7, 8]);
            File.WriteAllText(reportPath, $$"""
                {
                  "independentResources": {
                    "extraSkeletonPatch": "18235e0c9ec0e636.patch_0",
                    "profilePatch": "9ba626afa44a3aa3.patch_24"
                  },
                  "files": [
                    { "name": "9ba626afa44a3aa3.patch_24", "sha256": "{{Sha(patch)}}" },
                    { "name": "9ba626afa44a3aa3.patch_24.stream", "sha256": "{{Sha(stream)}}" },
                    { "name": "18235e0c9ec0e636.patch_0", "sha256": "{{Sha(Path.Combine(directory, "18235e0c9ec0e636.patch_0"))}}" },
                    { "name": "independent-animation.json", "sha256": "{{Sha(metadataPath)}}" }
                  ]
                }
                """);

            var normalizer = new PatchFileNormalizer(new PatchFileNameParser());
            normalizer.NormalizeDirectory(directory);

            Assert.False(File.Exists(patch));
            Assert.False(File.Exists(stream));
            Assert.Equal(patchBytes, File.ReadAllBytes(Path.Combine(directory, "9ba626afa44a3aa3.patch_0")));
            Assert.Equal(new byte[] { 5, 6 }, File.ReadAllBytes(Path.Combine(directory, "9ba626afa44a3aa3.patch_0.stream")));
            using var metadata = JsonDocument.Parse(File.ReadAllText(metadataPath));
            using var report = JsonDocument.Parse(File.ReadAllText(reportPath));
            Assert.Equal("9ba626afa44a3aa3.patch_0", metadata.RootElement.GetProperty("profilePatch").GetString());
            Assert.Equal("9ba626afa44a3aa3.patch_0", report.RootElement.GetProperty("independentResources")
                .GetProperty("profilePatch").GetString());
            var metadataRow = report.RootElement.GetProperty("files").EnumerateArray()
                .Single(row => row.GetProperty("name").GetString() == "independent-animation.json");
            Assert.Equal(Sha(metadataPath), metadataRow.GetProperty("sha256").GetString());

            var metadataBytes = File.ReadAllBytes(metadataPath);
            var reportBytes = File.ReadAllBytes(reportPath);
            normalizer.NormalizeDirectory(directory);
            Assert.Equal(metadataBytes, File.ReadAllBytes(metadataPath));
            Assert.Equal(reportBytes, File.ReadAllBytes(reportPath));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void NormalizeDirectory_PreservesExistingLowerPatchAndRenamesOnlySparseArchive()
    {
        var root = Path.Combine(Path.GetTempPath(), "hd2coretests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllBytes(Path.Combine(root, "18235e0c9ec0e636.patch_0"), [1]);
            File.WriteAllBytes(Path.Combine(root, "18235e0c9ec0e636.patch_1"), [2]);
            File.WriteAllBytes(Path.Combine(root, "9ba626afa44a3aa3.patch_1"), [3]);
            var metadataPath = Path.Combine(root, "independent-animation.json");
            var reportPath = Path.Combine(root, "build-report.json");
            File.WriteAllText(metadataPath, """
                {
                  "extraSkeletonPatch": "18235e0c9ec0e636.patch_1",
                  "profilePatch": "9ba626afa44a3aa3.patch_1"
                }
                """);
            var report = new JsonObject
            {
                ["independentResources"] = new JsonObject
                {
                    ["extraSkeletonPatch"] = "18235e0c9ec0e636.patch_1",
                    ["profilePatch"] = "9ba626afa44a3aa3.patch_1"
                },
                ["files"] = new JsonArray(
                    new JsonObject { ["name"] = "18235e0c9ec0e636.patch_0", ["sha256"] = Sha(Path.Combine(root, "18235e0c9ec0e636.patch_0")) },
                    new JsonObject { ["name"] = "18235e0c9ec0e636.patch_1", ["sha256"] = Sha(Path.Combine(root, "18235e0c9ec0e636.patch_1")) },
                    new JsonObject { ["name"] = "9ba626afa44a3aa3.patch_1", ["sha256"] = Sha(Path.Combine(root, "9ba626afa44a3aa3.patch_1")) },
                    new JsonObject { ["name"] = "independent-animation.json", ["sha256"] = Sha(metadataPath) })
            };
            File.WriteAllText(reportPath, report.ToJsonString());

            new PatchFileNormalizer(new PatchFileNameParser()).NormalizeDirectory(root);

            Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Path.Combine(root, "18235e0c9ec0e636.patch_0")));
            Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(Path.Combine(root, "18235e0c9ec0e636.patch_1")));
            Assert.Equal(new byte[] { 3 }, File.ReadAllBytes(Path.Combine(root, "9ba626afa44a3aa3.patch_0")));
            Assert.False(File.Exists(Path.Combine(root, "9ba626afa44a3aa3.patch_1")));
            using var metadata = JsonDocument.Parse(File.ReadAllText(metadataPath));
            Assert.Equal("18235e0c9ec0e636.patch_1", metadata.RootElement.GetProperty("extraSkeletonPatch").GetString());
            Assert.Equal("9ba626afa44a3aa3.patch_0", metadata.RootElement.GetProperty("profilePatch").GetString());
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void NormalizeDirectory_RejectsMetadataConsumerThatDoesNotExist()
    {
        var root = Path.Combine(Path.GetTempPath(), "hd2coretests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "9ba626afa44a3aa3.patch_24"), "patch");
            File.WriteAllText(Path.Combine(root, "independent-animation.json"), """
                {
                  "extraSkeletonPatch": "18235e0c9ec0e636.patch_0",
                  "profilePatch": "9ba626afa44a3aa3.patch_1"
                }
                """);
            var normalizer = new PatchFileNormalizer(new PatchFileNameParser());
            Assert.Throws<InvalidDataException>(() => normalizer.NormalizeDirectory(root));
            Assert.True(File.Exists(Path.Combine(root, "9ba626afa44a3aa3.patch_24")));
            Assert.False(File.Exists(Path.Combine(root, "9ba626afa44a3aa3.patch_0")));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void RewriteDoesNotModifyHardLinkedSourceMetadata()
    {
        var root = Path.Combine(Path.GetTempPath(), "hd2coretests", Guid.NewGuid().ToString("N"));
        var directory = Path.Combine(root, "companion");
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "9ba626afa44a3aa3.patch_24"), "patch");
            File.WriteAllText(Path.Combine(directory, "18235e0c9ec0e636.patch_0"), "animations");
            var sourceMetadata = Path.Combine(root, "source-independent-animation.json");
            const string original = """{"extraSkeletonPatch":"18235e0c9ec0e636.patch_0","profilePatch":"9ba626afa44a3aa3.patch_24"}""";
            File.WriteAllText(sourceMetadata, original);
            var destinationMetadata = Path.Combine(directory, "independent-animation.json");
            if (!CreateHardLink(destinationMetadata, sourceMetadata, IntPtr.Zero)) return;

            new PatchFileNormalizer(new PatchFileNameParser()).NormalizeDirectory(directory);

            Assert.Equal(original, File.ReadAllText(sourceMetadata));
            Assert.Contains("9ba626afa44a3aa3.patch_0", File.ReadAllText(destinationMetadata));
        }
        finally { TryDelete(root); }
    }

    private static string Sha(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static void TryDelete(string path)
    {
        try { Directory.Delete(path, recursive: true); } catch { }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);
}
