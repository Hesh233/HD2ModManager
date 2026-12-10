using HD2ModCore.Application;
using HD2ModCore.Decoration;

namespace HD2ModCore.Infrastructure;

/// <summary>
/// <c>Overwrite/</c> 里哪些条目算"管理器派生产物"——判据集中在这里。
/// <para>
/// <b>为什么需要这份名单。</b>换甲（<c>vpk rekey</c>）、分件编译、头身合并三条派生链
/// 都会往同一个 <c>Overwrite/</c> 写字：patch 由物化器写，结构文件由编译基座在物化**之后**写
/// （见 <see cref="OverwriteMaterializer"/> 与 <see cref="SectionalCompiler"/>）。
/// 任何"这个目录是不是纯托管产物"的判定只要只认得其中一类，另一类就会被当成用户手工文件——
/// 表现是一次莫名其妙的拒绝部署（2026-12-01：分件模型 test07 的 <c>components.json</c>
/// 被 <see cref="NativeFirstArmorMode"/> 判成外来条目，整份活动配置部署失败）。
/// </para>
/// <para>
/// <b>名单只做"认得出/认不出"，不做"能不能删"。</b>能不能删仍然只由
/// <see cref="ManagedOverwriteDirectory"/> 的归属标记决定，这里放宽一个文件名的识别
/// 不会让谁多删一个字节。
/// </para>
/// </summary>
public static class ManagedOverwriteFiles
{
	/// <summary>归属标记里写的固定内容。写别的内容就等于没写。</summary>
	public const string GeneratedMarkerValue = "generated";

	/// <summary>
	/// 管理器写在 <c>Overwrite/</c> 里的结构文件：不参与部署，只描述"同目录的 patch 该怎么读"。
	/// <para>
	/// 三个都来自同一个地方——<see cref="VpkPayloadCollector"/> 的结构文件名单，
	/// 也就是"转换产出里不是 patch 的那几个"。这里刻意重复列出而不是引用它的私有名单：
	/// 那份名单管的是搬运动作（含 <c>single-skeleton.json</c> 这类只在载荷里出现的文件），
	/// 与"会出现在 <c>Overwrite/</c> 里"的集合并不相同，混用会让判定比需要的更松。
	/// </para>
	/// </summary>
	public static IReadOnlyList<string> StructuralFileNames { get; } =
	[
		WardrobeSectionMapFile.FileName, // sections.json——分件掩码表
		SectionGroupFile.FileName,       // components.json——组表（键已翻译成目标护甲）
		VpkCustomModelFile.FileName,     // custom-model.json——头身合并后的注册表
	];

	/// <summary>这个文件名是不是管理器会写进 <c>Overwrite/</c> 的结构文件。</summary>
	public static bool IsStructural(string fileName)
		=> !string.IsNullOrWhiteSpace(fileName)
			&& StructuralFileNames.Contains(fileName, StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// 这个条目是不是管理器派生会产出的东西：patch / sidecar、结构文件、归属标记。
	/// <para>
	/// <b>子目录一律不算。</b>三条派生链都只往顶层平铺写文件；出现子目录就说明有人手工整理过
	/// 这个目录，此时"它是不是纯托管产物"已经没有确定答案，交回给调用方拒绝。
	/// </para>
	/// </summary>
	public static bool IsManagedEntry(string path, IPatchFileNameParser parser)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(path);
		ArgumentNullException.ThrowIfNull(parser);

		if (Directory.Exists(path)) return false;
		var name = Path.GetFileName(path);
		if (ManagedOverwriteMarkers.All.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;
		if (IsStructural(name)) return true;
		return parser.TryParse(name, out _);
	}

	/// <summary>
	/// 这个目录是不是换甲写出来的（换甲归属标记在场，且内容确实是"generated"）。
	/// <para>
	/// 标记在、内容被改过，等同于标记不在：<c>ManagedOverwriteDirectory.Commit</c> 只写这一个值，
	/// 别的内容意味着有人动过这个目录。
	/// </para>
	/// </summary>
	public static bool HasGeneratedRekeyMarker(string overwriteDirectory)
	{
		var marker = Path.Combine(overwriteDirectory, ManagedOverwriteMarkers.VpkRekey);
		if (!File.Exists(marker)) return false;
		try
		{
			return File.ReadAllText(marker).Trim() == GeneratedMarkerValue;
		}
		catch (Exception error) when (error is IOException or UnauthorizedAccessException)
		{
			return false;
		}
	}

	/// <summary>
	/// 列出这个目录里管理器派生不会产出的条目（子目录带尾斜杠表示）。
	/// 空数组 = 这个目录看起来就是纯托管产物。
	/// </summary>
	public static string[] FindUnexpectedEntries(string overwriteDirectory, IPatchFileNameParser parser)
		=> Directory.EnumerateFileSystemEntries(overwriteDirectory)
			.Where(path => !IsManagedEntry(path, parser))
			.Select(path => Directory.Exists(path) ? Path.GetFileName(path) + "/" : Path.GetFileName(path))
			.OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
			.ToArray();
}
