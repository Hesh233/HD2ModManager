using HD2ModAdaptation.Analysis;
using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure.Sectional;

/// <summary>头身合并这一次**实际**会怎么做（不是开关状态）。</summary>
/// <remarks>
/// 开关打开不等于合并发生了：目标是自身素体、或目标躯干只有一层、或目标没有配套头盔时，
/// 都合并不了。界面必须照这里说话，否则用户翻一次开关、进游戏发现没变化，就再也信不过它。
/// </remarks>
internal enum SectionalHeadMergePlan
{
	/// <summary>关着。</summary>
	Off = 0,

	/// <summary>目标是自身素体：只改 <c>custom-model.json</c> 里头的挂载格。</summary>
	OwnModelRegistry = 1,

	/// <summary>目标是原版护甲：头改投目标躯干的空层，头盔套件全部隐藏。</summary>
	IntoArmorTorso = 2,

	/// <summary>目标躯干只有一层可承载，装不下「身体 + 头」两件几何。</summary>
	SkippedNoFreeTorsoLayer = 3,

	/// <summary>目标没有配套头盔：头无处安放（不是错误，只提示）。</summary>
	NoHelmetKit = 4,
}

/// <summary>来源侧的一个 unit：<c>sectional/sections.json</c> 里的 (fileId, 格子)。</summary>
/// <param name="FileId">16 位小写 hex，不带 <c>0x</c>（与 sections.json / wardrobe.json 一致）。</param>
/// <param name="Cell">注册表口径的「部位槽 × 层」。</param>
/// <param name="Body">来源声明的真实身形；未知/其他身形不参与换甲。</param>
internal sealed record SectionalSourceUnit(string FileId, ArmorCell Cell, UnitMeshBodyVariant Body);

