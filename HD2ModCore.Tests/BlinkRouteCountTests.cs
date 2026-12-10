using HD2ModCore.Infrastructure;
using Xunit;

namespace HD2ModCore.Tests;

/// <summary>
/// 离线眨眼重建头部 Unit 后节点数会变（139 → 145），路由里的 variantPieces 计数必须同步，
/// 否则 avatar.lua 的 display_layout 断言会拒绝整次绑定（游戏里表现为换甲闪一下又退回原甲）。
/// 同一件还要带 blink=1：眼睑动画烘在它自己的状态机里，运行时得放行这个 FSM 才能继续眨眼。
/// </summary>
public sealed class BlinkRouteCountTests
{
	private static OfflineBlinkDeployment.Layout Layout(ulong id, int neutral, int blink)
		=> new(new OfflineBlinkDeployment.Head(id, new string('0', 64), new string('0', 64),
			new string('1', 64), new string('1', 64), blink), neutral);

	[Fact]
	public void PromotesTheCountOfTheBlinkRebuiltHead()
	{
		const ulong head = 0x42ad7a5e91890001, other = 0x42ad7a5e91890002;
		var route = $"{{version=2,variantPieces={{{{id='{head:x16}',count=139}},{{id='{other:x16}',count=139}}}}}}";
		var layouts = new Dictionary<ulong, OfflineBlinkDeployment.Layout> { [head] = Layout(head, 139, 145) };

		var promoted = R27PhysicsDeployment.PromoteBlinkCounts(route, layouts);

		Assert.Contains($"{{id='{head:x16}',count=145,blink=1}}", promoted, StringComparison.Ordinal);
		Assert.Contains($"{{id='{other:x16}',count=139}}", promoted, StringComparison.Ordinal);
	}

	[Fact]
	public void PromotesEveryVariantThatSharesTheHead()
	{
		const ulong head = 0x42ad7a5e91890001;
		var route = $"{{variantPieces={{{{id='{head:x16}',count=139}},{{id='{head:x16}',count=139}}}}}}";
		var layouts = new Dictionary<ulong, OfflineBlinkDeployment.Layout> { [head] = Layout(head, 139, 145) };

		var promoted = R27PhysicsDeployment.PromoteBlinkCounts(route, layouts);

		Assert.Equal($"{{variantPieces={{{{id='{head:x16}',count=145,blink=1}},{{id='{head:x16}',count=145,blink=1}}}}}}",
			promoted);
	}

	[Fact]
	public void LeavesARouteWithoutThatHeadAlone()
	{
		const ulong head = 0x42ad7a5e91890001;
		const string route = "{version=1,avatar={id='4d1c334d294dfa97',count=107}}";
		var layouts = new Dictionary<ulong, OfflineBlinkDeployment.Layout> { [head] = Layout(head, 139, 145) };

		Assert.Equal(route, R27PhysicsDeployment.PromoteBlinkCounts(route, layouts));
	}

	[Fact]
	public void StillMarksTheHeadWhenTheNodeCountDidNotChange()
	{
		const ulong head = 0x42ad7a5e91890001;
		var route = $"{{variantPieces={{{{id='{head:x16}',count=139}}}}}}";
		var layouts = new Dictionary<ulong, OfflineBlinkDeployment.Layout> { [head] = Layout(head, 139, 139) };

		Assert.Equal($"{{variantPieces={{{{id='{head:x16}',count=139,blink=1}}}}}}",
			R27PhysicsDeployment.PromoteBlinkCounts(route, layouts));
	}

	[Fact]
	public void RejectsARouteThatDisagreesWithTheRegisteredLayout()
	{
		const ulong head = 0x42ad7a5e91890001;
		var route = $"{{variantPieces={{{{id='{head:x16}',count=140}}}}}}";
		var layouts = new Dictionary<ulong, OfflineBlinkDeployment.Layout> { [head] = Layout(head, 139, 145) };

		Assert.Throws<InvalidDataException>(() => R27PhysicsDeployment.PromoteBlinkCounts(route, layouts));
	}
}
