namespace OpenCommonwealth.Services.Ui.Records
{
    using global::System;
    using global::System.Globalization;
    using global::Radicle.Interop;

    public static class GlobalValues
    {
        public const string ValuePath = "GLOB\\Value";

        public static double? Value(IRecordReader reader, string id) =>
            reader.Signature(id) == "GLOB"
            && double.TryParse(reader.Scalar(id, ValuePath), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value)
                ? value
                : null;

        public static double? Value(IRecordReader reader, FormKey global) => Value(reader, RecordKey.Format(global));
    }

    public static class PlacedRefPosition
    {
        public static (double X, double Y, double Z)? Read(IRecordReader reader, string id)
        {
            if (reader.Signature(id) is not { Length: > 0 } signature)
                return null;
            return Number(reader, id, signature + "\\PositionX") is { } x
                && Number(reader, id, signature + "\\PositionY") is { } y
                && Number(reader, id, signature + "\\PositionZ") is { } z
                    ? (x, y, z)
                    : null;
        }

        private static double? Number(IRecordReader reader, string id, string path) =>
            double.TryParse(reader.Scalar(id, path), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
                ? value
                : null;
    }

    public static class KeywordLabels
    {
        public static string Label(IRecordReader reader, string? keyword)
        {
            if (string.IsNullOrWhiteSpace(keyword))
                return "Neutral";
            return reader.EditorId(keyword) is { Length: > 0 } editorId ? editorId : keyword;
        }
    }
}
