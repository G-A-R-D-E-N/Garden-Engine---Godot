using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Combat;

namespace OpenCommonwealth.Services.Ui.Records;

public sealed record WeaponAnimIdentity
{
    public WeaponAnimIdentity(int? animationType, string? equipTypeKey)
    {
        AnimationType = animationType;
        EquipTypeKey = equipTypeKey;
    }

    public int? AnimationType { get; }

    public string? EquipTypeKey { get; }
}

public sealed record WeaponAnimTimings
{
    public WeaponAnimTimings(double fireSeconds, double reloadSeconds, double attackSeconds, double speed)
    {
        FireSeconds = fireSeconds;
        ReloadSeconds = reloadSeconds;
        AttackSeconds = attackSeconds;
        Speed = speed;
    }

    public double FireSeconds { get; }

    public double ReloadSeconds { get; }

    public double AttackSeconds { get; }

    public double Speed { get; }
}

public sealed record WeaponAnimPresence
{
    public WeaponAnimPresence(bool hasFire, bool hasReload, bool hasAttack)
    {
        HasFire = hasFire;
        HasReload = hasReload;
        HasAttack = hasAttack;
    }

    public bool HasFire { get; }

    public bool HasReload { get; }

    public bool HasAttack { get; }
}

public sealed record UpperBodyLayerOptions
{
    public UpperBodyLayerOptions(WeaponAnimIdentity identity, WeaponAnimTimings timings, WeaponAnimPresence presence)
    {
        Identity = identity;
        Timings = timings;
        Presence = presence;
    }

    public WeaponAnimIdentity Identity { get; }

    public WeaponAnimTimings Timings { get; }

    public WeaponAnimPresence Presence { get; }
}

public sealed record UpperBodyLayerProfile
{
    public UpperBodyLayerProfile(WeaponAnimIdentity identity, WeaponAnimTimings timings, WeaponAnimPresence presence)
    {
        Identity = identity;
        Timings = timings;
        Presence = presence;
    }

    public UpperBodyLayerProfile(UpperBodyLayerOptions options)
    {
        Identity = options.Identity;
        Timings = options.Timings;
        Presence = options.Presence;
    }

    public const string Signature = "WEAP";

    public const string AnimationTypePath = "WEAP\\AnimationType";

    public const string FireSecondsPath = "WEAP\\AnimationFireSeconds";

    public const string ReloadSecondsPath = "WEAP\\AnimationReloadSeconds";

    public const string AttackSecondsPath = "WEAP\\AnimationAttackSeconds";

    public const string SpeedPath = "WEAP\\Speed";

    public const string EquipTypeLink = "ETYP";

    public static readonly UpperBodyLayerProfile Unread = new UpperBodyLayerProfileReader().Unread();

    public WeaponAnimIdentity Identity { get; }

    public WeaponAnimTimings Timings { get; }

    public WeaponAnimPresence Presence { get; }

    public int? AnimationType => Identity.AnimationType;

    public string? EquipTypeKey => Identity.EquipTypeKey;

    public double FireSeconds => Timings.FireSeconds;

    public double ReloadSeconds => Timings.ReloadSeconds;

    public double AttackSeconds => Timings.AttackSeconds;

    public double Speed => Timings.Speed;

    public bool HasFire => Presence.HasFire;

    public bool HasReload => Presence.HasReload;

    public bool HasAttack => Presence.HasAttack;

    public bool Readable => new UpperBodyLayerProfileReader().IsReadable(this);

    public double Scaled(double seconds) => new UpperBodyLayerDurationCalculator().Scaled(seconds, Speed);

    public double DurationFor(string action, double clipSeconds) =>
        new UpperBodyLayerDurationCalculator().DurationFor(action, clipSeconds, this);

    public static UpperBodyLayerProfile From(WeaponInfo info, string? equipTypeKey = null) =>
        new UpperBodyLayerProfileReader().From(info, equipTypeKey);

    public static UpperBodyLayerProfile Read(IRecordReader reader, string id) =>
        new UpperBodyLayerProfileReader().Read(reader, id);

    public static UpperBodyLayerProfile ReadForAnimationType(IRecordReader reader, int? animationType) =>
        new UpperBodyLayerProfileReader().ReadForAnimationType(reader, animationType);
}

public sealed class UpperBodyLayerDurationCalculator
{
    private static readonly string[] ActionNames = ["fire", "reload", "attack"];

