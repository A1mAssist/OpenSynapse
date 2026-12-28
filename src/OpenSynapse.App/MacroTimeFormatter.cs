using System.Globalization;
using Windows.Globalization.NumberFormatting;

namespace OpenSynapse.App;

internal sealed partial class MacroTimeFormatter : INumberFormatter2, INumberParser
{
    public static string FormatMilliseconds(long milliseconds) => milliseconds is > 0 and < 10
        ? $"{milliseconds} ms"
        : AppStrings.FormatText("MacroStepDelayText", milliseconds / 1000d);

    public string FormatDouble(double value) => double.IsFinite(value)
        ? FormatMilliseconds((long)Math.Round(value * 1000, MidpointRounding.AwayFromZero))
        : string.Empty;

    public double? ParseDouble(string text)
    {
        // A bare number always means seconds, independent of the previous display unit.
        var number = text.AsSpan().Trim();
        var milliseconds = number.EndsWith("ms", StringComparison.OrdinalIgnoreCase);
        if (milliseconds) number = number[..^2].TrimEnd();
        else if (!number.IsEmpty && number[^1] is 's' or 'S' or '秒' or '초' or 'с') number = number[..^1].TrimEnd();

        const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        if (!double.TryParse(number, style, CultureInfo.CurrentCulture, out var value) &&
            !double.TryParse(number, style, CultureInfo.InvariantCulture, out value)) return null;
        if (!double.IsFinite(value)) return null;
        return Math.Round(milliseconds ? value : value * 1000, MidpointRounding.AwayFromZero) / 1000d;
    }

    public string FormatInt(long value) => value.ToString(CultureInfo.CurrentCulture);
    public string FormatUInt(ulong value) => value.ToString(CultureInfo.CurrentCulture);
    public long? ParseInt(string text) => long.TryParse(text, out var value) ? value : null;
    public ulong? ParseUInt(string text) => ulong.TryParse(text, out var value) ? value : null;
}
