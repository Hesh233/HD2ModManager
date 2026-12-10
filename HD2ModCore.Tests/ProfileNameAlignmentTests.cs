using HD2ModCore.Infrastructure;

namespace HD2ModCore.Tests;

public sealed class ProfileNameAlignmentTests
{
	[Theory]
	[InlineData("[单骨架模型]test01", "[单骨架动画](test01)")]
	[InlineData("[单骨架模型]转换3natg8", "[单骨架动画](转换3natg8)")]
	[InlineData("[单骨架模型](test11)", "[单骨架动画](test11)")]
	[InlineData("[单骨架动画](转换3natg8)_2", "[单骨架模型]转换3natg8")]
	[InlineData("Chef", "[单骨架动画](Chef)")]
	[InlineData("Chef (2)", "chef")]
	[InlineData("[单骨架模型][V2]Chef", "[单骨架动画](chef)")]
	[InlineData("Chef-Shared", "Chef Shared")]
	public void TryAlign_MatchingNames_IsAligned(string model, string companion)
	{
		Assert.True(ProfileNameAlignment.TryAlign(model, companion, out var reason), reason);
		Assert.Empty(reason);
	}

	[Fact]
	public void TryAlign_Mismatch_ReasonNamesBothTokens()
	{
		Assert.False(ProfileNameAlignment.TryAlign("[单骨架模型]test01", "[单骨架动画](test07)", out var reason));
		Assert.Contains("test01", reason);
		Assert.Contains("test07", reason);
		Assert.Contains("没有对齐", reason);
	}

	[Theory]
	[InlineData("[单骨架模型]test01", "[单骨架动画](test07)")]
	[InlineData("[单骨架模型]test11", "[单骨架动画](test1)")]
	[InlineData("Chef (换甲版)", "[单骨架动画](Chef)")]
	[InlineData("[单骨架模型]test01", "[单骨架动画]")]
	public void TryAlign_DifferentNames_ReportsBothTokens(string model, string companion)
	{
		Assert.False(ProfileNameAlignment.TryAlign(model, companion, out var reason));
		Assert.False(string.IsNullOrWhiteSpace(reason));
	}

	[Fact]
	public void TryAlign_MissingName_CannotAlign()
	{
		Assert.False(ProfileNameAlignment.TryAlign("[单骨架模型]test01", null, out var reason));
		Assert.Contains("解析不出", reason);
		Assert.False(ProfileNameAlignment.TryAlign("   ", "[单骨架动画](test01)", out _));
	}

	[Fact]
	public void ResolveToken_KeepsTrailingDigitsThatArePartOfTheName()
	{
		// test11 的 11 是标识的一部分，不能被当成去重序号剥掉，否则 test01/test07 会全等。
		Assert.Equal("test11", ProfileNameAlignment.ResolveToken("[单骨架模型]test11"));
		Assert.Equal("test01", ProfileNameAlignment.ResolveToken("[单骨架动画](test01)"));
	}

	[Fact]
	public void ResolveToken_StripsOnlyRealDeduplicationSuffix()
	{
		Assert.Equal("chef", ProfileNameAlignment.ResolveToken("Chef_2"));
		Assert.Equal("chef", ProfileNameAlignment.ResolveToken("Chef (2)"));
		Assert.Equal("chef", ProfileNameAlignment.ResolveToken("Chef（2）"));
		Assert.Equal("chef", ProfileNameAlignment.ResolveToken("Chef-2"));
	}
}