    public double Scaled(double seconds, double speed)
    {
        if (!FinitePositive(speed)) return seconds;
        double scaled = seconds / speed;
        return double.IsFinite(scaled) ? scaled : seconds;
    }

    public double DurationFor(string action, double clipSeconds, UpperBodyLayerProfile profile)
    {
        double authored = AuthoredSeconds(action, profile);
        if (FinitePositive(authored)) return Scaled(authored, profile.Speed);
        return FinitePositive(clipSeconds) ? clipSeconds : 0;
    }

    private double AuthoredSeconds(string action, UpperBodyLayerProfile profile)
    {
        int index = Array.FindIndex(ActionNames, name => string.Equals(name, action, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return 0;
        bool[] present = [profile.HasFire, profile.HasReload, profile.HasAttack];
        double[] seconds = [profile.FireSeconds, profile.ReloadSeconds, profile.AttackSeconds];
        return present[index] ? seconds[index] : 0;
    }

    private static bool FinitePositive(double value) => double.IsFinite(value) && value > 0;
}

public sealed class UpperBodyLayerProfileReader
{
    private static readonly string[] TimingPaths = [
        UpperBodyLayerProfile.FireSecondsPath,
        UpperBodyLayerProfile.ReloadSecondsPath,
        UpperBodyLayerProfile.AttackSecondsPath,
    ];

    public UpperBodyLayerProfile Unread() => new(
        new WeaponAnimIdentity(null, null),
        new WeaponAnimTimings(0, 0, 0, 0),
        new WeaponAnimPresence(false, false, false));

    public bool IsReadable(UpperBodyLayerProfile profile) =>
        new[] { profile.AnimationType.HasValue, profile.HasFire, profile.HasReload, profile.HasAttack }.Any(v => v);

    public UpperBodyLayerProfile From(WeaponInfo info, string? equipTypeKey = null)
    {
        ArgumentNullException.ThrowIfNull(info);
        return new UpperBodyLayerProfile(
            new WeaponAnimIdentity(info.AnimationType, equipTypeKey),
            new WeaponAnimTimings(info.FireSeconds, info.ReloadSeconds, info.AttackSeconds, info.Speed),
            new WeaponAnimPresence(IsPositive(info.FireSeconds), IsPositive(info.ReloadSeconds), IsPositive(info.AttackSeconds)));
    }

    public UpperBodyLayerProfile Read(IRecordReader reader, string id)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(id) || reader.Signature(id) != UpperBodyLayerProfile.Signature) return Unread();
        int? animationType = Integer(reader.Scalar(id, UpperBodyLayerProfile.AnimationTypePath));
        double?[] authored = TimingPaths.Select(path => Positive(reader.Scalar(id, path))).ToArray();
        double speed = NonNegative(reader.Scalar(id, UpperBodyLayerProfile.SpeedPath)) ?? 0;
        string? equip = First(reader.FormLinks(id, UpperBodyLayerProfile.EquipTypeLink));
        return new UpperBodyLayerProfile(new UpperBodyLayerOptions(
            new WeaponAnimIdentity(animationType, equip),
            new WeaponAnimTimings(At(authored, 0), At(authored, 1), At(authored, 2), speed),
            new WeaponAnimPresence(HasAt(authored, 0), HasAt(authored, 1), HasAt(authored, 2))));
    }

    public UpperBodyLayerProfile ReadForAnimationType(IRecordReader reader, int? animationType)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (animationType is not { } wanted) return Unread();
        return reader.Winners(UpperBodyLayerProfile.Signature).Select(Read2(reader)).FirstOrDefault(c => c.AnimationType == wanted) ?? Unread();
    }

    private Func<string, UpperBodyLayerProfile> Read2(IRecordReader reader) => id => Read(reader, id);

    private static bool IsPositive(double value) => double.IsFinite(value) && value > 0;

    private static double At(double?[] values, int index) => values[index] ?? 0;

    private static bool HasAt(double?[] values, int index) => values[index].HasValue;

    private static string? First(IReadOnlyList<string> links) => links.FirstOrDefault() is { } first && !string.IsNullOrWhiteSpace(first) ? first : null;

    private static int? Integer(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static double? Positive(string? text) =>
        NonNegative(text) is { } value && value > 0 ? value : null;

    private static double? NonNegative(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) && value >= 0 ? value : null;
}
