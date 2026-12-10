using System.IO.Compression;
using HD2ModCore.Domain;
using HD2ModCore.Infrastructure;

namespace HD2ModCore.Tests;

// 作用：验证「配置页 → zip」只打包实际会部署的 patch 与配图，跳过没有载荷的 Mod。
// Purpose: Verifies the profile zip packer only ships the deployable patch payload plus artwork.
public sealed class ProfilePatchZipPackerTests
{
	private static string CreateRoot()
	{
		var root = Path.Combine(Path.GetTempPath(), "hd2coretests", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(Path.Combine(root, "mods"));
		return root;
	}

	private static (LibrarySnapshot Snapshot, StoragePaths Paths) CreateLibrary(string root,
		params (string RelativePath, string Name)[] mods)
	{
		var nodes = new Dictionary<ModNodeId, ModNode>();
		foreach (var (relative, name) in mods)
		{
			var id = ModNodeId.New();
			nodes[id] = new ModNode(
				Id: id,
				RelativePath: relative,
				Metadata: new ModNodeMetadata(name, null, DateTimeOffset.UtcNow, null),
				PatchGroups: Array.Empty<PatchGroupKey>(),
				Children: Array.Empty<ModNodeId>());
		}
		var snapshot = new LibrarySnapshot(2, DateTimeOffset.UtcNow, nodes, Array.Empty<Profile>());
		return (snapshot, new StoragePaths(root, Path.Combine(root, "mods")));
	}

	[Fact]
	public async Task PackAsync_WritesPatchSidecarAndImage_ButNotNotes()
	{
		var root = CreateRoot();
		try
		{
			var modDirectory = Path.Combine(root, "mods", "chef");
			Directory.CreateDirectory(modDirectory);
			File.WriteAllText(Path.Combine(modDirectory, "9ba626afa44a3aa3.patch_0"), "patch");
			File.WriteAllText(Path.Combine(modDirectory, "9ba626afa44a3aa3.patch_0.stream"), "stream");
			File.WriteAllText(Path.Combine(modDirectory, "icon.png"), "png");
			File.WriteAllText(Path.Combine(modDirectory, "如何安装.txt"), "notes");

			var (snapshot, paths) = CreateLibrary(root, ("chef", "大厨 Chef"));
			var result = await ProfilePatchZipPacker.PackAsync(
				snapshot, snapshot.Nodes.Keys.ToArray(), paths, Path.Combine(root, "zip-output"));

			var zipPath = Path.Combine(result.Directory, "大厨 Chef.zip");
			Assert.Empty(result.Skipped);
			Assert.Equal(["大厨 Chef.zip"], result.Zips);
			Assert.True(File.Exists(zipPath));
			using var zip = ZipFile.OpenRead(zipPath);
			var names = zip.Entries.Select(entry => entry.FullName).OrderBy(name => name).ToArray();
			Assert.Equal(new[]
			{
				"9ba626afa44a3aa3.patch_0",
				"9ba626afa44a3aa3.patch_0.stream",
				"icon.png",
			}, names);
			Assert.Equal(3, result.FileCount);
			Assert.Empty(result.Skipped);
		}
		finally
		{
			try { Directory.Delete(root, recursive: true); } catch (IOException) { }
		}
	}

	[Fact]
	public async Task PackAsync_DuplicateNames_GetSuffixAndSurviveIllegalChars()
	{
		var root = CreateRoot();
		try
		{
			foreach (var relative in new[] { "a", "b" })
			{
				var directory = Path.Combine(root, "mods", relative);
				Directory.CreateDirectory(directory);
				File.WriteAllText(Path.Combine(directory, "9ba626afa44a3aa3.patch_0"), relative);
			}

			var (snapshot, paths) = CreateLibrary(root, ("a", "同名/MOD"), ("b", "同名/MOD"));
			var result = await ProfilePatchZipPacker.PackAsync(
				snapshot, snapshot.Nodes.Keys.ToArray(), paths, Path.Combine(root, "zip-output"));

			Assert.Equal(["同名_MOD.zip", "同名_MOD (2).zip"], result.Zips);
			Assert.True(File.Exists(Path.Combine(result.Directory, "同名_MOD.zip")));
			Assert.True(File.Exists(Path.Combine(result.Directory, "同名_MOD (2).zip")));
		}
		finally
		{
			try { Directory.Delete(root, recursive: true); } catch (IOException) { }
		}
	}

	[Fact]
	public async Task PackAsync_ReExport_RefreshesSameZipInsteadOfStackingDuplicates()
	{
		var root = CreateRoot();
		try
		{
			var modDirectory = Path.Combine(root, "mods", "chef");
			Directory.CreateDirectory(modDirectory);
			File.WriteAllText(Path.Combine(modDirectory, "9ba626afa44a3aa3.patch_0"), "patch");
			var (snapshot, paths) = CreateLibrary(root, ("chef", "Chef"));
			var output = Path.Combine(root, "zip-output");

			var first = await ProfilePatchZipPacker.PackAsync(snapshot, snapshot.Nodes.Keys.ToArray(), paths, output);
			var second = await ProfilePatchZipPacker.PackAsync(snapshot, snapshot.Nodes.Keys.ToArray(), paths, output);

			Assert.Equal(["Chef.zip"], first.Zips);
			Assert.Equal(first.Zips, second.Zips);
			Assert.Equal(new[] { "Chef.zip" }, Directory.EnumerateFiles(output, "*.zip").Select(Path.GetFileName).ToArray());
		}
		finally
		{
			try { Directory.Delete(root, recursive: true); } catch (IOException) { }
		}
	}

	[Fact]
	public async Task PackAsync_NoDeployablePatch_IsSkippedWithReason()
	{
		var root = CreateRoot();
		try
		{
			var empty = Path.Combine(root, "mods", "empty");
			Directory.CreateDirectory(empty);
			File.WriteAllText(Path.Combine(empty, "icon.png"), "png");
			File.WriteAllText(Path.Combine(empty, "9ba626afa44a3aa3.patch_0.stream"), "orphan sidecar");
			File.WriteAllText(Path.Combine(empty, "source.vpk"), "vpk");

			var (snapshot, paths) = CreateLibrary(root, ("empty", "空 Mod"));
			var result = await ProfilePatchZipPacker.PackAsync(
				snapshot, snapshot.Nodes.Keys.ToArray(), paths, Path.Combine(root, "zip-output"));

			Assert.Empty(result.Zips);
			Assert.Single(result.Skipped);
			Assert.Contains("空 Mod", result.Skipped[0]);
			Assert.False(File.Exists(Path.Combine(result.Directory, "空 Mod.zip")));
		}
		finally
		{
			try { Directory.Delete(root, recursive: true); } catch (IOException) { }
		}
	}
}
