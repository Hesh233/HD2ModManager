namespace HD2ModCore.Domain;

/// <summary>
/// 物理骨骼（jigglebone 二次运动）的落地方式。
///
/// 与 <see cref="ArmorMappingMode"/> 保留相同的历史三态编号；设置页只提供关闭 / 外置入口。
/// 物理是纯运行时计算，没有"真映射"这一档；历史独占值仅供旧设置与内部实现兼容。
/// </summary>
public enum PhysicsMode
{
	/// <summary>不启用物理。不生成任何 Lua，也不占 boot。</summary>
	Off = 0,

	/// <summary>
	/// 历史独占 lua 入口。保留编号和内部实现，不再是设置页选项。
	/// 正常设置读写经 <see cref="PhysicsModes.Normalize"/> 收敛为外置入口。
	/// </summary>
	ExclusiveLuaEntry = 1,

	/// <summary>
	/// 外置加载器兼容。导出已验收的成套 R24 物理运行时 ZIP，
	/// 由玩家手动导入 mod 库部署；不使用旧单 Lua 导出路径。
	/// </summary>
	ExternalLuaEntry = 2,
}

public static class PhysicsModes
{
	/// <summary>
	/// 默认关闭。物理是"额外效果"，默认不替用户开启——想用的人主动选，
	/// 这样发布初版时不会突然给所有人加一份运行时开销。
	/// （2026-11-03 试过改成「独占 boot」，当天就改回来了：物理要读游戏自己的
	/// boot 归档，默认开等于把一个必然失败的分支变成默认路径。）
	/// </summary>
	public const PhysicsMode Default = PhysicsMode.Off;

	/// <summary>该模式是否需要投放 Lua 运行时。</summary>
	public static bool UsesRuntimeLua(this PhysicsMode mode)
		=> mode is PhysicsMode.ExclusiveLuaEntry or PhysicsMode.ExternalLuaEntry;

	/// <summary>该模式是否需要**占用 boot**（只有独占入口需要）。</summary>
	public static bool OccupiesBoot(this PhysicsMode mode)
		=> mode is PhysicsMode.ExclusiveLuaEntry;

	public static string DisplayName(this PhysicsMode mode) => mode switch
	{
		PhysicsMode.ExclusiveLuaEntry => "独占 boot",
		PhysicsMode.ExternalLuaEntry => "外置加载器兼容",
		PhysicsMode.Off => "关闭",
		_ => mode.ToString(),
	};

	public static string Description(this PhysicsMode mode) => mode switch
	{
		PhysicsMode.ExclusiveLuaEntry =>
			"物理运行时合并进管理器自己的启动补丁，由游戏自身的 Lua VM 加载，不需要第三方加载器。",
		PhysicsMode.ExternalLuaEntry =>
			"导出已验收的成套 R24 物理运行时 ZIP，并打开所在文件夹，由你手动导入 mod 库部署；管理器不会自动部署该包。",
		PhysicsMode.Off =>
			"不导出或启用物理运行时；已手动加入 mod 库的外置包需由你自行管理。",
		_ => string.Empty,
	};

	/// <summary>
	/// 当前仅提供外置与关闭。保留历史参数以兼容调用方，其值不再控制选项。
	/// </summary>
	public static IReadOnlyList<PhysicsMode> AvailableFor(bool builtInLuaEnabled)
		=> [PhysicsMode.ExternalLuaEntry, PhysicsMode.Off];

	/// <summary>
	/// 历史「独占」统一收敛到「外置」，保留使用运行时的意图。
	/// 关闭及未知值仍为关闭；历史总开关参数不再改变模式。
	/// </summary>
	public static PhysicsMode Normalize(int value, bool builtInLuaEnabled)
	{
		var mode = Enum.IsDefined(typeof(PhysicsMode), value) ? (PhysicsMode)value : Default;
		return mode == PhysicsMode.ExclusiveLuaEntry ? PhysicsMode.ExternalLuaEntry : mode;
	}
}