/// <summary>目标侧的一个 unit：装备权威表里的一件。</summary>
/// <param name="Key">Unit 资源键（typeId + fileId）。</param>
/// <param name="Cell">注册表口径的「部位槽 × 层」。</param>
/// <param name="Body">装备权威表里的真实身形，不沿用来源Payload。</param>
internal sealed record SectionalTargetUnit(AssetKey Key, ArmorCell Cell, UnitMeshBodyVariant Body)
{
	/// <summary>写盘用的 16 位小写 hex 键（用于 sections.json 的 <c>SourceUnit</c> 对照与禁用集合翻译）。</summary>
	public string FileId => Key.FileId.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>「来源 unit → 目标 unit」的一条映射。同一个来源可以有多条（每个身形一条）。</summary>
internal sealed record SectionalReplacement(SectionalSourceUnit Source, SectionalTargetUnit Target);

/// <summary>
/// 一次编译的**规划结果**。纯数据 + 纯函数，不碰磁盘，可以离线单测。
/// </summary>
/// <param name="Replacements">要写出去的改名副本（一个来源可以复制成多份）。</param>
/// <param name="Hidden">要顶成隐藏壳的目标 unit（不含披风）。</param>
/// <param name="HeadMerge">头身合并这一次实际会怎么做。</param>
/// <param name="Info">不是错误、但用户该知道的话（info 级）。</param>
/// <param name="Warnings">会让他看到少件/异样的话（warning 级）。</param>
internal sealed record SectionalCompilePlan(
	IReadOnlyList<SectionalReplacement> Replacements,
	IReadOnlyList<SectionalTargetUnit> Hidden,
	SectionalHeadMergePlan HeadMerge,
	IReadOnlyList<string> Info,
	IReadOnlyList<string> Warnings)
{
	/// <summary>替换了几份（= 写出去的改名副本数）。</summary>
	public int ReplacedCount => Replacements.Count;

	/// <summary>隐藏了几份。</summary>
	public int HiddenCount => Hidden.Count;
}

/// <summary>
/// 编译规划器：**只回答"哪个来源 unit 写到哪个目标 unit、哪些目标 unit 要隐藏"**，不做任何 IO。
/// <para>
/// <b>规则只有四条</b>（2026-11-08 用户逐条确认）：
/// </para>
/// <list type="number">
/// <item>披风（slot 1）**完全不碰**：既不替换、也不隐藏——它是独立 item，游戏实现方式与别处不同。</item>
/// <item>每个来源 unit 落到目标**同部位的最外层**；先选同身材来源，缺失时才允许真 Any 来源。</item>
/// <item>目标同部位其余层、以及我们没有来源的槽位（肩），全部隐藏。</item>
/// <item>头身合并：头不进头盔套件，改投目标躯干里一个"没被身体占用的层"；头盔套件全部隐藏。</item>
/// </list>
/// <para>
/// <b>为什么用 <see cref="ArmorCell"/> 而不是网格名反推。</b>躯干的内层与护甲层网格名都是
/// <c>Torso_Armor_*</c>，内容上分不出来；注册表给的 (slot, piece_type) 才是权威格子。
/// </para>
/// </summary>
internal static class SectionalCompilePlanner
{
	/// <summary>规划一次。</summary>
	/// <param name="source">来源 unit（来自 <c>sectional/sections.json</c>）。</param>
	/// <param name="targets">目标套件的全部 unit（护甲 + 头盔；**不含披风归档**）。</param>
	/// <param name="headMerge">是否要求头身合并。</param>
	internal static SectionalCompilePlan Build(
		IReadOnlyList<SectionalSourceUnit> source,
		IReadOnlyList<SectionalTargetUnit> targets,
		bool headMerge)
	{
		ArgumentNullException.ThrowIfNull(source);
		ArgumentNullException.ThrowIfNull(targets);

		// sections.json 每个 FileId 只能保存一个身份：同键同身份可去重，同键异身份必须 fail closed。
		targets = DeduplicateTargets(targets);

		var info = new List<string>();
		var warnings = new List<string>();
		var replacements = new List<SectionalReplacement>();

		var helmetSlot = (int)(ArmorStructure.SlotOf(ArmorPart.Helmet) ?? 0u);
		var capeSlot = (int)(ArmorStructure.SlotOf(ArmorPart.Cape) ?? 1u);
		var torsoSlot = (int)(ArmorStructure.SlotOf(ArmorPart.Torso) ?? 2u);

		// ① 来源按「部位 × 真实身形」分别取最里层。Stocky/Slim 是两件，不是重复项；头盔也不例外。
		foreach (var unit in source.Where(unit => !unit.Cell.IsKnown))
			warnings.Add($"来源 unit 0x{unit.FileId} 没有权威格子（部位/层未定位）：不会写出去。");
		foreach (var unit in source.Where(unit => unit.Cell.IsKnown && !IsKnownBody(unit.Body)))
			warnings.Add($"来源 unit 0x{unit.FileId} 的身材未知：不会跨身材猜测或写出去。");

		var bySlot = source
			.Where(unit => unit.Cell.IsKnown && IsKnownBody(unit.Body))
			.GroupBy(unit => unit.Cell.Slot)
			.OrderBy(group => group.Key)
			.ToDictionary(
				group => group.Key,
				group => group
					.GroupBy(unit => unit.Body)
					.OrderBy(bodyGroup => bodyGroup.Key, BodyComparer)
					.Select(bodyGroup => bodyGroup
						.OrderBy(unit => unit.Cell.Layer)
						.ThenBy(unit => unit.FileId, StringComparer.Ordinal)
						.First())
					.ToArray());

		foreach (var slot in bySlot.Keys)
		{
			var slotUnits = source.Where(unit => unit.Cell.Slot == slot && IsKnownBody(unit.Body)).ToArray();
			foreach (var bodyGroup in slotUnits.GroupBy(unit => unit.Body).Where(group => group.Count() > 1))
				warnings.Add(
					$"部位「{ArmorStructure.Display(ArmorStructure.FromSlot((uint)slot))}」的 {bodyGroup.Key} 有 {bodyGroup.Count()} 个来源 unit："
					+ $"只写出最里那一个（0x{bodyGroup.OrderBy(unit => unit.Cell.Layer).ThenBy(unit => unit.FileId, StringComparer.Ordinal).First().FileId}），其余不会写出去。");
		}

		// ② 目标按部位分组。格子未知的目标不进分组 → 它们会自动落到隐藏集（保守优先）。
		var targetBySlot = targets
			.Where(target => target.Cell.IsKnown)
			.GroupBy(target => target.Cell.Slot)
			.ToDictionary(
				group => group.Key,
				group => group
					.OrderBy(target => target.Cell.Layer)
					.ThenBy(target => target.Key.FileId)
					.ToArray());

		var hasHead = bySlot.TryGetValue(helmetSlot, out var headUnits) && headUnits.Length != 0;
		var hasTorso = bySlot.TryGetValue(torsoSlot, out var torsoUnits) && torsoUnits.Length != 0;

		// ③ 头身合并先定层：身体占最外层、头占次外层。
		//    为什么身体在外层：护甲件的 mesh0 是 lod=-1 的深度剔除代理，挂在更内层的几何会被它挡掉。
		var merge = SectionalHeadMergePlan.Off;
		var bodyLayer = -1;
		var headLayer = -1;
		if (headMerge && hasHead && hasTorso)
		{
			var torsoLayers = targetBySlot.TryGetValue(torsoSlot, out var torsoTargets)
				? torsoTargets.Select(target => target.Cell.Layer).Distinct().OrderByDescending(layer => layer).ToArray()
				: [];
			if (torsoLayers.Length < 2)
			{
				merge = SectionalHeadMergePlan.SkippedNoFreeTorsoLayer;
				warnings.Add(
					$"目标躯干的可用层只有 {torsoLayers.Length} 层，装不下「身体 + 头」两件几何："
					+ "本次不做头身合并，头仍由头盔套件承载。");
			}
			else
			{
				merge = SectionalHeadMergePlan.IntoArmorTorso;
				bodyLayer = torsoLayers[0];
				headLayer = torsoLayers[1];
			}
		}

		// ④ 逐部位：披风不管，头单独，其余落到最外层（合并时躯干改落到 bodyLayer）。
		foreach (var (slot, units) in bySlot)
		{
			if (slot == capeSlot) continue;
			if (slot == helmetSlot) continue;

			if (!targetBySlot.TryGetValue(slot, out var slotTargets) || slotTargets.Length == 0)
			{
				foreach (var unit in units)
					warnings.Add(
						$"目标没有「{ArmorStructure.Display(ArmorStructure.FromSlot((uint)slot))}」这个部位："
						+ $"来源 unit 0x{unit.FileId} 不会写出去，那一块会消失。");
				continue;
			}

			var carrier = merge == SectionalHeadMergePlan.IntoArmorTorso && slot == torsoSlot
				? bodyLayer
				: slotTargets.Max(target => target.Cell.Layer);

			AddReplacements(units, slotTargets.Where(target => target.Cell.Layer == carrier), replacements, warnings);
		}

		// ⑤ 头：合并时落到躯干空层，否则落到头盔套件的 slot 0。
		if (hasHead)
		{
			if (merge == SectionalHeadMergePlan.IntoArmorTorso && headLayer >= 0
				&& targetBySlot.TryGetValue(torsoSlot, out var torsoTargets))
			{
				var placed = AddReplacements(
					headUnits!, torsoTargets.Where(target => target.Cell.Layer == headLayer), replacements, warnings);

				info.Add(
					$"头身合并：头落到「{ArmorStructure.Display(ArmorPart.Torso)}」第 {headLayer} 层（{placed} 个 unit），"
					+ $"身体落到第 {bodyLayer} 层；头盔套件的件全部隐藏。");
			}
			else if (targetBySlot.TryGetValue(helmetSlot, out var helmetTargets) && helmetTargets.Length != 0)
			{
				// 头盔套件通常只有一个 unit（slot0/pc0/Any）；少数带第二个件，那一个走隐藏。
				var lowest = helmetTargets.Min(target => target.Cell.Layer);
				AddReplacements(headUnits!, helmetTargets.Where(target => target.Cell.Layer == lowest), replacements, warnings);
			}
			else
			{
				merge = SectionalHeadMergePlan.NoHelmetKit;
				info.Add("这件护甲在游戏里没有配套头盔 item：头将无处安放，其余部件照常编译。");
			}
		}

		// ⑥ 隐藏集 = 目标全集 − 替换掉的 − 披风。
		var replaced = replacements.Select(replacement => replacement.Target.Key).ToHashSet();
		var hidden = targets
			.Where(target => !replaced.Contains(target.Key))
			.Where(target => !target.Cell.IsCape)
			.OrderBy(target => target.Key.FileId)
			.ToArray();

		return new SectionalCompilePlan(replacements, hidden, merge, info, warnings);
	}

