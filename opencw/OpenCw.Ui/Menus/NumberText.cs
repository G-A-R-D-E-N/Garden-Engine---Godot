namespace OpenCommonwealth.Services.Ui.Menus
{
using global::System.Globalization;
internal static class NumberText
{
    internal const int Decimals = 2;

    internal static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
public sealed record CardEntry(string Label, string Value, double Difference = 0, int DiffRating = 0, int Precision = 0, double Duration = 0)
{
    public const string WeightKey = "$wt";
    public const string ValueKey = "$val";
}
}
