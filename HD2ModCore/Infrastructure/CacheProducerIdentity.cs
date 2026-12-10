namespace HD2ModCore.Infrastructure;

/// <summary>
/// 派生缓存的"生产者身份"——**是这份缓存由哪一份代码算出来的**。
/// <para>
/// <b>为什么必须有。</b>缓存文件名只由"输入"决定（整库快照的 generation、单节点的文件指纹），
/// 跟代码无关。于是一份由旧 DLL 算出来的事实，在换了新 DLL 之后照样命中：修好的 bug 还在，
/// 用户看到的现象是"我替换了 DLL，还是一模一样的报错"。
/// 2026-12-01 实测就是这样——<see cref="NativeFirstArmorMode"/> 的误判已经修掉，
/// 部署仍然报同一句话，因为命中的是 21:17 那份缓存里旧代码写下的 Error 级问题，
/// 新代码根本没有机会被调用到。
/// </para>
/// <para>
/// <b>为什么用模块版本 ID（MVID）而不是手写的版本号。</b>手写版本号是一条"人记得改"的约定，
/// 而这次出事的恰恰是没人会记得改的那种地方；MVID 由编译器在每次构建时生成，
/// 改一行代码就换一个值，确定性构建下同一份源码仍然得到同一个值。
/// 代价是每次重新构建都会让整库事实重算一次（秒级），换取"换了代码就一定会重算"。
/// </para>
/// </summary>
internal static class CacheProducerIdentity
{
	/// <summary>把"生产者种类"与"这一份构建"拼成一个可比的身份证。</summary>
	public static string Of(string producerVersion, Type producerType)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(producerVersion);
		ArgumentNullException.ThrowIfNull(producerType);
		return producerVersion + "+" + producerType.Assembly.ManifestModule.ModuleVersionId.ToString("N");
	}
}
