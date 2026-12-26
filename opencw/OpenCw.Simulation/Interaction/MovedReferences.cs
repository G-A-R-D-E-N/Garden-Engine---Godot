using System;

namespace OpenCommonwealth.Services.Interaction;

public sealed record ReferenceRecordPose(double X, double Y, double Z, double Rx, double Ry, double Rz, double Scale);

public sealed record MovedReferenceRow(string Ref, string Base, string? Cell, double[]? Position, double[]? Angle, double? Scale, double[] Record);

// Placed non-actor references only; positions in game units, angles in radians.
public static class MovedReferences
{
    public const string SectionName = "refs.moved.json";
    private const double PositionTolerance = 0.05;
    private const double AngleTolerance = 0.0005;
    private const double ScaleTolerance = 0.001;

    public static PlacedRows<MovedReferenceRow> Current { get; } = NewRows();

    public static PlacedRows<MovedReferenceRow> NewRows() => new(SectionName, row =>
        !string.IsNullOrWhiteSpace(row.Ref) && !string.IsNullOrWhiteSpace(row.Base)
        && Finite(row.Record, 7) && row.Record[6] > 0
        && (row.Position is null || Finite(row.Position, 3))
        && (row.Angle is null || Finite(row.Angle, 3))
        && (row.Scale is not { } scale || double.IsFinite(scale) && scale > 0)
            ? Token(row.Ref) : null);

    public static MovedReferenceRow? Find(string? refKey) =>
        string.IsNullOrWhiteSpace(refKey) ? null : Current.Find(Token(refKey));

    public static void Forget(string refKey) => Current.Remove(Token(refKey));

    public static double StoredScale(double scale) => Math.Clamp(Math.Round(scale * 100), 1, 1000) / 100;

    public static void Change(string refKey, string baseKey, ReferenceRecordPose record, Func<MovedReferenceRow, MovedReferenceRow> change)
    {
        var row = change(Find(refKey)
            ?? new MovedReferenceRow(refKey, baseKey, null, null, null, null,
                [record.X, record.Y, record.Z, record.Rx, record.Ry, record.Rz, record.Scale]));
        row = row with
        {
            Position = row.Position is { } p && Apart(p, record.X, record.Y, record.Z, PositionTolerance) ? p : null,
            Angle = row.Angle is { } a && Turned(a, record) ? a : null,
            Scale = row.Scale is { } s && Math.Abs(s - record.Scale) > ScaleTolerance ? s : null,
        };
        if (row is { Cell: null, Position: null, Angle: null, Scale: null }) Forget(refKey);
        else Current.Add(row);
    }

    private static string Token(string refKey) => PlayTravelRouter.NormalizeKey(refKey.Trim()).ToUpperInvariant();

    private static bool Apart(double[] at, double x, double y, double z, double tolerance) =>
        Math.Abs(at[0] - x) > tolerance || Math.Abs(at[1] - y) > tolerance || Math.Abs(at[2] - z) > tolerance;

    private static bool Turned(double[] angle, ReferenceRecordPose record) =>
        Off(angle[0], record.Rx) || Off(angle[1], record.Ry) || Off(angle[2], record.Rz);

    private static bool Off(double a, double b) => Math.Abs(Math.IEEERemainder(a - b, Math.Tau)) > AngleTolerance;

    private static bool Finite(double[]? values, int length) =>
        values is not null && values.Length == length && Array.TrueForAll(values, double.IsFinite);
}
