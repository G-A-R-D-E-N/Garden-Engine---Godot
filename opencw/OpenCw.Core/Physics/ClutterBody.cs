using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Physics;

public enum ClutterMotion
{
    Static,
    Dynamic,
    Held,
    Gone,
}

public enum WakeForBumpAction
{
    Ignore,
    KeepStatic,
    Wake,
}

public readonly record struct ClutterBounds(double HalfX, double HalfY, double HalfZ)
{
    public static readonly ClutterBounds Empty = new(0, 0, 0);

    public double MaxHalf => Math.Max(HalfX, Math.Max(HalfY, HalfZ));

    public double SizeY => HalfY * 2;

    public bool IsValid => double.IsFinite(HalfX) && double.IsFinite(HalfY) && double.IsFinite(HalfZ)
        && HalfX >= 0 && HalfY >= 0 && HalfZ >= 0;

    public bool IsEmpty => HalfX <= 0 && HalfY <= 0 && HalfZ <= 0;

    public static ClutterBounds FromObnd(double minX, double minY, double minZ, double maxX, double maxY, double maxZ)
    {
        if (!double.IsFinite(minX) || !double.IsFinite(minY) || !double.IsFinite(minZ)
            || !double.IsFinite(maxX) || !double.IsFinite(maxY) || !double.IsFinite(maxZ))
            return Empty;
        return new(
            Math.Abs(maxX - minX) * 0.5 / WorldScale.UnitsPerMeter,
            Math.Abs(maxY - minY) * 0.5 / WorldScale.UnitsPerMeter,
            Math.Abs(maxZ - minZ) * 0.5 / WorldScale.UnitsPerMeter);
    }

    public static ClutterBounds FromScalarList(IReadOnlyList<string>? values) =>
        ObndBounds.TryFromScalarList(values, out var obnd) ? obnd.ToClutterBounds() : Empty;

    public static bool TryNumber(string? text, out double value) => ObndBounds.TryNumber(text, out value);
}

public readonly record struct ObndBounds(double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ)
{
    public ClutterBounds ToClutterBounds() => ClutterBounds.FromObnd(MinX, MinY, MinZ, MaxX, MaxY, MaxZ);

    public static bool TryFromScalarList(IReadOnlyList<string>? values, out ObndBounds bounds)
    {
        bounds = default;
        if (values is not { Count: >= 6 }) return false;
        if (!TryNumber(values[0], out var minX) || !TryNumber(values[1], out var minY)
            || !TryNumber(values[2], out var minZ) || !TryNumber(values[3], out var maxX)
            || !TryNumber(values[4], out var maxY) || !TryNumber(values[5], out var maxZ))
            return false;
        bounds = new ObndBounds(minX, minY, minZ, maxX, maxY, maxZ);
        return true;
    }

    public static bool TryNumber(string? text, out double value)
    {
        value = 0;
        return text != null
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }
}

public sealed record ClutterBodySpec
{
    public ClutterBodySpec(
        string? signature,
        double? recordWeight,
        double? havokMass,
        bool havokDynamic,
        bool hasCollision,
        ClutterBounds bounds)
    {
        Signature = signature;
        RecordWeight = recordWeight;
        HavokMass = havokMass;
        HavokDynamic = havokDynamic;
        HasCollision = hasCollision;
        Bounds = bounds;
    }

    public string? Signature { get; init; }
    public double? RecordWeight { get; init; }
    public double? HavokMass { get; init; }
    public bool HavokDynamic { get; init; }
    public bool HasCollision { get; init; }
    public ClutterBounds Bounds { get; init; }
    public bool IsClutterType => Signature != null && ItemRecordTypes.PickupBaseType(Signature) != null;

    public bool IsMovableStatic =>
        string.Equals(Signature, "MSTT", StringComparison.OrdinalIgnoreCase)
        && HavokMass is { } m && double.IsFinite(m) && m > 0;

    public bool IsDynamicType => IsClutterType || IsMovableStatic;

    public double Mass
    {
        get
        {
            if (HavokMass is { } m && double.IsFinite(m) && m > 0) return m;
            if (RecordWeight is { } w && double.IsFinite(w) && w > 0) return w;
            return 0;
        }
    }

    public ClutterMotion Motion => DecideMotion(IsDynamicType, HavokDynamic, HasCollision, Bounds, Mass);

    public bool IsDynamic => Motion == ClutterMotion.Dynamic;

    public bool IsStatic => Motion == ClutterMotion.Static;

    public static ClutterBodySpec Of(
        string? signature,
        double? recordWeight,
        double? havokMass,
        bool havokDynamic,
        bool hasCollision,
        ClutterBounds bounds) =>
        new(signature, Clean(recordWeight), Clean(havokMass), havokDynamic, hasCollision,
            bounds.IsValid ? bounds : ClutterBounds.Empty);

