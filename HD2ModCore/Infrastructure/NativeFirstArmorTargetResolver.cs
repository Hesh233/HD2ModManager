using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure;

/// <summary>
/// 把映射目标解析成"这套装备的原生身体护甲"。
/// <para>
/// <b>为什么需要它。</b>单骨架是一整具身体，运行时交接要的是身体护甲；用户在映射页选到的是
/// 「仅头盔」或「仅披风」那半边。以前的做法是直接拒绝（"只能映射到身体护甲"），
/// 2026-12-02 改成补齐：把半边目标补成同一套的身体护甲，映射页与部署期共用这一份判定，
/// 免得两边各猜一套。
/// </para>
/// <para>
/// 判定顺序：① 同一 (dlc, set_id)；② 同一套里只有**重复登记**的护甲（件表逐件相同，
/// 典型是 B-01 的 11 件护甲）时视为同一件，取能配上同套头盔的那件；
/// ③ 同一 dlc 下同名（同一套的护甲 kit 与头盔 kit 常带不同 set_id：CM-09、DS-191、O-44…）。
/// 有歧义就返回 <c>null</c>：调用方按"这一条跳过并记警告"处理，绝不静默换到错误的护甲上。
/// </para>
/// </summary>
public static class NativeFirstArmorTargetResolver
{
	/// <summary>读索引后解析；索引缺失时返回 <c>null</c>（调用方保留原目标，不做改动）。</summary>
	public static async ValueTask<uint?> ResolveBodyArmorAsync(
		StoragePaths paths,
		uint targetItemId,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(paths);
		var authority = await ArmorAuthorityIndexReader.TryReadAsync(paths, cancellationToken).ConfigureAwait(false);
		return authority is null ? null : TryResolveBodyArmor(authority, targetItemId);
	}

	/// <summary>目标是护甲就原样返回；是头盔/披风则补成同一套的身体护甲；解析不出来返回 <c>null</c>。</summary>
	public static uint? TryResolveBodyArmor(GameDataAuthoritySnapshot authority, uint targetItemId)
	{
		ArgumentNullException.ThrowIfNull(authority);
		var kits = authority.Kits;
		var armors = kits.Where(kit => kit.Kind == GameDataEquipmentKitKind.Armor && kit.ItemId == targetItemId).ToArray();
		if (armors.Length == 1) return targetItemId;
		// 同一个 ItemId 登记了多件护甲：索引本身就自相矛盾，不猜。
		if (armors.Length > 1) return null;
		var half = kits.FirstOrDefault(kit => kit.ItemId == targetItemId);
		return half is null ? null : FindPairedArmor(kits, half);
	}

	/// <summary>按同一套找配套的身体护甲：先 (dlc, set_id)，再重复登记，再同一 dlc 下同名。</summary>
	internal static uint? FindPairedArmor(IReadOnlyList<GameDataAuthorityKit> kits, GameDataAuthorityKit half)
	{
		var armors = kits.Where(kit => kit.Kind == GameDataEquipmentKitKind.Armor).ToArray();
		if (armors.Length == 0) return null;
		if (half.SetId != 0)
		{
			var exact = Unique(armors.Where(kit => kit.SetId == half.SetId && kit.DlcId == half.DlcId));
			if (exact is not null) return exact;
			var sameSet = armors.Where(kit => kit.SetId == half.SetId).ToArray();
			if (sameSet.Length == 1) return sameSet[0].ItemId;
			// B-01 这类套：同一副外观按 dlc 重复登记了十几件（实测 11 件里 7 件件表逐件相同），
			// 另外几件是共用同一 set_id 的别的款式。取**占多数的那一组**——它才是这套的常规外观；
			// 组大小打平时说明确实分不清，宁可不猜。
			if (sameSet.Length > 1)
			{
				var dominant = sameSet
					.GroupBy(Signature, StringComparer.Ordinal)
					.OrderByDescending(group => group.Count())
					.ThenBy(group => group.Min(kit => kit.ItemId))
					.Take(2)
					.ToArray();
				if (dominant[0].Count() > (dominant.Length > 1 ? dominant[1].Count() : 0))
				{
					// 组里优先取"自己有同套头盔"的那件，部署期才能认证到头盔。
					return dominant[0]
						.OrderBy(kit => HasOwnHelmet(kits, kit) ? 0 : 1)
						.ThenBy(kit => kit.ItemId)
						.First().ItemId;
				}
			}
		}
		return Unique(armors.Where(kit => kit.DlcId == half.DlcId
			&& string.Equals(kit.DisplayName, half.DisplayName, StringComparison.OrdinalIgnoreCase)));
	}

	/// <summary>一件头盔/披风的头部 Unit（覆盖部位 0 的 Unit 资源）。</summary>
	internal static ulong[] HeadUnits(GameDataAuthorityKit kit)
		=> kit.Pieces
			.Where(piece => piece.Slot == 0 && piece.UnitAssetKey.TypeId == NativeFirstArmorDeployment.UnitAssetTypeId)
			.Select(piece => piece.UnitAssetKey.FileId)
			.Where(id => id != 0)
			.Distinct()
			.Order()
			.ToArray();

	private static uint? Unique(IEnumerable<GameDataAuthorityKit> kits)
	{
		var ids = kits.Select(kit => kit.ItemId).Distinct().ToArray();
		return ids.Length == 1 ? ids[0] : null;
	}

	private static bool HasOwnHelmet(IReadOnlyList<GameDataAuthorityKit> kits, GameDataAuthorityKit armor)
		=> kits.Any(kit => kit.Kind == GameDataEquipmentKitKind.Helmet
			&& kit.SetId == armor.SetId && kit.DlcId == armor.DlcId);

	private static string Signature(GameDataAuthorityKit kit)
		=> string.Join(';', kit.Pieces
			.Select(piece => string.Join(':',
				piece.RawBodyType, piece.Slot, piece.PieceType,
				piece.UnitAssetKey.TypeId.ToString("x16"), piece.UnitAssetKey.FileId.ToString("x16")))
			.OrderBy(text => text, StringComparer.Ordinal));
}
