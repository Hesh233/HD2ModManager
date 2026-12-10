using HD2ModCore.Domain;

namespace HD2ModCore.Tests;

/// <summary>
/// 正式设置页只提供外置/关闭；历史内置开关不改变选项，也不替用户开启功能。
/// 枚举编号、旧 schema 解析和内部独占 boot 行为继续保持兼容。
/// </summary>
public sealed class BuiltInLuaGatingTests
{
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Mapping_OffersOnlyExternalAndOff(bool builtInLuaEnabled)
	{
		Assert.Equal(
			new[] { ArmorMappingMode.ExternalLuaEntry, ArmorMappingMode.Off },
			ArmorMappingModes.AvailableFor(builtInLuaEnabled));
	}

	[Fact]
	public void Mapping_SelectableModesMatchPhysicsAndNumericValuesStayStable()
	{
		Assert.Equal(0, (int)ArmorMappingMode.Off);
		Assert.Equal(1, (int)ArmorMappingMode.ExclusiveLuaEntry);
		Assert.Equal(2, (int)ArmorMappingMode.ExternalLuaEntry);
		Assert.Equal(0, (int)PhysicsMode.Off);
		Assert.Equal(1, (int)PhysicsMode.ExclusiveLuaEntry);
		Assert.Equal(2, (int)PhysicsMode.ExternalLuaEntry);

		var mapping = ArmorMappingModes.AvailableFor(true);
		var physics = PhysicsModes.AvailableFor(true);
		Assert.Equal(physics.Select(mode => (int)mode), mapping.Select(mode => (int)mode));
		foreach (var mode in mapping)
			Assert.Equal(((PhysicsMode)(int)mode).DisplayName(), mode.DisplayName());
	}

	[Fact]
	public void Mapping_LegacyStoredValuesAreTranslatedNotReinterpreted()
	{
		// **这是升级时最容易出错的一处。** 旧口径 0=独占 / 1=外置 / 2=真映射，
		// 新口径 0=关闭 / 1=独占 / 2=外置。直接把旧值当新值读，会把"开着独占"变成"关闭"。
		Assert.Equal(ArmorMappingMode.ExclusiveLuaEntry, ArmorMappingModes.MigrateStoredValue(0, schema: 0));
		Assert.Equal(ArmorMappingMode.ExternalLuaEntry, ArmorMappingModes.MigrateStoredValue(1, schema: 0));
		// 真映射已停用 ⇒ 落到「关闭」（同样不投放运行时，是最接近的替代）。
		Assert.Equal(ArmorMappingMode.Off, ArmorMappingModes.MigrateStoredValue(2, schema: 0));

		// 新口径的存档不做翻译，原样读。
		Assert.Equal(ArmorMappingMode.Off, ArmorMappingModes.MigrateStoredValue(0, ArmorMappingModes.CurrentSchema));
		Assert.Equal(ArmorMappingMode.ExclusiveLuaEntry, ArmorMappingModes.MigrateStoredValue(1, ArmorMappingModes.CurrentSchema));
		Assert.Equal(ArmorMappingMode.ExternalLuaEntry, ArmorMappingModes.MigrateStoredValue(2, ArmorMappingModes.CurrentSchema));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Physics_OffersOnlyExternalAndOff(bool builtInLuaEnabled)
	{
		Assert.Equal(
			new[] { PhysicsMode.ExternalLuaEntry, PhysicsMode.Off },
			PhysicsModes.AvailableFor(builtInLuaEnabled));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Mapping_NormalizeKeepsRuntimeIntentAndPreservesOff(bool builtInLuaEnabled)
	{
		Assert.Equal(ArmorMappingMode.ExternalLuaEntry,
			ArmorMappingModes.Normalize((int)ArmorMappingMode.ExclusiveLuaEntry, builtInLuaEnabled));
		Assert.Equal(ArmorMappingMode.ExternalLuaEntry,
			ArmorMappingModes.Normalize((int)ArmorMappingMode.ExternalLuaEntry, builtInLuaEnabled));
		Assert.Equal(ArmorMappingMode.Off,
			ArmorMappingModes.Normalize((int)ArmorMappingMode.Off, builtInLuaEnabled));
		foreach (var unknown in new[] { -1, ArmorMappingModes.LegacyTrueMappingValue, 999, int.MaxValue })
			Assert.Equal(ArmorMappingMode.Off, ArmorMappingModes.Normalize(unknown, builtInLuaEnabled));

		// 先按原 schema 解析，再收敛历史独占模式；原本关闭的真映射仍然关闭。
		var legacyExclusive = ArmorMappingModes.MigrateStoredValue(0, schema: 0);
		Assert.Equal(ArmorMappingMode.ExternalLuaEntry,
			ArmorMappingModes.Normalize((int)legacyExclusive, builtInLuaEnabled));
		var legacyOff = ArmorMappingModes.MigrateStoredValue(2, schema: 0);
		Assert.Equal(ArmorMappingMode.Off,
			ArmorMappingModes.Normalize((int)legacyOff, builtInLuaEnabled));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Physics_ExclusiveCollapsesToExternal(bool builtInLuaEnabled)
	{
		Assert.Equal(PhysicsMode.ExternalLuaEntry,
			PhysicsModes.Normalize((int)PhysicsMode.ExclusiveLuaEntry, builtInLuaEnabled));
		Assert.Equal(PhysicsMode.ExternalLuaEntry,
			PhysicsModes.Normalize((int)PhysicsMode.ExternalLuaEntry, builtInLuaEnabled));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Physics_OffAndUnknownValuesStayOff(bool builtInLuaEnabled)
	{
		foreach (var stored in new[] { (int)PhysicsMode.Off, -1, 3, 999, int.MaxValue })
			Assert.Equal(PhysicsMode.Off, PhysicsModes.Normalize(stored, builtInLuaEnabled));
	}

	[Fact]
	public void Defaults_AreOffForBothMappingAndPhysics()
	{
		Assert.Equal(ArmorMappingMode.Off, ArmorMappingModes.Default);
		Assert.Equal(PhysicsMode.Off, PhysicsModes.Default);
	}

	[Fact]
	public void Defaults_AreSelectableWithoutTouchingBuiltInLuaSwitch()
	{
		foreach (var builtInLuaEnabled in new[] { true, false })
		{
			Assert.Contains(ArmorMappingModes.Default, ArmorMappingModes.AvailableFor(builtInLuaEnabled));
			Assert.Contains(PhysicsModes.Default, PhysicsModes.AvailableFor(builtInLuaEnabled));
		}
	}

	[Fact]
	public void OnlyExclusiveModesOccupyBoot()
	{
		Assert.True(PhysicsMode.ExclusiveLuaEntry.OccupiesBoot());
		Assert.False(PhysicsMode.ExternalLuaEntry.OccupiesBoot());
		Assert.False(PhysicsMode.Off.OccupiesBoot());
	}
}
