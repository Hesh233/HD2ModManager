using HD2ModAdaptation.Analysis;
using HD2ModCore.Domain;
using HD2ModCore.Infrastructure.Sectional;

namespace HD2ModCore.Tests;

/// <summary>
/// 规划器的规则测试：**纯函数，不碰磁盘**。
/// <para>
/// 这些断言就是"替换护甲"这一层的合同：披风不碰、肩隐藏、来源与目标按真实身材匹配、
/// 头身合并取哪两层、以及"三个桶必须刚好覆盖目标全集"。改规则时先改这里。
/// </para>
/// </summary>
public sealed class SectionalCompilePlannerTests
{
	private const int HelmetSlot = 0;
	private const int CapeSlot = 1;
	private const int TorsoSlot = 2;
	private const int HipsSlot = 3;
	private const int LeftLegSlot = 4;
	private const int RightLegSlot = 5;
	private const int LeftArmSlot = 6;
	private const int RightArmSlot = 7;
	private const int LeftShoulderSlot = 8;
	private const int RightShoulderSlot = 9;

	[Fact]
	public void CapeIsNeverReplacedNorHidden()
	{
		var plan = SectionalCompilePlanner.Build(StandardSource(), StandardTargets(), headMerge: false);

		var cape = new AssetKey(UnitTypeId, 0xcafe);
		Assert.DoesNotContain(plan.Replacements, replacement => replacement.Target.Key == cape);
		Assert.DoesNotContain(plan.Hidden, target => target.Key == cape);
	}

	[Fact]
	public void ShouldersAreHidden()
	{
		var plan = SectionalCompilePlanner.Build(StandardSource(), StandardTargets(), headMerge: false);

		Assert.Contains(plan.Hidden, target => target.Cell.Slot == LeftShoulderSlot);
		Assert.Contains(plan.Hidden, target => target.Cell.Slot == RightShoulderSlot);
	}

	[Fact]
	public void AnySourceBecomesOneCopyPerConcreteTargetBody()
	{
		var plan = SectionalCompilePlanner.Build(StandardSource(), StandardTargets(), headMerge: false);

		var torso = plan.Replacements.Where(replacement => replacement.Source.Cell.Slot == TorsoSlot).ToArray();
		// 躯干最外层是 pc2，同一个真 Any 来源分别服务 Stocky 与 Slim。
		Assert.Equal(2, torso.Length);
		Assert.All(torso, replacement => Assert.Equal(2, replacement.Target.Cell.Layer));
		Assert.Equal(2, torso.Select(replacement => replacement.Target.Key).Distinct().Count());
		Assert.Equal(
			new[] { UnitMeshBodyVariant.Stocky, UnitMeshBodyVariant.Slim },
			torso.Select(replacement => replacement.Target.Body).OrderBy(body => ArmorStructure.OrderBody(body)));
	}

	[Fact]
	public void SlimSourceNeverWritesStockyOrAnyTarget()
	{
		var source = new[] { Source("aaaa000000000002", TorsoSlot, UnitMeshBodyVariant.Slim) };
		var targets = new[]
		{
			Target(0x2001, TorsoSlot, 1, UnitMeshBodyVariant.Stocky),
			Target(0x2002, TorsoSlot, 1, UnitMeshBodyVariant.Slim),
			Target(0x2003, TorsoSlot, 1, UnitMeshBodyVariant.Any),
		};

		var plan = SectionalCompilePlanner.Build(source, targets, headMerge: false);

		var replacement = Assert.Single(plan.Replacements);
		Assert.Equal(0x2002UL, replacement.Target.Key.FileId);
		Assert.Equal(UnitMeshBodyVariant.Slim, replacement.Target.Body);
		Assert.Contains(plan.Hidden, target => target.Key.FileId == 0x2001);
		Assert.Contains(plan.Hidden, target => target.Key.FileId == 0x2003);
	}

	[Fact]
	public void StockySourceWritesOnlyStockyNotSlimOrAny()
	{
		var source = new[] { Source("aaaa000000000002", TorsoSlot, UnitMeshBodyVariant.Stocky) };
		var targets = new[]
		{
			Target(0x2001, TorsoSlot, 1, UnitMeshBodyVariant.Stocky),
			Target(0x2002, TorsoSlot, 1, UnitMeshBodyVariant.Slim),
			Target(0x2003, TorsoSlot, 1, UnitMeshBodyVariant.Any),
		};

		var plan = SectionalCompilePlanner.Build(source, targets, headMerge: false);

		Assert.Equal(
			new[] { 0x2001UL },
			plan.Replacements.Select(replacement => replacement.Target.Key.FileId).Order());
		Assert.Contains(plan.Hidden, target => target.Key.FileId == 0x2002);
		Assert.Contains(plan.Hidden, target => target.Key.FileId == 0x2003);
	}

