using System.Globalization;

namespace HD2ModManager.Services;

/// <summary>An explicitly selected, offline eyelid group for a certified source.</summary>
public sealed record VpkOfflineBlinkOptions(string SourceSha256, string Interval, bool HeadMergeIntoBody)
{
    internal StudioOfflineBlinkInput? StudioInput { get; init; }

    public const string DefaultInterval = "4-6";
    public const int Workers = 12;

    internal static string ParseInterval(string? text)
    {
        var parts = (text ?? "").Split('-', StringSplitOptions.TrimEntries);
        var culture = CultureInfo.InvariantCulture;
        if (parts.Length != 2 || !decimal.TryParse(parts[0], NumberStyles.AllowDecimalPoint, culture, out var min)
            || !decimal.TryParse(parts[1], NumberStyles.AllowDecimalPoint, culture, out var max)
            || min < 0.25m || max > 60 || min > max || decimal.Ceiling(min * 60) > decimal.Floor(max * 60))
            throw new ArgumentException("请输入有效的最短-最长间隔（秒，例如 4-6；范围 0.25–60）。");
        return min.ToString("G29", culture) + "-" + max.ToString("G29", culture);
    }
}