	private static SectionalTargetUnit[] DeduplicateTargets(IReadOnlyList<SectionalTargetUnit> targets)
	{
		var byKey = new Dictionary<AssetKey, SectionalTargetUnit>();
		var unique = new List<SectionalTargetUnit>(targets.Count);
		foreach (var target in targets)
		{
			if (byKey.TryGetValue(target.Key, out var existing))
			{
				if (existing.Cell == target.Cell && existing.Body == target.Body)
					continue;

				throw new InvalidDataException(
					$"目标 unit 0x{target.Key.TypeId:x16}:0x{target.FileId} 的身份冲突："
					+ $"已有（slot {existing.Cell.Slot}, layer {existing.Cell.Layer}, {existing.Body}），"
					+ $"又出现（slot {target.Cell.Slot}, layer {target.Cell.Layer}, {target.Body}）；"
					+ "同一目标键不能双写或猜测身份。");
			}

			byKey.Add(target.Key, target);
			unique.Add(target);
		}
		return unique.ToArray();
	}

	private static readonly IComparer<UnitMeshBodyVariant> BodyComparer
		= Comparer<UnitMeshBodyVariant>.Create((left, right) => ArmorStructure.OrderBody(left).CompareTo(ArmorStructure.OrderBody(right)));

	private static bool IsKnownBody(UnitMeshBodyVariant body)
		=> body is UnitMeshBodyVariant.Stocky or UnitMeshBodyVariant.Slim or UnitMeshBodyVariant.Any;

