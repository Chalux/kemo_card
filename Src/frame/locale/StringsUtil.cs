using System.Globalization;

namespace KemoCard.Frame.Locale;

/// <summary>按游戏语言缩写显示数值，独立于操作系统的区域设置。</summary>
public static class StringsUtil
{
    private static readonly string[] Chinese = ["", "万", "亿", "万亿", "亿亿"];
    private static readonly string[] Traditional = ["", "萬", "億", "萬億", "億億"];
    private static readonly string[] English = ["", "k", "m", "b", "t", "q"];

    /// <summary>小数默认保留至多两位。缩写时向零截断，避免未满一亿的生命被显示为一亿。</summary>
    public static string FormatNumber(double value, string? locale, int decimals = 2)
    {
        var format = decimals switch
        {
            0 => "0",
            1 => "0.#",
            2 => "0.##",
            _ => throw new ArgumentOutOfRangeException(nameof(decimals)),
        };

        if (!double.IsFinite(value) || value == 0)
            return "0";

        locale ??= "";
        var chinese = locale.Equals("zh", StringComparison.OrdinalIgnoreCase)
            || locale.StartsWith("zh_", StringComparison.OrdinalIgnoreCase)
            || locale.StartsWith("zh-", StringComparison.OrdinalIgnoreCase);
        var step = chinese ? 10_000 : 1_000;
        if (Math.Abs(value) < step)
        {
            // 与缩写分支同口径：按 decimals 向零截断后再格式化，避免 999.999 被四舍五入成 1000。
            // 该分支内 |value| < 10000，转 decimal 可规避二进制浮点乘法误差（如 0.29 * 100）。
            var smallPrecision = decimals switch { 0 => 1m, 1 => 10m, _ => 100m };
            var decValue = (decimal)value;
            // Math.BitDecrement(1000.0) 转 decimal 会舍入到 1000m；钳制在最大未满 step 的可表示小数，
            // 严守“未满 step 不得显示为 step”的不变量。
            var maxBelowStep = step - (1m / smallPrecision);
            if (Math.Abs(decValue) >= step)
            {
                decValue = decValue < 0m ? -maxBelowStep : maxBelowStep;
            }
            var truncated = Math.Truncate(decValue * smallPrecision) / smallPrecision;
            if (truncated == 0m)
                truncated = 0m;
            return truncated.ToString(format, CultureInfo.InvariantCulture);
        }

        var units = English;
        if (chinese)
        {
            var dotIndex = locale.IndexOf('.');
            var baseLocale = dotIndex >= 0 ? locale.AsSpan(0, dotIndex) : locale.AsSpan();
            var traditional = baseLocale.Contains("Hant".AsSpan(), StringComparison.OrdinalIgnoreCase)
                || baseLocale.EndsWith("TW".AsSpan(), StringComparison.OrdinalIgnoreCase)
                || baseLocale.EndsWith("HK".AsSpan(), StringComparison.OrdinalIgnoreCase)
                || baseLocale.EndsWith("MO".AsSpan(), StringComparison.OrdinalIgnoreCase);
            units = traditional ? Traditional : Chinese;
        }

        var index = 1;
        var divisor = (double)step;
        while (index + 1 < units.Length && Math.Abs(value) >= divisor * step)
        {
            divisor *= step;
            index++;
        }

        var precision = decimals switch { 0 => 1, 1 => 10, _ => 100 };
        var scaled = Math.Truncate(value / (divisor / precision)) / precision;
        if (scaled == 0)
            scaled = 0;
        return scaled.ToString(format, CultureInfo.InvariantCulture) + units[index];
    }
}
