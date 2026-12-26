using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Records;

public enum CameraShotAction { Shoot, Fly, Hit, Zoom }

public enum CameraShotObject { Attacker, Projectile, Target, LeadActor }

public sealed record CameraShot(
    string Key,
    string? Model,
    string? ImageSpaceModifier,
    CameraShotAction Action,
    CameraShotObject Location,
    CameraShotObject Target,
    bool PositionFollowsLocation,
    bool RotationFollowsTarget,
    bool FirstPerson,
    double PlayerTimeMultiplier,
    double TargetTimeMultiplier,
    double GlobalTimeMultiplier,
    double MaxTime,
    double MinTime,
    double NearTargetDistance,
    IReadOnlyList<RecordCondition> Conditions);

public sealed record CameraPath(
    string Key,
    string? Parent,
    string? Previous,
    bool DynamicTiming,
    bool RandomChildren,
    bool ValidWithoutShots,
    IReadOnlyList<CameraShot> Shots,
    IReadOnlyList<RecordCondition> Conditions);

public static class CameraRecords
{
    public static IReadOnlyList<CameraPath> ReadPaths(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var shots = new Dictionary<string, CameraShot?>(StringComparer.OrdinalIgnoreCase);
        var dynamic = reader.SchemaValue("CPTH", "CPTH\\Flags", "Dynamic Camera Times") ?? 0;
        var random = reader.SchemaValue("CPTH", "CPTH\\Flags", "Randomize Paths") ?? 0;
        var withoutShots = reader.SchemaValue("CPTH", "CPTH\\Flags", "Not Must Have Camera Shots") ?? 0;
        long ShotFlag(string name) => reader.SchemaValue("CAMS", "CAMS\\Flags", name) ?? 0;
        var bits = (ShotFlag("Position Follows Location"), ShotFlag("Rotation Follows Target"), ShotFlag("First Person Camera"));
        var paths = new List<CameraPath>();
        foreach (var key in reader.Winners("CPTH"))
        {
            if (reader.Conditions(key) is not { } conditions) continue;
            var flags = (long)Number(reader, key, "CPTH\\Flags");
            var list = reader.FormLinks(key, "SNAM")
                .Select(link => shots.TryGetValue(link, out var known) ? known : shots[link] = Shot(reader, link, bits))
                .OfType<CameraShot>()
                .ToArray();
            paths.Add(new CameraPath(key,
                RecordKey.FormatNonZero(reader.Scalar(key, "CPTH\\Parent")),
                RecordKey.FormatNonZero(reader.Scalar(key, "CPTH\\Previous")),
                (flags & dynamic) != 0, (flags & random) != 0, (flags & withoutShots) != 0,
                list, conditions));
        }
        return paths;
    }

    private static CameraShot? Shot(IRecordReader reader, string key, (long Position, long Rotation, long FirstPerson) bits)
    {
        if (reader.Signature(key) != "CAMS" || reader.Scalar(key, "CAMS\\Action") is null || reader.Conditions(key) is not { } conditions) return null;
        var flags = (long)Number(reader, key, "CAMS\\Flags");
        return new CameraShot(key,
            reader.Scalar(key, "CAMS\\Model") is { Length: > 0 } model ? model : null,
            RecordKey.FormatNonZero(reader.Scalar(key, "CAMS\\ImageSpaceModifier")),
            (CameraShotAction)(int)Number(reader, key, "CAMS\\Action"),
            (CameraShotObject)(int)Number(reader, key, "CAMS\\Location"),
            (CameraShotObject)(int)Number(reader, key, "CAMS\\Target"),
            (flags & bits.Position) != 0, (flags & bits.Rotation) != 0, (flags & bits.FirstPerson) != 0,
            Number(reader, key, "CAMS\\PlayerTimeMultiplier"),
            Number(reader, key, "CAMS\\TargetTimeMultiplier"),
            Number(reader, key, "CAMS\\GlobalTimeMultiplier"),
            Number(reader, key, "CAMS\\MaxTime"),
            Number(reader, key, "CAMS\\MinTime"),
            Number(reader, key, "CAMS\\NearTargetDistance"),
            conditions);
    }

    private static double Number(IRecordReader reader, string key, string path) =>
        double.TryParse(reader.Scalar(key, path), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : 0;
}
