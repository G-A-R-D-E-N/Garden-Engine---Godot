using Radicle.Interop;
using FieldKind = Radicle.Interop.Native.FieldKind;

namespace OpenCommonwealth.Editor;

public enum FieldShape { Integer, Decimal, Choice, Flags, Text, Link, Other }

public sealed record RecordField(string Path, FieldShape Shape, IReadOnlyList<FieldSchemaValue> Names, double Minimum, double Maximum,
    string? Text, string? MasterText, string? WhyReadOnly)
{
    public string Name => Path[(Path.LastIndexOf('\\') + 1)..];

    public string? Refusal(string text)
    {
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        switch (Shape)
        {
            case FieldShape.Integer or FieldShape.Choice or FieldShape.Flags:
                if (!long.TryParse(text, System.Globalization.NumberStyles.Integer, invariant, out var n) || n < Minimum || n > Maximum)
                    return string.Format(invariant, "{0} takes a whole number from {1:0} to {2:0}.", Name, Minimum, Maximum);
                if (Shape == FieldShape.Choice && !Names.Any(v => v.Value == n)) return $"{n} is not one of the choices for {Name}.";
                return null;
            case FieldShape.Decimal:
                return double.TryParse(text, System.Globalization.NumberStyles.Float, invariant, out var d) && double.IsFinite(d) && d >= Minimum && d <= Maximum
                    ? null
                    : $"{Name} takes a number.";
            default:
                return null;
        }
    }

    internal static FieldShape ShapeOf(FieldSchemaExEntry e) => e.Kind switch
    {
        FieldKind.Formlink => FieldShape.Link,
        FieldKind.String => FieldShape.Text,
        FieldKind.Scalar => e.Presentation switch
        {
            2 => FieldShape.Choice,
            3 => FieldShape.Flags,
            _ => e.Storage switch { 4 => FieldShape.Decimal, 7 or 8 => FieldShape.Text, 9 => FieldShape.Other, _ => FieldShape.Integer },
        },
        _ => FieldShape.Other,
    };
}