	[Fact]
	public void ExactBodySourceIsPreferredOverAny()
	{
		var source = new[]
		{
			Source("aaaa000000000002", TorsoSlot, UnitMeshBodyVariant.Any),
			Source("aaaa0000000000ff", TorsoSlot, UnitMeshBodyVariant.Stocky),
		};
		var targets = new[]
		{
			Target(0x2001, TorsoSlot, 1, UnitMeshBodyVariant.Stocky),
			Target(0x2002, TorsoSlot, 1, UnitMeshBodyVariant.Slim),
		};

		var plan = SectionalCompilePlanner.Build(source, targets, headMerge: false);

		Assert.Equal(
			"aaaa0000000000ff",
			plan.Replacements.Single(replacement => replacement.Target.Body == UnitMeshBodyVariant.Stocky).Source.FileId);
		Assert.Equal(
			"aaaa000000000002",
			plan.Replacements.Single(replacement => replacement.Target.Body == UnitMeshBodyVariant.Slim).Source.FileId);
	}

	[Fact]
	public void StockyAndSlimSourcesInOneSlotAreBothPreserved()
	{
		var source = new[]
		{
			Source("aaaa000000000002", TorsoSlot, UnitMeshBodyVariant.Stocky),
			Source("aaaa000000000003", TorsoSlot, UnitMeshBodyVariant.Slim),
		};
		var targets = new[]
		{
			Target(0x2001, TorsoSlot, 1, UnitMeshBodyVariant.Stocky),
			Target(0x2002, TorsoSlot, 1, UnitMeshBodyVariant.Slim),
		};

		var plan = SectionalCompilePlanner.Build(source, targets, headMerge: false);

		Assert.Equal(2, plan.Replacements.Count);
		Assert.All(plan.Replacements, replacement =>
			Assert.Equal(replacement.Source.Body, replacement.Target.Body));
		Assert.Empty(plan.Warnings);
	}

	[Fact]
	public void ConcreteHelmetSourcesNeverCrossBodiesOrWriteAny()
	{
		var stocky = Source("aaaa000000000001", HelmetSlot, UnitMeshBodyVariant.Stocky);
		var slim = Source("aaaa000000000002", HelmetSlot, UnitMeshBodyVariant.Slim);
		var targets = new[]
		{
			Target(0x3001, HelmetSlot, 0, UnitMeshBodyVariant.Stocky),
			Target(0x3002, HelmetSlot, 0, UnitMeshBodyVariant.Slim),
			Target(0x3003, HelmetSlot, 0, UnitMeshBodyVariant.Any),
		};

		var plan = SectionalCompilePlanner.Build([stocky, slim], targets, headMerge: false);

		Assert.Equal(2, plan.Replacements.Count);
		Assert.Equal(
			stocky.FileId,
			plan.Replacements.Single(replacement => replacement.Target.Body == UnitMeshBodyVariant.Stocky).Source.FileId);
		Assert.Equal(
			slim.FileId,
			plan.Replacements.Single(replacement => replacement.Target.Body == UnitMeshBodyVariant.Slim).Source.FileId);
		Assert.Contains(plan.Hidden, target => target.Key.FileId == 0x3003);
	}

