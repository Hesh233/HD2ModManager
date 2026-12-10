using HD2ModCore.Infrastructure;

namespace HD2ModCore.Tests;

/// <summary>
/// 内置 Lua 功能的外置包：两种形态（lua 版 / patch 版）+ addon 约定。
///
/// 契约来自三家加载器的一手资料（2026-11-01 核对）：
/// Boot Mod Loader / Chef Shared Loader / MDL3 全都靠
/// "资源名 mods/&lt;作者&gt;/&lt;名字&gt; + 首行 -- HD2-Addon: 同名" 来识别 addon。
/// 这里把这条约定钉死，免得哪天改导出格式悄悄让所有加载器都扫不到。
/// </summary>
public sealed class LuaAddonPackageTests
{
	private static string NewTempRoot()
	{
		var dir = Path.Combine(Path.GetTempPath(), "hd2lua-pkg-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		return dir;
	}

	[Fact]
	public void Physics_SourceStartsWithTheAddonMarkerOnLineOne()
	{
		var feature = LuaAddonCatalog.Physics();
		// 首行必须是标记：Boot Mod Loader 只认第一行，前面有任何空行/注释都会漏掉。
		Assert.StartsWith("-- HD2-Addon: mods/hd2modmanager/physbone\n", feature.Source, StringComparison.Ordinal);
		// 不能有 BOM：Lua 5.1 不跳过 BOM，带 BOM 的脚本编译会直接失败。
		Assert.False(feature.Source.Length > 0 && feature.Source[0] == '\uFEFF');
	}

	[Fact]
	public void Wardrobe_SourceStartsWithTheAddonMarkerOnLineOne()
	{
		var feature = LuaAddonCatalog.Wardrobe();
		Assert.StartsWith("-- HD2-Addon: mods/hd2modmanager/wardrobe\n", feature.Source, StringComparison.Ordinal);
	}

	[Fact]
	public void Physics_SourceNoLongerInlinesTheAttachmentAdapter()
	{
		// lua 拆分：hd2physbone.lua 只负责物理；挂点修正独立成包。
		// （runtime 源码保留可选的 attachmentModule 入参不算内联——composer 不再传它。）
		var source = LuaAddonCatalog.Physics().Source;
		Assert.DoesNotContain("NativeAttachments", source, StringComparison.Ordinal);
		Assert.DoesNotContain("NativeAttachmentProfile", source, StringComparison.Ordinal);
		Assert.Contains("options = { compat = PhysBoneCompat, mode = '", source, StringComparison.Ordinal);
		Assert.Contains("local PhysBoneCompat = (function()", source, StringComparison.Ordinal);
		Assert.Contains("local SkeletonRuntime = (function()", source, StringComparison.Ordinal);
	}

	[Fact]
	public void Physics_SourceCarriesInlinedCompatAndAutoInstall()
	{
		var source = LuaAddonCatalog.Physics().Source;
		Assert.Contains("local PhysBoneCompat = (function()", source, StringComparison.Ordinal);
		Assert.Contains("local SkeletonRuntime = (function()", source, StringComparison.Ordinal);
		Assert.Contains("PhysBoneRuntime.install(", source, StringComparison.Ordinal);
		Assert.Contains("rawget(_G, 'stingray')", source, StringComparison.Ordinal);
	}

	[Fact]
	public void Export_ProducesBothLuaAndPatchVariants()
	{
		var root = NewTempRoot();
		try
		{
			var folder = LuaAddonPackageExport.Export(root, LuaAddonCatalog.Physics());

			// lua 版：一个裸脚本
			var luaFile = Path.Combine(folder, "lua版", "hd2physbone.lua");
			Assert.True(File.Exists(luaFile), luaFile);

			// 物理补丁在根：manifest + 三件套，避免 Arsenal 只选外层后复制零文件。
			var patchDir = folder;
			Assert.True(File.Exists(Path.Combine(patchDir, "manifest.json")));
			Assert.True(File.Exists(Path.Combine(patchDir, "9ba626afa44a3aa3.patch_0")));
			Assert.True(File.Exists(Path.Combine(patchDir, "9ba626afa44a3aa3.patch_0.stream")));
			Assert.True(File.Exists(Path.Combine(patchDir, "9ba626afa44a3aa3.patch_0.gpu_resources")));

			Assert.True(File.Exists(Path.Combine(folder, LuaAddonPackageExport.ReadmeFileName)));
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
		}
	}

	[Fact]
	public void Export_IsIdempotentAndDropsStaleFiles()
	{
		var root = NewTempRoot();
		try
		{
			var folder = LuaAddonPackageExport.Export(root, LuaAddonCatalog.Physics());
			var stale = Path.Combine(folder, "lua版", "stale.lua");
			File.WriteAllText(stale, "-- leftover");

			LuaAddonPackageExport.Export(root, LuaAddonCatalog.Physics());
			Assert.False(File.Exists(stale), "重复导出必须整目录重建，否则残留文件会被当成要装的东西");
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
		}
	}

	[Fact]
	public void Export_PatchArchiveContainsOneLuaResourceNamedAfterTheAddon()
	{
		var root = NewTempRoot();
		try
		{
			var folder = LuaAddonPackageExport.Export(root, LuaAddonCatalog.Physics());
			var path = Path.Combine(folder, "9ba626afa44a3aa3.patch_0");
			var bytes = File.ReadAllBytes(path);

			// 头部：magic + typeCount=1 + fileCount=1
			Assert.Equal(0xF0000011u, BitConverter.ToUInt32(bytes, 0));
			Assert.Equal(1u, BitConverter.ToUInt32(bytes, 4));
			Assert.Equal(1u, BitConverter.ToUInt32(bytes, 8));

			// 条目里的 fileId 必须是 addon 名的 Stingray 哈希——加载器按名字找它。
			var expected = HD2GameItemAssets.StingrayHash.Murmur64A(LuaAddonCatalog.PhysicsAddonId);
			Assert.Equal(expected, BitConverter.ToUInt64(bytes, 104));
			// 类型 id = Lua
			Assert.Equal(0xA14E8DFA2CD117E2ul, BitConverter.ToUInt64(bytes, 112));
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
		}
	}

	[Fact]
	public void Export_TwoFeaturesLandInSiblingFoldersUnderTheSameRoot()
	{
		var root = NewTempRoot();
		try
		{
			LuaAddonPackageExport.Export(root, LuaAddonCatalog.Physics());
			LuaAddonPackageExport.Export(root, LuaAddonCatalog.Wardrobe());

			Assert.True(Directory.Exists(Path.Combine(root, "physbone")));
			Assert.True(Directory.Exists(Path.Combine(root, "wardrobe")));
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
		}
	}

	[Fact]
	public void FeatureGuidsAreStableAndDistinct()
	{
		// GUID 固定：重复导出不能被管理器当成另一个 mod。
		Assert.NotEqual(LuaAddonCatalog.PhysicsModGuid, LuaAddonCatalog.WardrobeModGuid);
		Assert.True(Guid.TryParse(LuaAddonCatalog.PhysicsModGuid, out _));
		Assert.True(Guid.TryParse(LuaAddonCatalog.WardrobeModGuid, out _));
	}

	[Fact]
	public void PhysicsPackageCarriesFlagDrivenLinearDegreesOfFreedom()
	{
		var source = LuaAddonCatalog.Physics().Source;
		Assert.Contains("gains.freeLength = true", source, StringComparison.Ordinal);
		Assert.Contains("function M.step_base_springs", source, StringComparison.Ordinal);
		Assert.Contains("function M.reset_linear_state", source, StringComparison.Ordinal);
		Assert.Contains("flag_set(flags, M.FLAG_LENGTH_CONSTRAINED)", source, StringComparison.Ordinal);
		Assert.Contains("flag_set(flags, M.FLAG_BASE_SPRING)", source, StringComparison.Ordinal);
		Assert.Contains("baseSpringState", source, StringComparison.Ordinal);
		Assert.Contains("tip.localPositions and tip.localPositions[index]", source, StringComparison.Ordinal);
		Assert.Contains("positionEpsilon2", source, StringComparison.Ordinal);
	}

	[Fact]
	public void PhysicsPackageCarriesSingleFrontSkirtPolicyAndTipLimitDiagnostic()
	{
		var source = LuaAddonCatalog.Physics().Source;
		Assert.Contains("M.version = \"1.3.7\"", source, StringComparison.Ordinal);
		Assert.Contains("M.VERSION = \"2.3.7\"", source, StringComparison.Ordinal);
		Assert.Contains("function M.is_wrist_driver(bone)", source, StringComparison.Ordinal);
		Assert.Contains("if M.is_wrist_driver(bone) then", source, StringComparison.Ordinal);
		Assert.Contains("excludedWristDrivers = excludedWristDrivers", source, StringComparison.Ordinal);
		Assert.Contains("single-front-skirt-driver-v1", source, StringComparison.Ordinal);
		Assert.Contains("native-front-skirt-driver-v1", source, StringComparison.Ordinal);
		Assert.Contains("childNs ~= namespace", source, StringComparison.Ordinal);
		Assert.Contains("controlRole ~= \"anim\"", source, StringComparison.Ordinal);
		Assert.Contains("rig.drivers.version ~= 3", source, StringComparison.Ordinal);
		Assert.Contains("root.parentName ~= expected.helper", source, StringComparison.Ordinal);
		Assert.Contains("item.tip and item.tip.bones or item.bones", source, StringComparison.Ordinal);
		// The direct pipeline deliberately uses upstream fields; this contract applies to the local skeleton module.
		Assert.DoesNotContain("local simBone = item.bones and item.bones[index]", PhysBoneLuaSource.LoadCompat(), StringComparison.Ordinal);
	}

	[Fact]
	public void PhysicsPackageCarriesScopedTest06CanonicalBindRepair()
	{
		var source = LuaAddonCatalog.Physics().Source;
		Assert.Contains("function M.test06_vrd_bind_reference(rig, bone)", source, StringComparison.Ordinal);
		Assert.Contains("rig.drivers.version ~= 2", source, StringComparison.Ordinal);
		Assert.Contains("#rig.drivers.bones ~= 7", source, StringComparison.Ordinal);
		Assert.Contains("test06-native-v2-bind-v1", source, StringComparison.Ordinal);
		Assert.Contains("hd2n_e6dc84f05416_aux_073_j797554dea8d0_source_extra_73", source, StringComparison.Ordinal);
		Assert.Contains("row.test06ControlBindQ or", source, StringComparison.Ordinal);
		Assert.Contains("local bind, frame = row.test06DriverBindQ, row.test06SetterFrame", source, StringComparison.Ordinal);
		Assert.Contains("shipped_bind_frame_mismatch", source, StringComparison.Ordinal);
	}

	[Fact]
	public void PhysicsPackageCarriesAcceptedTest1201Source2GuardedSolver()
	{
		var source = LuaAddonCatalog.Physics().Source;
		Assert.Contains("M.test1201_matches_rig=sRig", source, StringComparison.Ordinal);
		Assert.Contains("identity=Unit.resource_name", source, StringComparison.Ordinal);
		Assert.Contains("spring=49 driver=9 wristExcluded=2", source, StringComparison.Ordinal);
		Assert.Contains("READBACK", source, StringComparison.Ordinal);
		Assert.DoesNotContain("2.3.3-test1201-source2", source, StringComparison.Ordinal);
		Assert.DoesNotContain("1.3.3-test1201-source2", source, StringComparison.Ordinal);
	}

    [Fact]
    public void PhysicsPackageDisablesVrdWithoutAnExportedSkeletonContract()
    {
        var source = LuaAddonCatalog.Physics().Source;
        Assert.Contains("function M.vrd_skeleton_contract(rig)", source, StringComparison.Ordinal);
        Assert.Contains("vrdSkeletonOnly = true", source, StringComparison.Ordinal);
        Assert.Contains("original-or-no-driver-record", source, StringComparison.Ordinal);
        Assert.Contains("if not vrdBlocked and rig.drivers", source, StringComparison.Ordinal);
        Assert.Contains("deferVrdToScopedSolver", source, StringComparison.Ordinal);
        Assert.Contains("session.vrdPolicyBlocked == true", source, StringComparison.Ordinal);
    }
}
