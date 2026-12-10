using HD2ModCore.Application;
using HD2ModCore.Decoration;
using HD2ModCore.Infrastructure;

namespace HD2ModCore.Tests;

/// <summary>
/// 锁住原生优先模式对 <c>Overwrite/</c> 的"纯托管换甲产物"判定。
/// <para>
/// <b>为什么专门钉这几条。</b>这个判定的意思是"Overwrite 里只剩管理器换甲写的东西"，
/// 判错的代价是**整份活动配置拒绝部署**（它不是警告，是 Error）。2026-12-01 的实测：
/// 分件编译会在物化之后补写 <c>components.json</c>，而判定只认 <c>sections.json</c>，
/// 于是分件模型 test07 被判成"混进了用户文件"，用户点"应用到游戏"永远失败，
/// 而目录里其实一个外来字节都没有。
/// </para>
/// </summary>
public sealed class NativeFirstArmorOverwriteTests : IDisposable
{
	private const string Archive = "9ba626afa44a3aa3";
	private readonly string _root = Path.Combine(
		Path.GetTempPath(), "hd2-native-first-overwrite-tests", Guid.NewGuid().ToString("N"));

	public NativeFirstArmorOverwriteTests()
	{
		Directory.CreateDirectory(_root);
		// 只要基底目录里有 single-hd2-bind.json，这个 Mod 就会被当成原生优先目标（见 AppliesTo）。
		var payload = ModNodePayloadLayout.GetVpkPatchDirectory(_root);
		Directory.CreateDirectory(payload);
		File.WriteAllText(Path.Combine(payload, "single-hd2-bind.json"), "{}");
		File.WriteAllText(Path.Combine(payload, $"{Archive}.patch_0"), "unit");
	}

	public void Dispose()
	{
		try { Directory.Delete(_root, recursive: true); } catch { }
	}

	private static readonly IPatchFileNameParser Parser = new PatchFileNameParser();

	private string Overwrite
	{
		get
		{
			var dir = ModNodePayloadLayout.GetOverwriteDirectory(_root);
			Directory.CreateDirectory(dir);
			return dir;
		}
	}

	private void WriteManagedRekeyLayer(params string[] extra)
	{
		var overwrite = Overwrite;
		File.WriteAllText(Path.Combine(overwrite, ManagedOverwriteMarkers.VpkRekey),
			ManagedOverwriteFiles.GeneratedMarkerValue);
		File.WriteAllText(Path.Combine(overwrite, $"{Archive}.patch_0"), "rekeyed unit");
		File.WriteAllText(Path.Combine(overwrite, WardrobeSectionMapFile.FileName), "{}");
		File.WriteAllText(Path.Combine(overwrite, SectionGroupFile.FileName), "{}");
		File.WriteAllText(Path.Combine(overwrite, VpkCustomModelFile.FileName), "{}");
		foreach (var name in extra) File.WriteAllText(Path.Combine(overwrite, name), "x");
	}

	private string? ResolveReason() => NativeFirstArmorMode.Resolve(_root, Parser).SkipReason;

	[Fact]
	public void Resolve_DoesNotTreatCompilerStructureFilesAsForeignEntries()
	{
		WriteManagedRekeyLayer();

		// 后面那些检查（独立模型登记 / Unit 核对）在本用例里当然过不了——
		// 这里只要求判定**不再**因为结构文件而拒绝。
		Assert.DoesNotContain("纯托管换甲产物", ResolveReason());
	}

	[Fact]
	public void Resolve_AllowsPatchSidecars()
	{
		var overwrite = Overwrite;
		WriteManagedRekeyLayer();
		File.WriteAllText(Path.Combine(overwrite, $"{Archive}.patch_0.gpu_resources"), "sidecar");
		File.WriteAllText(Path.Combine(overwrite, $"{Archive}.patch_1.stream"), "sidecar");

		Assert.DoesNotContain("纯托管换甲产物", ResolveReason());
	}

	[Fact]
	public void Resolve_RejectsAUserFile_AndNamesIt()
	{
		WriteManagedRekeyLayer("我的笔记.txt");

		var reason = ResolveReason();

		Assert.NotNull(reason);
		Assert.Contains("纯托管换甲产物", reason);
		Assert.Contains("我的笔记.txt", reason);
	}

	[Fact]
	public void Resolve_RejectsASubdirectory()
	{
		// 先补齐托管标记，确保这里测到的是"子目录即使名字像备份也算外来项"，
		// 而不是被更早的"缺少换甲归属标记"分支挡住。
		WriteManagedRekeyLayer();
		Directory.CreateDirectory(Path.Combine(Overwrite, "备份"));

		var reason = ResolveReason();

		Assert.NotNull(reason);
		Assert.Contains("备份/", reason);
	}

	[Fact]
	public void Resolve_RejectsWhenTheRekeyMarkerIsMissing()
	{
		var overwrite = Overwrite;
		File.WriteAllText(Path.Combine(overwrite, $"{Archive}.patch_0"), "hand made");

		var reason = ResolveReason();

		Assert.NotNull(reason);
		Assert.Contains("缺少换甲归属标记", reason);
	}

	[Fact]
	public void Resolve_RejectsWhenTheRekeyMarkerWasEdited()
	{
		var overwrite = Overwrite;
		WriteManagedRekeyLayer();
		File.WriteAllText(Path.Combine(overwrite, ManagedOverwriteMarkers.VpkRekey), "mine");

		Assert.Contains("缺少换甲归属标记", ResolveReason());
	}

	[Theory]
	[InlineData(WardrobeSectionMapFile.FileName)]
	[InlineData(SectionGroupFile.FileName)]
	[InlineData(VpkCustomModelFile.FileName)]
	public void IsManagedEntry_AcceptsEveryStructureFile(string name)
		=> Assert.True(ManagedOverwriteFiles.IsManagedEntry(Path.Combine(Overwrite, name), Parser));
}
