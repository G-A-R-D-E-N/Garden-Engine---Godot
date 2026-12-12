using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenCommonwealth.Core;

public readonly record struct EngineValue
{
    private EngineValue(
        EngineValueKind kind,
        long integer,
        double real,
        bool flag,
        string? text,
        EngineRefHandle reference,
        IReadOnlyList<EngineValue>? elements = null,
        IReadOnlyDictionary<string, EngineValue>? members = null)
    {
        Kind = kind;
        Integer = integer;
        Real = real;
        Flag = flag;
        Text = text;
        Reference = reference;
        Elements = elements;
        Members = members;
    }

    public EngineValueKind Kind { get; }

    public long Integer { get; }

    public double Real { get; }

    public bool Flag { get; }

    public string? Text { get; }

    public EngineRefHandle Reference { get; }

    public IReadOnlyList<EngineValue>? Elements { get; }

    public IReadOnlyDictionary<string, EngineValue>? Members { get; }

    public static EngineValue None => default;

    public static EngineValue FromInt(long value) =>
        new(EngineValueKind.Int, unchecked((int)value), value, value != 0, null, EngineRefHandle.Empty);

    public static EngineValue FromInt64(long value) =>
        new(EngineValueKind.Int, value, value, value != 0, null, EngineRefHandle.Empty);

    public static EngineValue FromFloat(double value) =>
        new(EngineValueKind.Float, 0, value, value != 0.0, null, EngineRefHandle.Empty);

    public static EngineValue FromBool(bool value) =>
        new(EngineValueKind.Bool, value ? 1 : 0, value ? 1.0 : 0.0, value, null, EngineRefHandle.Empty);

    public static EngineValue FromString(string? value) =>
        new(EngineValueKind.String, 0, 0.0, !string.IsNullOrEmpty(value), value ?? string.Empty, EngineRefHandle.Empty);

    public static EngineValue FromReference(EngineRefHandle reference) =>
        new(EngineValueKind.Reference, 0, 0.0, reference.IsValid, reference.RefKey, reference);

    public static EngineValue FromArray(IReadOnlyList<EngineValue> elements) =>
        new(EngineValueKind.Array, 0, 0.0, elements.Count > 0, null, EngineRefHandle.Empty, elements);

    public static EngineValue FromStruct(IReadOnlyDictionary<string, EngineValue> members) =>
        new(EngineValueKind.Struct, 0, 0.0, members.Count > 0, null, EngineRefHandle.Empty, null, members);

    public bool AsBool() => Kind switch
    {
        EngineValueKind.None => false,
        EngineValueKind.Bool => Flag,
        EngineValueKind.Int => Integer != 0,
        EngineValueKind.Float => Math.Abs(Real) > double.Epsilon,
        EngineValueKind.String => !string.IsNullOrEmpty(Text) && !string.Equals(Text, "0", StringComparison.Ordinal) && !string.Equals(Text, "false", StringComparison.OrdinalIgnoreCase),
        EngineValueKind.Reference => Reference.IsValid,
        EngineValueKind.Array => (Elements?.Count ?? 0) > 0,
        EngineValueKind.Struct => (Members?.Count ?? 0) > 0,
        _ => false,
    };

    public long AsInt64() => Kind switch
    {
        EngineValueKind.Int => Integer,
        EngineValueKind.Float => double.IsFinite(Real) && Real >= -9.2233720368547758E18 && Real < 9.2233720368547758E18
            ? (long)Real
            : throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "EngineValue.AsInt64", Real.ToString("R", CultureInfo.InvariantCulture), RefusalReason.InvalidArgument),
        EngineValueKind.Bool => Flag ? 1L : 0L,
        EngineValueKind.String when long.TryParse(Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => 0L,
    };

    public double AsDouble() => Kind switch
    {
        EngineValueKind.Float => Real,
        EngineValueKind.Int => Integer,
        EngineValueKind.Bool => Flag ? 1.0 : 0.0,
        EngineValueKind.String when double.TryParse(Text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => 0.0,
    };

    public string AsString() => ToString();

    public override string ToString() => Kind switch
    {
        EngineValueKind.None => string.Empty,
        EngineValueKind.Int => Integer.ToString(CultureInfo.InvariantCulture),
        EngineValueKind.Float => Real.ToString("R", CultureInfo.InvariantCulture),
        EngineValueKind.Bool => Flag ? "True" : "False",
        EngineValueKind.String => Text ?? string.Empty,
        EngineValueKind.Reference => Reference.RefKey ?? string.Empty,
        EngineValueKind.Array => string.Create(CultureInfo.InvariantCulture, $"Array[{Elements?.Count ?? 0}]"),
        EngineValueKind.Struct => string.Create(CultureInfo.InvariantCulture, $"Struct[{Members?.Count ?? 0}]"),
        _ => string.Empty,
    };
}
