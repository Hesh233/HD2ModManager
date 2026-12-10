namespace HD2ModCore.Infrastructure;

/// <summary>
/// 配置页里的「模型」名字与「骨架动画配套」名字是否指向同一个标识。
///
/// <para>
/// 管理器对单骨架模型的约定命名是 <c>[单骨架模型]&lt;标识&gt;</c> 配
/// <c>[单骨架动画](&lt;标识&gt;)</c>。同步前必须先证明两边说的是同一个模型，
/// 否则会把 A 的 profile 写成 B 的骨架配置，游戏里表现为换甲后骨架错位。
/// </para>
/// <para>
/// 判定只依赖显示名，不依赖目录名或元数据：用户在配置页里看到的、改的，就是判定依据。
/// </para>
/// </summary>
public static class ProfileNameAlignment
{
	/// <summary>名字结尾的去重序号：<c>_2</c>、<c> (2)</c>、<c>（2）</c>、<c>-2</c>。必须有分隔符或括号。</summary>
	private static readonly System.Text.RegularExpressions.Regex TrailingOrdinal =
		new(@"(?:[_\-\s]+[\(（]?\d+[\)）]?|[\(（]\d+[\)）])$",
			System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

	/// <summary>
	/// 从显示名里取出对齐标识：去掉前导 <c>[标签]</c>，剩余若整体被括号包住就取括号内，
	/// 再剥掉结尾的去重序号；最后忽略大小写与空格/连字符/下划线比较。
	/// 解析不出内容时返回空串。
	/// </summary>
	public static string ResolveToken(string? name)
	{
		if (string.IsNullOrWhiteSpace(name)) return string.Empty;
		var text = name.Trim();
		// 可能有多层标签：[单骨架模型][V2]Chef
		while (text.StartsWith('[') && text.IndexOf(']') is var close && close > 0)
			text = text[(close + 1)..].Trim();
		// 先剥去重序号再判括号：`(转换3natg8)_2` 剥掉 `_2` 后才是整体括号。
		text = TrailingOrdinal.Replace(text, string.Empty).Trim();
		// 整体被括号包住才算"括号里的标识"：Chef (换甲版) 不该只取"换甲版"。
		if (text.Length >= 2 && text[0] is '(' or '（' && text[^1] is ')' or '）')
			text = text[1..^1].Trim();
		text = TrailingOrdinal.Replace(text, string.Empty);

		var builder = new System.Text.StringBuilder(text.Length);
		foreach (var character in text)
			if (!char.IsWhiteSpace(character) && character is not ('-' or '_' or '·' or '—' or '–'))
				builder.Append(char.ToLowerInvariant(character));
		return builder.ToString();
	}

	/// <summary>两个名字是否对齐；<paramref name="reason"/> 给出可直接展示的原因。</summary>
	public static bool TryAlign(string? modelName, string? companionName, out string reason)
	{
		var modelToken = ResolveToken(modelName);
		var companionToken = ResolveToken(companionName);
		if (modelToken.Length == 0 || companionToken.Length == 0)
		{
			reason = "名字里解析不出可对齐的标识";
			return false;
		}
		if (!string.Equals(modelToken, companionToken, StringComparison.Ordinal))
		{
			reason = $"名字没有对齐（{modelToken} ≠ {companionToken}）";
			return false;
		}
		reason = string.Empty;
		return true;
	}
}