	/// <summary>
	/// 目标优先取完全同身材的来源；只有真 Any 来源才能补具体身材。
	/// 具体身材来源绝不能写进另一具体身材或 Any 目标，未知身材一律不写。
	/// </summary>
	private static int AddReplacements(
		IReadOnlyList<SectionalSourceUnit> sourceUnits,
		IEnumerable<SectionalTargetUnit> targetUnits,
		ICollection<SectionalReplacement> replacements,
		ICollection<string> warnings)
	{
		var placed = 0;
		foreach (var target in targetUnits)
		{
			if (!IsKnownBody(target.Body))
			{
				warnings.Add($"目标 unit 0x{target.FileId} 的身材未知：保持隐藏，不跨身材猜测。");
				continue;
			}

			var exact = sourceUnits.FirstOrDefault(unit => unit.Body == target.Body);
			var generic = target.Body != UnitMeshBodyVariant.Any
				? sourceUnits.FirstOrDefault(unit => unit.Body == UnitMeshBodyVariant.Any)
				: null;
			var selected = exact ?? generic;
			if (selected is null)
			{
				warnings.Add(
					$"目标 unit 0x{target.FileId}（{ArmorStructure.DisplayBody(target.Body)}）没有同身材或真 Any 来源：保持隐藏。");
				continue;
			}

			replacements.Add(new SectionalReplacement(selected, target));
			placed++;
		}
		return placed;
	}
}