	[Fact]
	public void SharedTargetKeyWithDifferentBodiesFailsClosed()
	{
		var targets = new[]
		{
			Target(0x4001, TorsoSlot, 1, UnitMeshBodyVariant.Stocky),
			Target(0x4001, TorsoSlot, 1, UnitMeshBodyVariant.Slim),
		};

		var exception = Assert.Throws<InvalidDataException>(() => SectionalCompilePlanner.Build(
			[Source("aaaa000000000002", TorsoSlot, UnitMeshBodyVariant.Any)],
			targets,
			headMerge: false));

		Assert.Contains("0x0000000000004001", exception.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void SharedTargetKeyWithDifferentCellsFailsClosed()
	{
		var targets = new[]
		{
			Target(0x4002, TorsoSlot, 1, UnitMeshBodyVariant.Stocky),
			Target(0x4002, TorsoSlot, 2, UnitMeshBodyVariant.Stocky),
		};

		var exception = Assert.Throws<InvalidDataException>(() => SectionalCompilePlanner.Build(
			[Source("aaaa000000000002", TorsoSlot, UnitMeshBodyVariant.Any)],
			targets,
			headMerge: false));

		Assert.Contains("0x0000000000004002", exception.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void IdenticalTargetKeyAndIdentityDuplicatesAreSafelyDeduplicated()
	{
		var replacedTarget = Target(0x4003, TorsoSlot, 1, UnitMeshBodyVariant.Stocky);
		var hiddenTarget = Target(0x4004, LeftShoulderSlot, 0, UnitMeshBodyVariant.Any);
		var targets = new[]
		{
			replacedTarget,
			Target(0x4003, TorsoSlot, 1, UnitMeshBodyVariant.Stocky),
			hiddenTarget,
			Target(0x4004, LeftShoulderSlot, 0, UnitMeshBodyVariant.Any),
		};

		var plan = SectionalCompilePlanner.Build(
			[Source("aaaa000000000002", TorsoSlot, UnitMeshBodyVariant.Any)],
			targets,
			headMerge: false);

		Assert.Equal(replacedTarget, Assert.Single(plan.Replacements).Target);
		Assert.Equal(hiddenTarget, Assert.Single(plan.Hidden));
	}

	[Theory]
	[InlineData("future-piece")]
	[InlineData("")]
	[InlineData(null)]
	public void UnknownSourcePieceTypeIsNotTreatedAsLayerZero(string? pieceType)
	{
		var unit = new WardrobeSectionMapUnit(
			"aaaa000000000002",
			"Torso",
			pieceType!,
			"Any",
			"0",
			SectionCount: 0,
			LodConsistent: true,
			Sections: []);

		var cell = SectionalCompiler.CellOf(unit);

		Assert.Equal(ArmorCell.Unknown, cell);
		Assert.False(cell.IsKnown);
	}

	[Fact]
	public void UnknownSourceOrTargetBodyIsNeverWritten()
	{
		var unknownSource = SectionalCompilePlanner.Build(
			new[] { Source("aaaa000000000002", TorsoSlot, UnitMeshBodyVariant.Unknown) },
			new[] { Target(0x2001, TorsoSlot, 1, UnitMeshBodyVariant.Stocky) },
			headMerge: false);
		Assert.Empty(unknownSource.Replacements);
		Assert.Contains(unknownSource.Warnings, warning => warning.Contains("来源", StringComparison.Ordinal));

		var unknownTarget = SectionalCompilePlanner.Build(
			new[] { Source("aaaa000000000002", TorsoSlot, UnitMeshBodyVariant.Any) },
			new[] { Target(0x2002, TorsoSlot, 1, UnitMeshBodyVariant.Unknown) },
			headMerge: false);
		Assert.Empty(unknownTarget.Replacements);
		Assert.Single(unknownTarget.Hidden);
		Assert.Contains(unknownTarget.Warnings, warning => warning.Contains("目标", StringComparison.Ordinal));
	}

	[Fact]
	public void HeadMergePutsBodyOutsideAndHeadOneLayerDeeper()
	{
		var plan = SectionalCompilePlanner.Build(StandardSource(), StandardTargets(), headMerge: true);

		Assert.Equal(SectionalHeadMergePlan.IntoArmorTorso, plan.HeadMerge);

		var body = plan.Replacements.Where(replacement => replacement.Source.Cell.Slot == TorsoSlot).ToArray();
		var head = plan.Replacements.Where(replacement => replacement.Source.Cell.Slot == HelmetSlot).ToArray();
		Assert.Equal(2, body.Length);
		Assert.Equal(2, head.Length);
		Assert.All(body, replacement => Assert.Equal(2, replacement.Target.Cell.Layer));
		Assert.All(head, replacement => Assert.Equal(1, replacement.Target.Cell.Layer));
		Assert.All(head, replacement => Assert.Equal(TorsoSlot, replacement.Target.Cell.Slot));
		Assert.All(body.Concat(head), replacement => Assert.Equal(UnitMeshBodyVariant.Any, replacement.Source.Body));
	}

	[Fact]
	public void HeadMergeHidesTheHelmetKit()
	{
		var plan = SectionalCompilePlanner.Build(StandardSource(), StandardTargets(), headMerge: true);

		Assert.Contains(plan.Hidden, target => target.Cell.Slot == HelmetSlot);
		Assert.DoesNotContain(plan.Replacements, replacement => replacement.Target.Cell.Slot == HelmetSlot);
	}

	[Fact]
	public void SingleTorsoTrayFallsBackToTheHelmet()
	{
		// 躯干只剩一层：装不下「身体 + 头」，合并必须退回老做法（头由头盔套件承载）。
		var targets = StandardTargets()
			.Where(target => target.Cell.Slot != TorsoSlot)
			.Append(Target(0x9001, TorsoSlot, 0, UnitMeshBodyVariant.Any))
			.ToArray();

		var plan = SectionalCompilePlanner.Build(StandardSource(), targets, headMerge: true);

		Assert.Equal(SectionalHeadMergePlan.SkippedNoFreeTorsoLayer, plan.HeadMerge);
		Assert.Contains(plan.Replacements, replacement =>
			replacement.Source.Cell.Slot == HelmetSlot && replacement.Target.Cell.Slot == HelmetSlot);
	}

	[Fact]
	public void MissingHelmetKitIsAnInfoNotAnError()
	{
		var targets = StandardTargets().Where(target => target.Cell.Slot != HelmetSlot).ToArray();

		var plan = SectionalCompilePlanner.Build(StandardSource(), targets, headMerge: false);

		Assert.Equal(SectionalHeadMergePlan.NoHelmetKit, plan.HeadMerge);
		Assert.DoesNotContain(plan.Replacements, replacement => replacement.Source.Cell.Slot == HelmetSlot);
		Assert.NotEmpty(plan.Info);
		Assert.Empty(plan.Warnings);
	}

	[Fact]
	public void SecondSourceForTheSameSlotAndBodyIsDroppedWithAWarning()
	{
		var source = StandardSource()
			.Append(Source("aaaa0000000000ff", TorsoSlot, UnitMeshBodyVariant.Any, layer: 1))
			.ToArray();

		var plan = SectionalCompilePlanner.Build(source, StandardTargets(), headMerge: false);

		Assert.DoesNotContain(plan.Replacements, replacement => replacement.Source.FileId == "aaaa0000000000ff");
		Assert.Contains(plan.Warnings, warning => warning.Contains("只写出最里那一个", StringComparison.Ordinal));
	}

	[Fact]
	public void TargetSectionIdentityUsesTargetBodySlotAndLayerButSourceWeight()
	{
		var source = Source("aaaa000000000002", TorsoSlot, UnitMeshBodyVariant.Any);
		var target = Target(0x2001, TorsoSlot, 1, UnitMeshBodyVariant.Stocky);
		var plan = new SectionalCompilePlan(
			[new SectionalReplacement(source, target)],
			[],
			SectionalHeadMergePlan.Off,
			[],
			[]);
		var sourceMap = new WardrobeSectionMapDocument(
			WardrobeSectionMapDocument.CurrentSchema,
			new WardrobeSectionMapPatch("source.patch_0", "hash", 1, null),
			WardrobeSectionMapDocument.ExpectedSectionRecordSize,
			WardrobeSectionMapDocument.ExpectedNumIndicesOffset,
			WardrobeSectionMapDocument.TocRelativeOffsets,
			[new WardrobeSectionMapUnit(
				source.FileId,
				"Torso",
				"Armor",
				"Any",
				"2",
				SectionCount: 0,
				LodConsistent: true,
				Sections: [])]);

		var identities = SectionalCompiler.SourceUnitIdentities(sourceMap, plan);

		Assert.Equal(
			new WardrobeSectionMapUnitIdentity("Torso", "Armor", "Stocky", "2"),
			Assert.Single(identities.Values));
		Assert.Equal(target.FileId, Assert.Single(identities.Keys));
	}

	[Fact]
	public void EveryTargetUnitIsEitherReplacedHiddenOrCape()
	{
		var targets = StandardTargets();
		foreach (var merge in new[] { false, true })
		{
			var plan = SectionalCompilePlanner.Build(StandardSource(), targets, merge);

			var replaced = plan.Replacements.Select(replacement => replacement.Target.Key).ToHashSet();
			var hidden = plan.Hidden.Select(target => target.Key).ToHashSet();
			Assert.Empty(replaced.Intersect(hidden));
			Assert.Equal(plan.Replacements.Count, replaced.Count);

			foreach (var target in targets)
			{
				var covered = replaced.Contains(target.Key)
					|| hidden.Contains(target.Key)
					|| target.Cell.IsCape;
				Assert.True(covered, $"目标 unit 0x{target.Key.FileId:x16}（slot {target.Cell.Slot}）没有被任何一桶接住。");
			}
		}
	}

	// ── 样本 ────────────────────────────────────────────────────────────────

	private const ulong UnitTypeId = 0xe0a48d0be9a7453fUL;

	private static SectionalSourceUnit Source(
		string fileId,
		int slot,
		UnitMeshBodyVariant body,
		int layer = 0)
		=> new(fileId, new ArmorCell(slot, layer), body);

	private static SectionalTargetUnit Target(
		ulong fileId,
		int slot,
		int layer,
		UnitMeshBodyVariant body)
		=> new(new AssetKey(UnitTypeId, fileId), new ArmorCell(slot, layer), body);

	/// <summary>7 个真 Any 来源 unit：头 + 躯干 + 髋 + 双腿 + 双臂，全在 0 层。</summary>
	private static SectionalSourceUnit[] StandardSource() =>
	[
		Source("aaaa000000000001", HelmetSlot, UnitMeshBodyVariant.Any),
		Source("aaaa000000000002", TorsoSlot, UnitMeshBodyVariant.Any),
		Source("aaaa000000000003", HipsSlot, UnitMeshBodyVariant.Any),
		Source("aaaa000000000004", LeftLegSlot, UnitMeshBodyVariant.Any),
		Source("aaaa000000000005", RightLegSlot, UnitMeshBodyVariant.Any),
		Source("aaaa000000000006", LeftArmSlot, UnitMeshBodyVariant.Any),
		Source("aaaa000000000007", RightArmSlot, UnitMeshBodyVariant.Any),
	];

	/// <summary>一件形状与 RE-2310 同构的护甲 + 配套头盔（披风是另一件，不在目标 kit 里）。</summary>
	private static SectionalTargetUnit[] StandardTargets()
	{
		var targets = new List<SectionalTargetUnit>
		{
			Target(0xcafe, CapeSlot, 0, UnitMeshBodyVariant.Any),
			Target(0xa001, HelmetSlot, 0, UnitMeshBodyVariant.Any),
		};

		// 躯干三层，每层 Stocky/Slim 各一个。
		var id = 0x1000UL;
		foreach (var layer in new[] { 0, 1, 2 })
		{
			targets.Add(Target(id++, TorsoSlot, layer, UnitMeshBodyVariant.Stocky));
			targets.Add(Target(id++, TorsoSlot, layer, UnitMeshBodyVariant.Slim));
		}

		// 髋只有 1 层；双腿 0/1 层（Any）；双臂 0 层（Any）+ 1 层两个身形。
		targets.Add(Target(id++, HipsSlot, 1, UnitMeshBodyVariant.Stocky));
		targets.Add(Target(id++, HipsSlot, 1, UnitMeshBodyVariant.Slim));
		targets.Add(Target(id++, LeftLegSlot, 0, UnitMeshBodyVariant.Any));
		targets.Add(Target(id++, LeftLegSlot, 1, UnitMeshBodyVariant.Any));
		targets.Add(Target(id++, RightLegSlot, 0, UnitMeshBodyVariant.Any));
		targets.Add(Target(id++, RightLegSlot, 1, UnitMeshBodyVariant.Any));
		targets.Add(Target(id++, LeftArmSlot, 0, UnitMeshBodyVariant.Any));
		targets.Add(Target(id++, LeftArmSlot, 1, UnitMeshBodyVariant.Stocky));
		targets.Add(Target(id++, LeftArmSlot, 1, UnitMeshBodyVariant.Slim));
		targets.Add(Target(id++, RightArmSlot, 0, UnitMeshBodyVariant.Any));
		targets.Add(Target(id++, RightArmSlot, 1, UnitMeshBodyVariant.Stocky));
		targets.Add(Target(id++, RightArmSlot, 1, UnitMeshBodyVariant.Slim));

		// 双肩各两个身形。
		targets.Add(Target(id++, LeftShoulderSlot, 0, UnitMeshBodyVariant.Stocky));
		targets.Add(Target(id++, LeftShoulderSlot, 0, UnitMeshBodyVariant.Slim));
		targets.Add(Target(id++, RightShoulderSlot, 0, UnitMeshBodyVariant.Stocky));
		targets.Add(Target(id++, RightShoulderSlot, 0, UnitMeshBodyVariant.Slim));
		return [.. targets];
	}
}