    public static ClutterBodySpec FromRecordScalars(
        string? signature,
        string? weightText,
        IReadOnlyList<string>? obndScalars,
        double? havokMass,
        bool havokDynamic,
        bool hasCollision)
    {
        double? weight = ClutterBounds.TryNumber(weightText, out var w) && w > 0 ? w : null;
        return Of(signature, weight, havokMass, havokDynamic, hasCollision, ClutterBounds.FromScalarList(obndScalars));
    }

    public static ClutterMotion DecideMotion(
        bool isClutterType,
        bool havokDynamic,
        bool hasCollision,
        ClutterBounds bounds,
        double mass) =>
        !isClutterType ? ClutterMotion.Static
        : !havokDynamic ? ClutterMotion.Static
        : !hasCollision && bounds.IsEmpty ? ClutterMotion.Static
        : !(mass > 0) || !double.IsFinite(mass) ? ClutterMotion.Static
        : ClutterMotion.Dynamic;

    public ClutterMotion AfterPickup() => IsClutterType ? ClutterMotion.Gone : Motion;

    public ClutterMotion AfterGrab() => IsDynamic ? ClutterMotion.Held : Motion;

    public ClutterMotion AfterDrop() => IsClutterType && Motion is ClutterMotion.Held or ClutterMotion.Dynamic
        ? ClutterMotion.Dynamic : Motion;

    public ClutterMotion AfterThrow() => AfterDrop();

    public bool ShouldSleep(double speedSq, double angularSpeedSq)
    {
        if (!IsDynamic) return false;
        if (!double.IsFinite(speedSq) || !double.IsFinite(angularSpeedSq)) return false;
        return speedSq <= SleepSpeedSq && angularSpeedSq <= SleepAngularSq;
    }

    public bool ShouldWake(double impulseSpeedSq) =>
        IsDynamic && double.IsFinite(impulseSpeedSq) && impulseSpeedSq > SleepSpeedSq;

    public double ExplosionDeltaV(double falloff, double force)
    {
        if (!IsDynamic || !double.IsFinite(falloff) || !double.IsFinite(force) || falloff <= 0 || force <= 0) return 0;
        return force * falloff / Mass;
    }

    internal const double SleepSpeedSq = 0.01;
    internal const double SleepAngularSq = 0.01;

    private static double? Clean(double? value) =>
        value is { } v && double.IsFinite(v) && v > 0 ? v : null;
}

public static class ClutterPhysics
{
    public static double ExplosionDeltaV(double mass, double falloff, double force)
    {
        if (!(mass > 0) || !double.IsFinite(mass) || !double.IsFinite(falloff) || !double.IsFinite(force)) return 0;
        if (falloff <= 0 || force <= 0) return 0;
        return force * falloff / mass;
    }

    public static bool ShouldSleep(double speedSq, double angularSpeedSq) =>
        double.IsFinite(speedSq) && double.IsFinite(angularSpeedSq)
        && speedSq <= ClutterBodySpec.SleepSpeedSq && angularSpeedSq <= ClutterBodySpec.SleepAngularSq;

    public static bool ShouldWake(double impulseSpeedSq) =>
        double.IsFinite(impulseSpeedSq) && impulseSpeedSq > ClutterBodySpec.SleepSpeedSq;

    public static WakeForBumpAction EvaluateWakeForBump(
        bool hasSpec,
        bool isHeld,
        bool isScriptFixed,
        double impulseSpeedSq,
        bool isGone = false)
    {
        if (!hasSpec || isHeld || isGone) return WakeForBumpAction.Ignore;
        if (isScriptFixed) return WakeForBumpAction.KeepStatic;
        return ShouldWake(impulseSpeedSq) ? WakeForBumpAction.Wake : WakeForBumpAction.Ignore;
    }

    public static double ThrowDeltaV(double throwSpeed, double mass) =>
        double.IsFinite(throwSpeed) && mass > 0 && double.IsFinite(mass) ? throwSpeed : 0;

    public static ClutterMotion NextMotion(ClutterMotion current, ClutterMotion intent) => intent switch
    {
        ClutterMotion.Gone => ClutterMotion.Gone,
        ClutterMotion.Held => current == ClutterMotion.Dynamic ? ClutterMotion.Held : current,
        ClutterMotion.Dynamic => current is ClutterMotion.Held or ClutterMotion.Static ? ClutterMotion.Dynamic : current,
        ClutterMotion.Static => current == ClutterMotion.Static ? ClutterMotion.Static : current,
        _ => current,
    };
}
